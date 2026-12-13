"""python filetools.py dotnet /path/to/ApexShell.Bridge.dll. Requires asyncssh.

All files, SSH identities and both ends of each transfer are ephemeral. The
fixture records chmod requests in memory instead of changing local permissions.
"""

import asyncio
import codecs
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile

import asyncssh

from loopback import Wire, shell


async def exercise(root, wire, password):
    username = secrets.token_hex(10)
    host_key = asyncssh.generate_private_key('ssh-ed25519')
    remote = root / 'remote'
    remote.mkdir()
    changes = []
    writing = asyncio.Event()
    proceed = asyncio.Event()
    proceed.set()

    class Server(asyncssh.SSHServer):
        def password_auth_supported(self):
            return True

        def validate_password(self, user, value):
            return user == username and secrets.compare_digest(value, password)

    class Files(asyncssh.SFTPServer):
        def setstat(self, path, attrs):
            if attrs.permissions is not None:
                changes.append((path, attrs.permissions & 0o777))

        async def write(self, file_obj, offset, data):
            if not offset:
                writing.set()
                await proceed.wait()
            return super().write(file_obj, offset, data)

    async with asyncssh.listen('127.0.0.1', 0, config=None, server_factory=Server, server_host_keys=[host_key],
                               process_factory=shell, line_editor=False, encoding=None,
                               sftp_factory=lambda channel: Files(channel, chroot=os.fsencode(remote))) as listener:
        await wire.rpc('workspace.create', name='File fixtures')
        state = await wire.rpc('server.save', host='127.0.0.1', port=listener.get_port(), username=username,
                               password=password)
        for tab in ('a', 'b'):
            ticket = wire.send('session.open', sessionId=tab, serverId=state['servers'][0]['id'])
            if tab == 'a':
                request = await wire.take(event='session.hostKey', sessionId=tab)
                assert request['fingerprint'] == host_key.get_fingerprint()
                await wire.rpc('session.trust', sessionId=tab, requestId=request['requestId'], decision='save')
            await wire.reply(ticket)
            await wire.output(tab, b'\x00\xff\x1b[32mready\x1b[0m\n')

        async def rpc(method, tab='a', **args):
            return await wire.rpc('sftp.' + method, sessionId=tab, **args)

        for invalid in ['/', '/..', '/d/../x', 'a', '/d/', '/d//x', '/a\nb']:
            await rpc('create', fail=True, path=invalid)
        await rpc('create', path='/测试', directory=True)
        await rpc('create', path='/empty')
        await rpc('create', path='/empty', fail=True)
        await rpc('rename', path='/empty', target='/测试', fail=True)
        await rpc('rename', path='/测试', target='/测试/sub', fail=True)
        await rpc('rename', path='/empty', target='/测试/note.txt')
        path = '/测试/note.txt'
        file = remote / path[1:]
        assert file.is_file() and file.stat().st_size == 0
        await rpc('remove', fail=True, path=path)
        await rpc('remove', fail=True, path='/测试', directory=True, confirmed=True)
        await rpc('chmod', path=path, mode='888', fail=True)
        assert not changes
        await rpc('chmod', path=path, mode='640')
        assert changes[-1] == (path.encode(), 0o640)
        print('PASS creation, move, no clobber, invalid paths, delete confirmation, nonempty directory, octal mode')

        original = codecs.BOM_UTF8 + '旧文本\r\n'.encode()
        file.write_bytes(original)
        doc = await rpc('openText', path=path)
        assert doc['text'] == '旧文本\r\n' and 'BOM' in doc['format'] and 'CRLF' in doc['format']
        edit = dict(documentId=doc['documentId'], path=path, text='新文本\n')
        await rpc('saveText', tab='b', fail=True, **edit)
        await rpc('saveText', fail=True, **{**edit, 'path': '/other'})
        assert file.read_bytes() == original
        saved = await rpc('saveText', **edit)
        assert file.read_bytes() == codecs.BOM_UTF8 + '新文本\r\n'.encode()
        await rpc('saveText', fail=True, **edit)
        file.write_text('changed elsewhere', encoding='utf8')
        error = await rpc('saveText', fail=True, **{**edit, 'documentId': saved['documentId']})
        assert '修改' in error and file.read_bytes() == b'changed elsewhere'
        file.write_bytes(b'abc\0xyz')
        assert '二进制' in await rpc('openText', fail=True, path=path)
        file.write_bytes(b'x' * (4 * 1024 * 1024 + 1))
        assert '4 MiB' in await rpc('openText', fail=True, path=path)
        assert not list(remote.rglob('*.partial'))
        await rpc('remove', path=path, confirmed=True)
        await rpc('remove', path='/测试', directory=True, confirmed=True)
        assert not list(remote.iterdir())
        print('PASS tab and path binding, BOM/CRLF preservation, stale editor, concurrent edit, binary/size rejection')

        folder = root / 'source'
        (folder / 'sub').mkdir(parents=True)
        (folder / 'sub' / 'a.bin').write_bytes(secrets.token_bytes(79131))
        (folder / '.hidden').write_bytes(b'keep')
        (folder / 'empty').mkdir()
        await rpc('uploadFolder', localPath=str(folder), remotePath='/folder', operationId='tree')
        assert (remote / 'folder' / 'sub' / 'a.bin').read_bytes() == (folder / 'sub' / 'a.bin').read_bytes()
        assert (remote / 'folder' / 'empty').is_dir()
        (folder / '.hidden').write_bytes(b'changed')
        skipped = await rpc('uploadFolder', localPath=str(folder), remotePath='/folder')
        assert skipped['skipped'] == 2 and (remote / 'folder' / '.hidden').read_bytes() == b'keep'
        target = root / 'dest'
        target.mkdir()
        (remote / 'single').write_bytes(b'local')
        await rpc('downloadMany', localPath=str(target), remotePaths=['/folder', '/single'])
        assert (target / 'single').read_bytes() == b'local' and (target / 'folder' / '.hidden').read_bytes() == b'keep'
        (target / 'single').write_bytes(b'preserve')
        await rpc('downloadMany', localPath=str(target), remotePaths=['/single'], replace=True)
        assert (target / 'single').read_bytes() == b'preserve'
        await rpc('downloadMany', localPath=str(target), remotePaths=['/single', '/single'], fail=True)
        await rpc('downloadMany', localPath=str(target), remotePaths=['/../bad'], fail=True)
        assert not (root / 'bad').exists()
        print('PASS recursive folder upload, hidden/empty children, multi-download, destination and collision guards')

        local = root / 'large.bin'
        local.write_bytes(secrets.token_bytes(650003))
        for cancel in (False, True):
            operation = 'cancel' if cancel else 'resume'
            writing.clear()
            proceed.clear()
            ticket = wire.send('sftp.upload', sessionId='a', operationId=operation, progress=True,
                               localPath=str(local), remotePath='/' + operation)
            try:
                initial = await wire.take(event='sftp.bytes', operationId=operation)
                assert initial['bytes'] == 0 and initial['total'] == local.stat().st_size
                await asyncio.wait_for(writing.wait(), 4)
                assert (await rpc('pause', operationId=operation))['active']
                proceed.set()
                await asyncio.sleep(.2)
                assert not (remote / operation).exists()
                if cancel:
                    assert (await rpc('cancel', operationId=operation))['cancelled']
                    await wire.reply(ticket, fail=True)
                    assert not (remote / operation).exists()
                else:
                    assert (await rpc('resume', operationId=operation))['active']
                    await wire.reply(ticket)
                    await wire.take(event='sftp.bytes', operationId=operation, bytes=local.stat().st_size)
                    assert (remote / operation).read_bytes() == local.read_bytes()
                assert not (await rpc('resume', operationId=operation))['active']
                assert not list(remote.rglob('*.partial'))
            finally:
                proceed.set()
        download = root / 'received.bin'
        await rpc('download', progress=True, localPath=str(download), remotePath='/resume')
        assert download.read_bytes() == local.read_bytes()
        await rpc('download', progress=True, localPath=str(download), remotePath='/single', fail=True)
        assert download.read_bytes() == local.read_bytes()
        print('PASS actual byte progress, pause and resume, cancel while paused, cleanup and byte-exact download')
        for tab in ('a', 'b'):
            await wire.rpc('session.close', sessionId=tab)


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    password = secrets.token_hex(32)
    with tempfile.TemporaryDirectory(prefix='portable-filetools-') as temp:
        root = Path(temp).resolve()
        process = await asyncio.create_subprocess_exec(
            *command, str(root / 'workspace'), stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
            limit=1 << 20, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        try:
            async with asyncio.timeout(60):
                await exercise(root, Wire(process, password), password)
        finally:
            process.stdin.close()
            try:
                await asyncio.wait_for(process.wait(), 8)
            except asyncio.TimeoutError:
                process.kill()
                await process.wait()
        assert process.returncode == 0


if __name__ == '__main__':
    asyncio.run(main(sys.argv[1:]))
