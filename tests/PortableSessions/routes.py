"""python routes.py dotnet /path/to/ApexShell.Bridge.dll (requires asyncssh and psutil).

Place the bundled xray[.exe] alongside the test bridge to exercise VLESS. Without
it, check the missing-component rejection. All destinations are local fixtures.
"""

import asyncio
import base64
from collections import Counter
from contextlib import AsyncExitStack
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import uuid

import asyncssh
import psutil

from loopback import Wire, shell


HOST = '127.0.0.1'
IP = socket.inet_aton(HOST)
READY = b'\x00\xff\x1b[32mready\x1b[0m\n'


async def pipe(reader, writer, port):
    # Only call this with the local test server's actual port, never a client-supplied address.
    upstream, remote = await asyncio.open_connection(HOST, port)

    async def copy(source, target):
        try:
            while chunk := await source.read(65536):
                target.write(chunk)
                await target.drain()
        finally:
            target.close()

    await asyncio.gather(copy(reader, remote), copy(upstream, writer), return_exceptions=True)


async def roundtrip(port):
    reader, writer = await asyncio.open_connection(HOST, port)
    try:
        payload = secrets.token_bytes(32771)
        writer.write(payload)
        await writer.drain()
        assert await asyncio.wait_for(reader.readexactly(len(payload)), 5) == payload
    finally:
        writer.close()


