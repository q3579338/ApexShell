"""Run against a built bridge with: python loopback.py dotnet /path/to/ApexShell.Bridge.dll

Requires asyncssh. All hosts, keys, credentials, workspaces and files are temporary.
The simulated shells echo bytes and return fixed counters; they never execute commands.
"""

import asyncio
import base64
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile

import asyncssh


class Wire:
    def __init__(self, process, password, *other_secrets):
        self.process = process
        self.secrets = [value.encode() for value in (password, *other_secrets)]
        self.pending = []
        self.ticket = 0

    def send(self, method, **args):
        self.ticket += 1
        request = dict(id=self.ticket, method=method, args=args)
        self.process.stdin.write(json.dumps(request).encode() + b'\n')
        return self.ticket

    async def take(self, **selector):
        async with asyncio.timeout(15):
            while True:
                for i, message in enumerate(self.pending):
                    if all(message.get(key) == value for key, value in selector.items()):
                        return self.pending.pop(i)
                line = await self.process.stdout.readline()
                assert line and not any(value in line for value in self.secrets), 'bridge closed or echoed a credential'
                self.pending.append(json.loads(line))

    async def reply(self, ticket, fail=False):
        response = await self.take(id=ticket)
        assert ('error' in response) == fail, response.get('error', 'expected rejection')
        return response.get('error' if fail else 'result')

    async def rpc(self, method, fail=False, **args):
        return await self.reply(self.send(method, **args), fail)

    async def output(self, tab, expected):
        data = bytearray()
        while len(data) < len(expected):
            msg = await self.take(sessionId=tab, event='session.output')
            data.extend(base64.b64decode(msg['data'], validate=True))
            await self.rpc('session.ack', sessionId=tab, seq=msg['seq'])
        assert data == expected, 'terminal bytes changed'

    async def input(self, tab, text):
        await self.rpc('session.input', sessionId=tab, data=base64.b64encode(text.encode()).decode())


async def shell(process):
    if process.command:
        if process.command == "LC_ALL=C head -c 1048576 /dev/zero":
            process.stdout.write(bytes(1 << 20))
            await process.stdout.drain()
            process.exit(0)
        elif process.command.startswith("export LC_ALL=C; current=") and "Fri Dec 11 10:11:12 2026" in process.command and process.command.endswith(" -TERM 98765"):
            # A synthetic process record. Never execute anything from this channel.
            process.exit(0)
        elif 'MemAvailable:' in process.command:
            process.stdout.write(b'cpu 1000 450\nmem 8888 666\ndisk 800 100\nnet 256 400\n98765 3.5 1.0 42 Fri Dec 11 10:11:12 2026 fixture\n')
            process.exit(0)
        else:
            process.exit(1)
        return
    process.stdout.write(b'\x00\xff\x1b[32mready\x1b[0m\n')
    while True:
        try:
            line = await process.stdin.readline()
        except asyncssh.TerminalSizeChanged as event:
            process.stdout.write(('%dx%d\n' % event.term_size[:2]).encode())
            continue
        if not line or line == b'finish\n':
            process.exit(0)
            return
        process.stdout.write(b'x' * (1 << 20) if line == b'burst\n' else line)


