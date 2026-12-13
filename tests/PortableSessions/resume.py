"""python resume.py dotnet /path/to/ApexShell.Bridge.dll (requires asyncssh).

A temporary SSH peer, generated credentials and a temporary workspace exercise
real SFTP transfers across independent bridge processes. No desktop is started.
"""

import asyncio
from contextlib import asynccontextmanager
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile

import asyncssh

from loopback import Wire, shell


@asynccontextmanager
async def bridge(command, root, password):
    process = await asyncio.create_subprocess_exec(
        *command, str(root), stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
        limit=1 << 20, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    try:
        yield Wire(process, password)
    finally:
        process.stdin.close()
        try:
            await asyncio.wait_for(process.wait(), 8)
        except asyncio.TimeoutError:
            process.kill()
            await process.wait()
        assert process.returncode == 0


async def exercise(command, root):
    password = secrets.token_hex(32)
    peer = asyncssh.generate_private_key('ssh-ed25519')
    remote = root / 'remote'
    remote.mkdir()
    workspace = root / 'workspace'
    local = root / 'fixture.bin'
    data = secrets.token_bytes(780013)
    local.write_bytes(data)
    entered, release = asyncio.Event(), asyncio.Event()
    barrier = None
    writes = []

    class Server(asyncssh.SSHServer):
        def password_auth_supported(self):
            return True

        def validate_password(self, user, value):
            return user == 'fixture' and secrets.compare_digest(value, password)

    class Files(asyncssh.SFTPServer):
        async def write(self, file_obj, offset, block):
            writes.append(offset)
            if barrier == 'upload' and offset == 0:
                entered.set()
                await release.wait()
            return super().write(file_obj, offset, block)

        async def read(self, file_obj, offset, size):
            if barrier == 'download' and offset >= 65536:
                entered.set()
                await release.wait()
                # Make the next progress callback deterministic on fast loopback.
                await asyncio.sleep(.12)
            return super().read(file_obj, offset, size)

    async def connect(tab='a', key=None, decision='save'):
        ticket = wire.send('session.open', sessionId=tab, serverId=server)
        if key:
            prompt = await wire.take(event='session.hostKey', sessionId=tab)
            assert prompt['fingerprint'] == key.get_fingerprint()
            await wire.rpc('session.trust', sessionId=tab, requestId=prompt['requestId'], decision=decision)
        await wire.reply(ticket)
        await wire.output(tab, b'\x00\xff\x1b[32mready\x1b[0m\n')

    async def rpc(method, tab='a', **args):
        return await wire.rpc('sftp.' + method, sessionId=tab, **args)

    async def stage(method, path, target, **args):
        paths = dict(remotePaths=target) if isinstance(target, list) else dict(remotePath=target)
        item = await rpc(method, queueOnly=True, localPath=str(path), **paths, **args)
        return item['transferId']

    async def paused(job, direction):
        nonlocal barrier
        entered.clear()
        release.clear()
        barrier = direction
        ticket = wire.send('sftp.continue', sessionId='a', operationId='pause', transferId=job, confirmed=True)
        try:
            await asyncio.wait_for(entered.wait(), 6)
            assert (await rpc('pause', operationId='pause'))['active']
        finally:
            barrier = None
            release.set()
        await asyncio.sleep(.25)
        return ticket

    async with asyncssh.listen('127.0.0.1', 0, config=None, server_factory=Server, server_host_keys=[peer],
                               process_factory=shell, line_editor=False, encoding=None,
                               sftp_factory=lambda channel: Files(channel, chroot=os.fsencode(remote))) as listener:
        async with bridge(command, workspace, password) as wire:
            state = await wire.rpc('workspace.create', name='Transfer fixture')
            work_id = state['id']
            state = await wire.rpc('server.save', host='127.0.0.1', port=listener.get_port(), username='fixture', password=password)
            server = state['servers'][0]['id']
            await connect(key=peer)
            await connect('b')
            batch = await wire.rpc('sftp.batchUpload', operationId='batch', sessionIds=['a', 'b', 'a'],
                                   localPath=str(local), remotePath='/batch', progress=True)
            assert len(batch['results']) == 1 and batch['results'][0]['ok']
            await wire.take(event='sftp.progress', operationId='batch', sessionId='a', bytes=len(data), totalBytes=len(data))
            print('PASS same-target deduplication and per-target byte progress')

            first = await stage('upload', local, '/upload')
            ticket = await paused(first, 'upload')
            second = await stage('upload', local, '/waiting')
            await rpc('continue', fail=True, transferId=first, confirmed=True)
            assert not (await rpc('queue', 'b'))['items']
            await rpc('continue', 'b', fail=True, transferId=second, confirmed=True)
            await rpc('upload', fail=True, queueOnly=True, localPath=str(local), remotePath='/waiting')
            await wire.rpc('session.close', sessionId='a')
            await wire.reply(ticket, fail=True)
            await wire.rpc('session.close', sessionId='b')
            backup = dict(path=str(root / 'fixture.apexbak'), password=secrets.token_hex(24))
            await wire.rpc('workspace.export', **backup)
            preview = await wire.rpc('workspace.preview', **backup)
            clone = await wire.rpc('workspace.restore', digest=preview['digest'], **backup)
            assert clone['id'] != work_id and clone['servers'][0]['id'] == server
            await connect()
            assert not (await rpc('queue'))['items']
            await rpc('continue', transferId=first, confirmed=True, fail=True)
            await wire.rpc('session.close', sessionId='a')

        part, = remote.glob('*.partial')
        offset = part.stat().st_size
        assert 0 < offset < len(data) and part.read_bytes() == data[:offset]
        assert not (remote / 'upload').exists() and not (remote / 'waiting').exists()
        journal = workspace / work_id / 'transfers'
        records = list(journal.glob('*.apx'))
        assert len(records) == 2 and all(b'fixture.bin' not in path.read_bytes() for path in records)
        print('PASS encrypted queue survives disconnect and process exit and is excluded from workspace backups')

        async with bridge(command, workspace, password) as wire:
            await wire.rpc('workspace.unlock', id=work_id)
            changed = asyncssh.generate_private_key('ssh-ed25519')
            listener.update(server_host_keys=[changed])
            await connect('changed', changed, 'once')
            assert not (await rpc('queue', 'changed'))['items']
            await rpc('continue', 'changed', transferId=first, confirmed=True, fail=True)
            await wire.rpc('session.close', sessionId='changed')
            listener.update(server_host_keys=[peer])
            await connect()
            items = (await rpc('queue'))['items']
            assert [item['transferId'] for item in items] == [first, second]
            await rpc('continue', transferId=first, fail=True)
            await rpc('continue', transferId=first, confirmed=True, remotePath='/elsewhere', fail=True)
            await rpc('continue', transferId=first, confirmed=True, localPath=str(root / 'other'), fail=True)
            assert part.stat().st_size == offset and not (remote / 'upload').exists()
            part.write_bytes(bytes([data[0] ^ 1]) + data[1:offset])
            assert '校验' in await rpc('continue', transferId=first, confirmed=True, fail=True)
            assert not (remote / 'upload').exists()
            part.write_bytes(data[:offset])
            writes.clear()
            await rpc('continue', operationId='resumed', transferId=first, confirmed=True)
            await wire.take(event='sftp.bytes', operationId='resumed', bytes=offset)
            assert writes[0] == offset and (remote / 'upload').read_bytes() == data and not part.exists()
            await rpc('discard', transferId=second, fail=True)
            await rpc('discard', transferId=second, confirmed=True)
            assert not list(journal.iterdir()) and not (remote / 'waiting').exists()
            print('PASS changed peer, wrong tab, path substitution, explicit confirmation, prefix validation and nonzero resume offset')

            source = root / 'source'
            (source / 'sub').mkdir(parents=True)
            (source / 'sub' / 'data.bin').write_bytes(data)
            folder = await stage('uploadFolder', source, '/tree')
            ticket = await paused(folder, 'upload')
            assert (await rpc('cancel', operationId='pause', keepPartial=True))['cancelled']
            await wire.reply(ticket, fail=True)
            assert list((remote / 'tree' / 'sub').glob('*.partial'))
            await rpc('continue', transferId=folder, confirmed=True)
            assert (remote / 'tree' / 'sub' / 'data.bin').read_bytes() == data

            target = root / 'received'
            target.mkdir()
            (remote / 'before').write_bytes(b'first')
            group = await stage('downloadMany', target, ['/before', '/tree'])
            await paused(group, 'download')
            assert (target / 'before').read_bytes() == b'first'
            # EOF models a normal bridge shutdown with a paused file open.

        part, = target.rglob('*.partial')
        offset = part.stat().st_size
        assert 0 < offset < len(data) and part.read_bytes() == data[:offset]
        (target / 'before').write_bytes(b'edited after completion')
        async with bridge(command, workspace, password) as wire:
            await wire.rpc('workspace.unlock', id=work_id)
            await connect()
            assert [x['transferId'] for x in (await rpc('queue'))['items']] == [group]
            await rpc('continue', transferId=group, confirmed=True, operationId='tree')
            await wire.take(event='sftp.bytes', operationId='tree', bytes=offset + len(b'first'))
            assert (target / 'before').read_bytes() == b'edited after completion'
            assert (target / 'tree' / 'sub' / 'data.bin').read_bytes() == data and not part.exists()
            print('PASS folder upload, multi-download through shutdown, committed entries skipped and exact bytes restored')

            single = target / 'upload'
            single.write_bytes(b'original')
            await rpc('download', remotePath='/upload', localPath=str(single), progress=True, replace=True, fail=True)
            assert single.read_bytes() == b'original'
            job = await stage('download', single, '/upload', replace=True, confirmed=True)
            ticket = await paused(job, 'download')
            await wire.rpc('session.close', sessionId='a')
            await wire.reply(ticket, fail=True)
            single.write_bytes(b'changed after disconnect')
            await connect()
            assert (await rpc('queue'))['items'][0]['transferId'] == job
            assert '目标' in await rpc('continue', transferId=job, confirmed=True, fail=True)
            assert single.read_bytes() == b'changed after disconnect'
            await rpc('discard', transferId=job, confirmed=True)
            assert not list(target.rglob('*.partial'))
            await rpc('download', remotePath='/upload', localPath=str(single), progress=True, replace=True, confirmed=True)
            assert single.read_bytes() == data
            await rpc('downloadMany', remotePaths=['/before'], localPath=str(target), replace=True, confirmed=True)
            assert (target / 'before').read_bytes() == b'first'
            print('PASS confirmed single and multiple replacements, changed destination refusal and explicit partial cleanup')

            job = await stage('upload', local, '/changed')
            ticket = await paused(job, 'upload')
            await rpc('cancel', operationId='pause', keepPartial=True)
            await wire.reply(ticket, fail=True)
            local.write_bytes(b'new source')
            assert '源文件' in await rpc('continue', transferId=job, confirmed=True, fail=True)
            assert not (remote / 'changed').exists()
            record, = journal.glob('*.apx')
            payload = record.read_bytes()
            record.write_bytes(payload[:-1])
            assert (await rpc('queue'))['invalid'] == 1
            await rpc('continue', transferId=job, confirmed=True, fail=True)
            record.write_bytes(payload)
            await rpc('discard', transferId=job, confirmed=True)
            assert not (await rpc('queue'))['items'] and not list(journal.iterdir()) and not list(remote.rglob('*.partial'))
            await wire.rpc('session.close', sessionId='a')
            print('PASS changed source, damaged journal rejection and finished queue cleanup')


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    with tempfile.TemporaryDirectory(prefix='portable-resume-') as temp:
        async with asyncio.timeout(75):
            await exercise(command, Path(temp).resolve())


if __name__ == '__main__':
    asyncio.run(main(sys.argv[1:]))