async def exercise(stack, wire, root, xray, password, jump_password, proxy_password, node_id):
    user = secrets.token_hex(10)
    remote = root / 'remote'
    remote.mkdir()
    hits = Counter()
    reject_sftp = False
    child = psutil.Process(wire.process.pid)
    key = asyncssh.generate_private_key('ssh-ed25519')
    jump_key = asyncssh.generate_private_key('ssh-ed25519')
    client_key = asyncssh.generate_private_key('ssh-ed25519')

    async def listen(handler):
        async def run(reader, writer):
            try:
                await handler(reader, writer)
            except (ConnectionError, asyncio.IncompleteReadError):
                pass
            finally:
                writer.close()

        listener = await stack.enter_async_context(await asyncio.start_server(run, HOST, 0))
        return listener.sockets[0].getsockname()[1]

    async def echo(reader, writer):
        while data := await reader.read(65536):
            writer.write(data)
            await writer.drain()

    async def trap(reader, writer):
        hits['direct'] += 1

    # The configured target is a trap. Only the test route knows the SSH and echo backend ports.
    dest, rdp_dest, echo_port = await listen(trap), await listen(trap), await listen(echo)

    class Target(asyncssh.SSHServer):
        login = password

        def password_auth_supported(self):
            return True

        def validate_password(self, username, value):
            return username == user and secrets.compare_digest(value, self.login)

        def connection_requested(self, host, port, *args):
            return host == HOST and port == echo_port

        def server_requested(self, host, port):
            return host == HOST and port == reverse

    class Jump(Target):
        login = jump_password

        def public_key_auth_supported(self):
            return True

        def validate_public_key(self, username, public):
            return username == user and public == client_key.convert_to_public()

        def connection_requested(self, host, port, *args):
            if host != HOST or port != backend:
                return False
            hits['jump'] += 1
            return True

        def server_requested(self, host, port):
            return False

    async def ssh(factory, host_key):
        server = await stack.enter_async_context(asyncssh.listen(
            HOST, 0, server_factory=factory, server_host_keys=[host_key], config=None,
            process_factory=shell, line_editor=False, encoding=None,
            sftp_factory=lambda channel: asyncssh.SFTPServer(channel, chroot=os.fsencode(remote))))
        return server.get_port()

    backend, jump_port = await ssh(Target, key), await ssh(Jump, jump_key)

    async def proxy(kind, reader, writer):
        if reject_sftp:
            hits['blocked'] += 1
            return
        port = dest.to_bytes(2, 'big')
        if kind == 'http':
            request = await reader.readuntil(b'\r\n\r\n')
            assert request.startswith(f'CONNECT {HOST}:{dest} '.encode())
            auth = base64.b64encode(f'{user}:{proxy_password}'.encode())
            assert b'Proxy-Authorization: Basic ' + auth + b'\r\n' in request
            writer.write(b'HTTP/1.1 200 Connection established\r\n\r\n')
        elif kind == 'socks4':
            assert await reader.readexactly(8) == b'\x04\x01' + port + IP
            assert await reader.readuntil(b'\x00') == user.encode() + b'\x00'
            writer.write(b'\x00\x5a' + port + IP)
        elif kind == 'socks5':
            async def field():
                return await reader.readexactly((await reader.readexactly(1))[0])

            assert await reader.readexactly(1) == b'\x05' and 2 in await field()
            writer.write(b'\x05\x02')
            assert await reader.readexactly(1) == b'\x01'
            assert await field() == user.encode() and await field() == proxy_password.encode()
            writer.write(b'\x01\x00')
            assert await reader.readexactly(10) == b'\x05\x01\x00\x01' + IP + port
            writer.write(b'\x05\x00\x00\x01' + IP + port)
        else:
            assert kind == 'tcprelay'
        hits[kind] += 1
        await pipe(reader, writer, backend)

    async def node(reader, writer):
        # Accept only this run's temporary raw TCP node identity and its two fake endpoints.
        assert await reader.readexactly(17) == b'\x00' + uuid.UUID(node_id).bytes
        await reader.readexactly((await reader.readexactly(1))[0])
        assert await reader.readexactly(1) == b'\x01'
        target = int.from_bytes(await reader.readexactly(2), 'big')
        assert target in (dest, rdp_dest) and await reader.readexactly(5) == b'\x01' + IP
        hits['vless' if target == dest else 'rdp'] += 1
        writer.write(b'\x00\x00')
        await pipe(reader, writer, backend if target == dest else echo_port)

    async def save(name, port, **kwargs):
        state = await wire.rpc('server.save', name=name, host=HOST, username=user, port=port, **kwargs)
        return state['servers'][-1]

    async def trust(tab, port, host_key, decision):
        message = await wire.take(event='session.hostKey', sessionId=tab)
        assert (message['host'], message['port']) == (HOST, port)
        assert message['fingerprint'] == host_key.get_fingerprint()
        await wire.rpc('session.trust', sessionId=tab, requestId=message['requestId'], decision=decision)

    async def connect(tab, server, *peers, **kwargs):
        ticket = wire.send('session.open', sessionId=tab, serverId=server['id'], **kwargs)
        for peer in peers:
            await trust(tab, *peer)
        await wire.reply(ticket)
        await wire.output(tab, READY)

    async def check_route(tab, before=0):
        assert (await wire.rpc('session.monitor', sessionId=tab))['memoryBytes'] == 8888
        assert hits[tab] == before + 1
        assert (await wire.rpc('sftp.list', sessionId=tab))['entries'] == []
        assert hits[tab] == before + 2 and hits['direct'] == 0

    await wire.rpc('workspace.create', name='Route fixtures')
    for kind in ('http', 'socks4', 'socks5', 'tcprelay'):
        port = await listen(lambda r, w, kind=kind: proxy(kind, r, w))
        route = dict(kind=kind, host=HOST, port=port, user=user)
        server = await save(kind, dest, network=route, password=password)
        args = {}
        if kind in ('http', 'socks5'):
            await wire.rpc('session.open', fail=True, sessionId=kind, serverId=server['id'])
            args['proxyPassword'] = proxy_password
        await connect(kind, server, (dest, key, 'once'), **args)
        # Editing a profile must not redirect SFTP on the already-open tab.
        await wire.rpc('server.save', id=server['id'], network=dict(kind='direct'))
        await wire.rpc('session.open', fail=True, sessionId='stale', serverId=server['id'],
                       expectedVersion=server['version'], **args)
        if kind == 'socks5':
            reject_sftp = True
            await wire.rpc('sftp.list', fail=True, sessionId=kind)
            assert hits['blocked'] == 1 and hits['direct'] == 0
            reject_sftp = False
        await check_route(kind)
        await wire.rpc('session.close', sessionId=kind)
    print('PASS HTTP CONNECT, SOCKS4/5 and TCP relay; terminal, monitor and SFTP keep their original route')

    jump = await save('jump host', jump_port)
    via = await save('through jump', backend, password=password, network=dict(kind='jump', jumpId=jump['id']))
    await wire.rpc('session.open', fail=True, sessionId='jump', serverId=via['id'])
    await connect('jump', via, (jump_port, jump_key, 'save'), (backend, key, 'save'), jumpSecret=jump_password)
    await check_route('jump')
    await wire.rpc('session.close', sessionId='jump')
    await wire.rpc('server.save', id=jump['id'], password=jump_password)
    await connect('jump', via)
    await check_route('jump', 2)
    await wire.rpc('session.close', sessionId='jump')
    private = root / 'fixture.key'
    private.write_bytes(client_key.export_private_key())
    managed = (await wire.rpc('key.import', name='temporary', path=str(private)))['keys'][0]['id']
    private.unlink()
    await wire.rpc('server.save', id=jump['id'], managedKeyId=managed)
    await connect('jump', via)
    await check_route('jump', 4)
    await wire.rpc('session.close', sessionId='jump')
    print('PASS distinct jump and destination pins, one-time and saved jump passwords, managed jump key')

    with socket.socket() as first, socket.socket() as second:
        first.bind((HOST, 0))
        second.bind((HOST, 0))
        local, reverse = first.getsockname()[1], second.getsockname()[1]
        rules = [dict(remote=remote, port=port, destination=HOST, destinationPort=echo_port)
                 for remote, port in ((False, local), (True, reverse))]
        server = await save('forwards', backend, password=password, forwards=rules, enableExecChannel=False)
    await connect('tunnels', server)
    await wire.rpc('session.monitor', fail=True, sessionId='tunnels')
    await wire.rpc('session.speed', fail=True, sessionId='tunnels')
    await wire.rpc('session.stopProcess', fail=True, sessionId='tunnels', confirmed=True, pid=901, name='fixture', startTime='unavailable')
    await asyncio.gather(roundtrip(local), roundtrip(reverse))
    await wire.rpc('session.close', sessionId='tunnels')
    # Bind the first port, fail on a second occupied one, and verify partial startup unwinds.
    rules[1].update(remote=False, port=echo_port)
    await wire.rpc('server.save', id=server['id'], forwards=rules)
    await wire.rpc('session.open', fail=True, sessionId='occupied', serverId=server['id'])
    assert not any(c.status == psutil.CONN_LISTEN for c in child.net_connections('tcp'))
    print('PASS local and remote loopback tunnels, disabled exec, cleanup after a conflicting bind')

    port = await listen(node)
    state = await wire.rpc('node.save', name='temporary', link=f'vless://{node_id}@{HOST}:{port}?type=tcp')
    route = dict(kind='vless', nodeId=state['nodes'][0]['id'])
    via = await save('ssh via node', dest, password=password, network=route)
    desktop = await save('rdp via node', rdp_dest, protocol='rdp', network=route)
    if not xray.is_file():
        await wire.rpc('session.open', fail=True, sessionId='missing', serverId=via['id'])
        await wire.rpc('rdp.file', fail=True, serverId=desktop['id'])
        assert hits['direct'] == hits['vless'] == hits['rdp'] == 0
        print('PASS missing Xray rejected for SSH and RDP without fallback; real node test requires bundled Xray')
        return

    def processes(count):
        # Windows may attach a hidden console host to the bridge itself.
        children = [p for p in child.children() if os.name != 'nt' or p.name().lower() != 'conhost.exe']
        assert len(children) == count
        for proc in children:
            assert Path(proc.exe()).samefile(xray)
            assert proc.cmdline()[1:] == ['run', '-format', 'json', '-config', 'stdin:']
            endpoints = [c.laddr.ip for c in proc.net_connections('tcp') if c.status == psutil.CONN_LISTEN]
            assert endpoints == [HOST]
        return children

    invalid = await save('invalid node', rdp_dest, protocol='rdp', network=dict(
        kind='vless', link=f'vless://{node_id}@{HOST}:{port}?encryption=invalid'))
    await wire.rpc('rdp.file', fail=True, serverId=invalid['id'])
    assert not (await wire.rpc('rdp.list'))['items']
    processes(0)
    ticket = wire.send('session.open', sessionId='rejected', serverId=via['id'])
    await trust('rejected', dest, key, 'cancel')
    await wire.reply(ticket, fail=True)
    processes(0)
    before = hits['vless']
    with socket.socket() as first, socket.socket() as second:
        first.bind((HOST, 0))
        second.bind((HOST, 0))
        local, reverse = first.getsockname()[1], second.getsockname()[1]
        mappings = [dict(remote=remote, port=port, destination=HOST, destinationPort=echo_port)
                    for remote, port in ((False, local), (True, reverse))]
        await wire.rpc('server.save', id=via['id'], forwards=mappings)
    await connect('vless', via, (dest, key, 'once'))
    await check_route('vless', before)
    await asyncio.gather(roundtrip(local), roundtrip(reverse))
    assert hits['direct'] == 0 and hits['vless'] == before + 2
    processes(1)
    await wire.rpc('session.close', sessionId='vless')
    processes(0)
    await wire.rpc('server.save', id=via['id'], forwards=[])
    print('PASS real Xray VLESS with SSH, SFTP, monitor, both tunnels, stdin-only launch and child cleanup on rejection and close')

    async def open_desktop():
        result = await wire.rpc('rdp.file', serverId=desktop['id'])
        lines = result['content'].splitlines()
        local = int(next(line[14:] for line in lines if line.startswith('server port:i:')))
        assert f'full address:s:{HOST}:{local}' in lines and local != rdp_dest
        return result['leaseId'], local

    first, port_a = await open_desktop()
    second, port_b = await open_desktop()
    assert port_a != port_b and first != second and not hits['rdp']
    await wire.rpc('workspace.lock', fail=True)
    reader, writer = await asyncio.open_connection(HOST, port_a)
    try:
        marker = secrets.token_bytes(64)
        writer.write(marker)
        assert await reader.readexactly(len(marker)) == marker
        items = (await wire.rpc('rdp.list'))['items']
        assert {item['leaseId']: item['connected'] for item in items} == {first: True, second: False}
        assert (await wire.rpc('rdp.close', leaseId=first))['closed']
        assert not (await wire.rpc('rdp.close', leaseId=first))['closed']
        assert not await reader.read(1)
    finally:
        writer.close()
    await roundtrip(port_b)
    assert hits['rdp'] == 2 and not hits['direct']
    print('PASS independent RDP leases, no target probe, fixed target, live-client status and active close')

    await connect('leaving', via, (dest, key, 'once'))
    children = processes(2)
    wire.process.stdin.close()
    assert await asyncio.wait_for(wire.process.wait(), 8) == 0
    assert not any(proc.is_running() for proc in children)
    print('PASS bridge stdin EOF cleans up both SSH and RDP Xray children')


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    command[-1] = str(Path(command[-1]).resolve(strict=True))
    xray = Path(command[-1]).with_name('xray.exe' if os.name == 'nt' else 'xray')
    credentials = [secrets.token_hex(24) for _ in range(3)] + [str(uuid.uuid4())]
    with tempfile.TemporaryDirectory(prefix='portable-routes-') as directory:
        root = Path(directory)
        process = await asyncio.create_subprocess_exec(
            *command, str(root / 'workspace'), cwd=root, stdin=asyncio.subprocess.PIPE,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE, limit=1 << 20,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        wire = Wire(process, *credentials)
        try:
            async with AsyncExitStack() as stack, asyncio.timeout(90):
                await exercise(stack, wire, root, xray, *credentials)
        finally:
            process.stdin.close()
            try:
                await asyncio.wait_for(process.wait(), 8)
            except asyncio.TimeoutError:
                process.kill()
                await process.wait()
        assert process.returncode == 0 and not await process.stderr.read()
        for path in root.rglob('*'):
            if path.is_file():
                data = path.read_bytes()
                assert not any(secret in data for secret in wire.secrets)
        print('PASS no plaintext fixture credentials in IPC, stderr or temporary workspace')


if __name__ == '__main__':
    asyncio.run(main(sys.argv[1:]))