async def exercise(wire, root, password, client_key):
    listeners = []
    auth = []
    writing = asyncio.Event()
    release = asyncio.Event()
    release.set()
    slow = False
    active = peak = 0

    class Server(asyncssh.SSHServer):
        def password_auth_supported(self):
            return True

        def validate_password(self, username, value):
            auth.append(username)
            return username == 'fixture' and secrets.compare_digest(value, password)

        def public_key_auth_supported(self):
            return True

        def validate_public_key(self, username, key):
            return username == 'fixture' and key == client_key.convert_to_public()

    class Files(asyncssh.SFTPServer):
        async def write(self, file_obj, offset, data):
            nonlocal active, peak
            if offset == 0:
                writing.set()
                active += 1
                peak = max(active, peak)
                try:
                    await release.wait()
                    await asyncio.sleep(0.15 if slow else 0.04)
                finally:
                    active -= 1
            return super().write(file_obj, offset, data)

    async def listen(folder):
        key = asyncssh.generate_private_key('ssh-ed25519')
        listener = await asyncssh.listen(
            '127.0.0.1', 0, server_factory=Server, server_host_keys=[key], config=None,
            process_factory=shell, line_editor=False, encoding=None,
            sftp_factory=lambda channel: Files(channel, chroot=os.fsencode(folder)))
        listeners.append(listener)
        return listener.get_port(), key.get_fingerprint()

    async def connect(tab, server, fingerprint=None, decision='save', previous=None, **args):
        ticket = wire.send('session.open', sessionId=tab, serverId=server, **args)
        if fingerprint:
            message = await wire.take(sessionId=tab, event='session.hostKey')
            assert message['host'] == '127.0.0.1' and message['fingerprint'] == fingerprint
            assert message['previousFingerprint'] == previous
            await wire.rpc('session.trust', fail=True, sessionId=tab, requestId='stale', decision='save')
            if decision == 'close':
                await wire.rpc('session.close', sessionId=tab)
            else:
                await wire.rpc('session.trust', sessionId=tab, requestId=message['requestId'], decision=decision)
            if decision in ('cancel', 'close'):
                await wire.reply(ticket, fail=True)
                return
        assert (await wire.reply(ticket))['sessionId'] == tab
        await wire.output(tab, b'\x00\xff\x1b[32mready\x1b[0m\n')

    try:
        await wire.rpc('workspace.create', name='Portable fixture')
        servers, keys, folders = [], [], []
        for index in range(5):
            folder = root / f'remote-{index}'
            folder.mkdir()
            folders.append(folder)
            port, fingerprint = await listen(folder)
            keys.append(fingerprint)
            state = await wire.rpc('server.save', name=f'loopback-{index}', host='127.0.0.1',
                                   port=port, username='fixture', password=password)
            servers.append(state['servers'][-1]['id'])
        await connect('refused', servers[0], keys[0], 'cancel')
        await connect('closed', servers[0], keys[0], 'close')
        assert auth == [], 'authentication ran before trust'
        await connect('a', servers[0], keys[0], 'once')
        assert (await wire.rpc('sftp.list', sessionId='a'))['entries'] == []
        before = len(auth)
        await wire.rpc('sftp.list', sessionId='a')
        assert len(auth) == before, 'ordinary directory refresh unexpectedly reconnected'
        assert (await wire.rpc('sftp.list', sessionId='a', reconnect=True))['entries'] == []
        assert len(auth) == before + 1, 'SFTP did not open exactly one fresh connection'
        print('PASS explicit SFTP reconnect and ordinary refresh reuse the live terminal identity')
        await connect('saved', servers[0], keys[0])
        await wire.rpc('session.close', sessionId='saved')
        await wire.rpc('session.open', fail=True, sessionId='bad', serverId=servers[0], secret='incorrect')
        state = await wire.rpc('server.save', name='temporary', host='127.0.0.1',
                               port=listeners[0].get_port(), username='fixture')
        temporary = state['servers'][-1]['id']
        await wire.rpc('session.open', fail=True, sessionId='unset', serverId=temporary)
        await connect('temporary', temporary, secret=password)
        await wire.rpc('session.close', sessionId='temporary')
        assert not (await wire.rpc('workspace.state'))['servers'][-1]['hasPassword']
        state = await wire.rpc('server.save', name='desktop', host='127.0.0.1', protocol='rdp',
                               port=listeners[0].get_port(), username='fixture')
        await wire.rpc('session.open', fail=True, sessionId='rdp', serverId=state['servers'][-1]['id'], secret=password)
        await wire.rpc('workspace.lock', fail=True)
        await wire.rpc('session.open', fail=True, sessionId='a', serverId=servers[0])
        await wire.rpc('session.input', fail=True, sessionId='a', data='%%%')
        await wire.input('a', '回环 Ω\n')
        await wire.output('a', '回环 Ω\n'.encode())
        await wire.rpc('session.resize', sessionId='a', cols=113, rows=37)
        await wire.output('a', b'113x37\n')
        assert (await wire.rpc('session.monitor', sessionId='a'))['memoryBytes'] == 8888
        r = await wire.rpc('session.speed', sessionId='a')
        assert r['seconds'] > 0 and r['bytes'] == 1048576
        row = dict(sessionId='a', pid=98765, name='fixture', startTime='Fri Dec 11 10:11:12 2026', confirmed=True)
        for bad in [dict(pid=1), dict(confirmed=False), dict(startTime='Fri Dec 11 10:12:12 2026'), dict(name='changed')]:
            await wire.rpc('session.stopProcess',fail=True,**(row|bad))
        assert (await wire.rpc('session.stopProcess',**row))['ok']
        print('PASS fixed-size SSH speed test, synthetic process confirmation and changed sample rejection')
        print('PASS host decisions, cancellation, stored/one-time credentials, raw output, input, resize, monitor')

        for index, tab in enumerate('bcde', start=1):
            await connect(tab, servers[index], keys[index])
        local = root / 'source.bin'
        local.write_bytes(secrets.token_bytes(64007))
        remote = '/回环 文件.bin'
        result = await wire.rpc('sftp.batchUpload', sessionIds=['a', 'b', 'c', 'd', 'e', 'a', 'gone'],
                                localPath=str(local), remotePath=remote, operationId='batch')
        assert [r['ok'] for r in result['results']] == [True, True, True, True, True, False], result
        progress = [await wire.take(event='sftp.progress', operationId='batch') for _ in range(6)]
        assert [m['completed'] for m in progress] == [1, 2, 3, 4, 5, 6]
        assert progress[-1]['uploaded'] == 5 and progress[-1]['total'] == 6
        repeated = await wire.rpc('sftp.batchUpload', sessionIds=['a', 'b'], localPath=str(local),
                                  remotePath=remote, operationId='repeat')
        assert all(r['skipped'] and not r['ok'] for r in repeated['results'])
        assert (await wire.take(event='sftp.progress', operationId='repeat', completed=2))['skipped'] == 2
        assert 1 <= peak <= 4 and all((f / remote[1:]).read_bytes() == local.read_bytes() for f in folders)
        listing = await wire.rpc('sftp.list', sessionId='a')
        assert listing['path'] == listing['home'] and listing['entries'][0]['path'] == remote
        target = root / 'download.bin'
        await wire.rpc('sftp.download', sessionId='a', localPath=str(target), remotePath=remote)
        assert target.read_bytes() == local.read_bytes()
        local.write_bytes(b'new data')
        await wire.rpc('sftp.upload', fail=True, sessionId='a', localPath=str(local), remotePath=remote)
        assert (folders[0] / remote[1:]).read_bytes() == target.read_bytes()
        await wire.rpc('sftp.upload', sessionId='a', localPath=str(local), remotePath=remote, replace=True)
        await wire.rpc('sftp.download', fail=True, sessionId='a', localPath=str(target), remotePath=remote)
        assert target.read_bytes() != local.read_bytes()
        await wire.rpc('sftp.download', sessionId='a', localPath=str(target), remotePath=remote, replace=True)
        assert target.read_bytes() == local.read_bytes()
        print(f'PASS independent SFTP targets, peak {peak} concurrent writes, mixed results, overwrite guards')

        # Keep the first four workers busy, then reuse the final tab ID for a new connection.
        writing.clear()
        release.clear()
        ticket = wire.send('sftp.batchUpload', sessionIds=list('abcde'), localPath=str(local),
                           remotePath='/queued.bin', operationId='queued')
        await asyncio.wait_for(writing.wait(), 5)
        busy = await asyncio.wait_for(wire.rpc('sftp.list', sessionId='a', reconnect=True, fail=True), 3)
        assert '当前有文件操作' in busy, busy
        await wire.rpc('session.close', sessionId='e')
        await wire.take(sessionId='e', event='session.closed')
        await connect('e', servers[4])
        release.set()
        queued = await wire.reply(ticket)
        assert [r['ok'] for r in queued['results']] == [True, True, True, True, False]
        assert not (folders[4] / 'queued.bin').exists()
        print('PASS queued upload cannot follow a closed and reused tab ID')

        # A disconnect only fails that target. It must not cancel the remaining files for healthy sessions.
        writing.clear()
        release.clear()
        ticket = wire.send('sftp.batchUpload', sessionIds=['a', 'e'], localPath=str(local),
                           remotePath='/disconnect.bin', operationId='lost-one')
        await asyncio.wait_for(writing.wait(), 5)
        close = wire.send('session.close', sessionId='e')
        await asyncio.sleep(.1)
        release.set()
        await wire.reply(close)
        await wire.take(event='session.closed', sessionId='e')
        part = (await wire.reply(ticket))['results']
        assert part[0]['ok'] and not part[1]['ok'] and not any(r['cancelled'] for r in part), part
        await connect('e', servers[4])
        print('PASS single-target disconnect does not cancel the batch')

        slow = True
        writing.clear()
        local.write_bytes(secrets.token_bytes(1 << 20))
        ticket = wire.send('sftp.batchUpload', sessionIds=list('abcd'), localPath=str(local),
                           remotePath='/cancel.bin', operationId='cancel')
        await asyncio.wait_for(writing.wait(), 5)
        assert (await wire.rpc('sftp.cancel', operationId='cancel'))['cancelled']
        assert all(r['cancelled'] for r in (await wire.reply(ticket))['results'])
        assert not (await wire.rpc('sftp.cancel', operationId='cancel'))['cancelled']
        for folder in folders:
            assert not (folder / 'cancel.bin').exists() and not list(folder.glob('*.partial'))
        print('PASS cancellation before commit, cleanup of temporary files')

        # Rotate the listener while an old shell remains connected. Its new SFTP connection
        # must reject the different key, even if another tab might later save the change.
        await connect('old', servers[0])
        port = listeners[0].get_port()
        replacement = asyncssh.generate_private_key('ssh-ed25519')
        listeners[0].update(server_host_keys=[replacement])
        changed = replacement.get_fingerprint()
        before = len(auth)
        await wire.rpc('sftp.list', fail=True, sessionId='old')
        assert len(auth) == before
        await connect('changed', servers[0], changed, 'once', keys[0])
        await connect('replace', servers[0], changed, 'save', keys[0])
        await connect('pinned', servers[0])
        private = root / 'generated.key'
        private.write_bytes(client_key.export_private_key())
        managed = (await wire.rpc('key.import', path=str(private), name='generated'))['keys'][0]['id']
        private.unlink()
        state = await wire.rpc('server.save', host='127.0.0.1', port=port, username='fixture', managedKeyId=managed)
        await connect('managed', state['servers'][-1]['id'])
        print('PASS changed key, one-time vs saved replacement, SFTP peer matching, managed key login')

        await wire.input('a', 'burst\n')
        chunks = [await wire.take(sessionId='a', event='session.output') for _ in range(12)]
        seq = chunks[0]['seq']
        assert [c['seq'] for c in chunks] == list(range(seq, seq + 12))
        for ack in (99999, seq, seq):
            await wire.rpc('session.ack', sessionId='a', seq=ack)
        assert (await wire.take(sessionId='a', event='session.output'))['seq'] == seq + 12
        await wire.input('b', 'finish\n')
        await wire.take(sessionId='b', event='session.closed')
        await wire.rpc('session.close', sessionId='a')
        await wire.take(sessionId='a', event='session.closed')
        assert not any(m.get('event') == 'session.output' for m in wire.pending)
        for tab in ['c', 'd', 'e', 'old', 'changed', 'replace', 'pinned', 'managed']:
            await wire.rpc('session.close', sessionId=tab)
        assert not (await wire.rpc('workspace.lock'))['unlocked']
        print('PASS 12-block flow control, duplicate and stale acknowledgments, remote EOF and blocked-tab close')

        # A fresh migration uses a single generated key for two local SSH fixtures. Prove the mapping
        # works after the original files are gone and the encrypted backup is restored elsewhere.
        await wire.rpc('workspace.create', name='Synthetic key migration')
        source = root / 'sample-client'
        (source / 'conn').mkdir(parents=True)
        targets = [await listen(folders[i]) for i in range(2)]
        for i, (port, _) in enumerate(targets):
            row = dict(id=str(i), name=f'fixture-{i}', user_name='fixture', port=port, host='127.0.0.1',
                       authentication_type=2, secret_key_id='key-1')
            (source / 'conn' / f'{i}_connect_config.json').write_text(json.dumps(row), encoding='utf8')
        raw = client_key.export_private_key()
        wire.secrets.extend([b'PRIVATE KEY', base64.b64encode(raw)[:48]])
        config = source / 'config.json'
        config.write_text(json.dumps({'secret_key_list': [
            {'id': 'key-1', 'name': 'Local fixture', 'key_data': base64.b64encode(raw).decode()}]}), encoding='utf8')
        plan = await wire.rpc('import.folder', source='FinalShell', path=str(source), matchKeys=True)
        assert len(plan['keyGroups']) == 1 and plan['keyGroups'][0]['kind'] == 'match'
        result = await wire.rpc('import.apply', previewId=plan['previewId'], indexes=[0, 1],
                                keyChoices=[dict(token=plan['keyGroups'][0]['token'])])
        config.unlink()
        assert len(result['keys']) == 1 and all(s['managedKeyId'] == result['keys'][0]['id'] for s in result['servers'])
        archive = root / 'roundtrip.apexbak'
        await wire.rpc('workspace.export', path=str(archive), password=password)
        summary = await wire.rpc('workspace.preview', path=str(archive), password=password)
        target = await wire.rpc('workspace.restore', path=str(archive), password=password, digest=summary['digest'])
        assert target['id'] != result['id']
        before = len(auth)
        for i, (port, fingerprint) in enumerate(targets):
            server = next(s for s in target['servers'] if s['port'] == port)
            tab = f'restored{i}'
            await connect(tab, server['id'], fingerprint)
            await wire.rpc('sftp.list', sessionId=tab)
            await wire.rpc('session.close', sessionId=tab)
        assert len(auth) == before, 'key login unexpectedly attempted password auth'
        print('PASS FinalShell Ed25519 key import, source removed, encrypted restore, two SSH and SFTP logins')
    finally:
        release.set()
        wire.process.stdin.close()
        for listener in listeners:
            listener.close()
            await asyncio.wait_for(listener.wait_closed(), 10)


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    password = secrets.token_hex(32)
    with tempfile.TemporaryDirectory(prefix='portable-sessions-') as directory:
        root = Path(directory)
        process = await asyncio.create_subprocess_exec(
            *command, str(root / 'workspace'), stdin=asyncio.subprocess.PIPE,
            stdout=asyncio.subprocess.PIPE, limit=1 << 20,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        try:
            async with asyncio.timeout(90):
                await exercise(Wire(process, password), root, password, asyncssh.generate_private_key('ssh-ed25519'))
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
