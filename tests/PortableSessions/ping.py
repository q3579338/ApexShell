"""Run python -B tests/PortableSessions/ping.py dotnet /path/to/ApexShell.Bridge.dll.

Only the ICMP loopback address is used. The temporary SSH listener sends fixture
responses, never runs a shell command, and requires no real credentials.
"""
import asyncio
from pathlib import Path
import subprocess
import sys
import tempfile

import asyncssh

from loopback import Wire


async def exercise(wire):
    class Server(asyncssh.SSHServer):
        def begin_auth(self, username):
            return False

    samples = [(0, b'time=1.75 ms', b''), (1, b'1 packets transmitted, 0 received, 100% packet loss', b''),
               (127, b'', b''), (1, b'', b'Operation not permitted')]
    received = []
    pending = asyncio.Event()
    release = asyncio.Event()
    active = peak = 0

    async def respond(stream):
        nonlocal active, peak
        if not stream.command:
            await stream.stdin.read()
            return
        index = len(received)
        received.append(stream.command)
        active += 1
        peak = max(active, peak)
        try:
            if index >= len(samples):
                pending.set()
                await release.wait()
                return
            await asyncio.sleep(.06)
            code, text, error = samples[index]
            stream.stdout.write(text)
            stream.stderr.write(error)
            stream.exit(code)
        finally:
            active -= 1

    key = asyncssh.generate_private_key('ssh-ed25519')
    listener = await asyncssh.listen('127.0.0.1', 0, server_factory=Server, server_host_keys=[key],
                                     process_factory=respond, config=None, line_editor=False, encoding=None)
    try:
        await wire.rpc('workspace.create', name='Ping loopback')
        state = await wire.rpc('server.save', name='loopback', host='127.0.0.1', username='fixture',
                               port=listener.get_port())
        saved = state['servers'][0]
        target = dict(serverId=saved['id'], expectedVersion=saved['version'])
        for tab in 'abcd':
            ticket = wire.send('session.open', sessionId=tab, secret='', **target)
            if tab == 'a':
                prompt = await wire.take(event='session.hostKey', sessionId=tab)
                assert prompt['fingerprint'] == key.get_fingerprint()
                await wire.rpc('session.trust', sessionId=tab, requestId=prompt['requestId'], decision='save')
            await wire.reply(ticket)

        for ids in [list('abcde'), ['a', 'a']]:
            await wire.rpc('session.ping', fail=True, operationId='limit', sessionIds=ids, **target)
        for expected in [None, 'stale']:
            await wire.rpc('session.ping', fail=True, operationId='changed', sessionIds=[],
                           serverId=saved['id'], expectedVersion=expected)
        assert not received
        stats = await wire.rpc('session.ping', operationId='round', sessionIds=list('abcd'), **target)
        local, *remotes = stats['results']
        assert local['sessionId'] is None
        assert local['state'] in ('Reply', 'PermissionDenied', 'Unavailable'), local
        assert [r['sessionId'] for r in remotes] == list('abcd')
        assert sorted(r['state'] for r in remotes) == ['MissingPing', 'NoReply', 'PermissionDenied', 'Reply']
        assert next(r['milliseconds'] for r in remotes if r['state'] == 'Reply') == 1.75
        assert received == ["LC_ALL=C ping -n -c 1 -W 2 '127.0.0.1'"] * 4 and peak <= 3
        blocked = await wire.rpc('session.ping', operationId='repeat', sessionIds=['a'], **target)
        assert 0 < blocked['retryAfter'] <= 5000 and blocked['results'] == [] and len(received) == 4
        print(f"PASS loopback ICMP ({local['state']}), four simulated SSH origins, bounded rounds and version checks")

        await asyncio.sleep(blocked['retryAfter'] / 1000 + .05)
        ticket = wire.send('session.ping', operationId='cancel', sessionIds=list('abcd'), **target)
        await asyncio.wait_for(pending.wait(), 3)
        assert not (await wire.rpc('session.ping', operationId='other', cancel=True))['cancelled']
        assert (await wire.rpc('session.ping', operationId='cancel', cancel=True))['cancelled']
        await wire.reply(ticket, fail=True)
        assert len(received) <= 6
        assert not (await wire.rpc('session.ping', operationId='cancel', cancel=True))['cancelled']
        print('PASS cancellation, stale cancellation ID and queued origins skipped')
    finally:
        release.set()
        wire.process.stdin.close()
        listener.close()
        await asyncio.wait_for(listener.wait_closed(), 10)


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    artifacts = Path(__file__).resolve().parents[2] / 'artifacts'
    artifacts.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='preview3-metrics-ping-', dir=artifacts) as root:
        process = await asyncio.create_subprocess_exec(
            *command, str(Path(root) / 'workspace'), stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        try:
            async with asyncio.timeout(35):
                await exercise(Wire(process, 'no-credential-needed'))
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
