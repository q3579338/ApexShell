"""Exercise ZMODEM over an isolated AsyncSSH shell. No shell commands or external rz/sz binaries."""
import asyncio
import binascii
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile

import asyncssh

from loopback import Wire


CANCEL = b'\x18' * 8 + b'\x08' * 8
READY = 0x03000000


def crc(data):
    return binascii.crc_hqx(data, 0).to_bytes(2, 'big')


def quote(data):
    result = bytearray()
    for b in data:
        if b & 0x60:
            result.append(b)
        else:
            result.extend((24, b ^ 64))
    return bytes(result)


def header(kind, value=0, *, binary=False):
    raw = bytes([kind]) + value.to_bytes(4, 'little')
    frame = raw + crc(raw)
    if binary:
        return b'*\x18A' + quote(frame)
    return b'**\x18B' + frame.hex().encode() + b'\r\n' + (b'' if kind in (3, 8) else b'\x11')


def packet(data, end):
    return (quote(data) + b'\x18' + bytes([end]) + quote(crc(data + bytes([end]))) +
            (b'\x11' if end == 0x6b else b''))


def offer(name, size, remaining=1):
    metadata = f'{name}\0{size} 0 0 0 {remaining} {size}\0'.encode()
    return header(4, 0x01000000, binary=True) + packet(metadata, 0x6b)


def contents(data):
    return header(10, binary=True) + packet(data, 0x68) + header(11, len(data), binary=True)


async def exercise(wire, root, password):
    class Server(asyncssh.SSHServer):
        def password_auth_supported(self):
            return True

        def validate_password(self, username, value):
            return username == 'fixture' and secrets.compare_digest(value, password)

    shells = asyncio.Queue()

    async def peer(process):
        assert not process.command
        shells.put_nowait(process)
        await process.wait_closed()

    key = asyncssh.generate_private_key('ssh-ed25519')
    async with asyncssh.listen('127.0.0.1', 0, server_factory=Server, server_host_keys=[key], config=None,
                               process_factory=peer, line_editor=False, encoding=None) as listener:
        await wire.rpc('workspace.create', name='ZMODEM fixtures')
        state = await wire.rpc('server.save', name='loopback', host='127.0.0.1', port=listener.get_port(),
                               username='fixture', password=password)
        tab = 'fixture-zmodem'
        opening = wire.send('session.open', sessionId=tab, serverId=state['servers'][0]['id'])
        identity = await wire.take(event='session.hostKey', sessionId=tab)
        assert identity['fingerprint'] == key.get_fingerprint()
        await wire.rpc('session.trust', sessionId=tab, requestId=identity['requestId'], decision='once')
        await wire.reply(opening)
        shell = await shells.get()
        send = shell.stdout.write

        async def expect(expected):
            actual = await asyncio.wait_for(shell.stdin.readexactly(len(expected)), 5)
            assert actual == expected, 'unexpected ZMODEM frame'

        async def command(text):
            await wire.input(tab, text)
            await expect(text.encode())

        async def event(state, **fields):
            return await wire.take(event='session.zmodem', sessionId=tab, state=state, **fields)

        async def resume():
            # A quiet interval ends the cancellation drain. Ordinary text must pass again.
            await asyncio.sleep(0.55)
            send(b'normal * output\n')
            await wire.output(tab, b'normal * output\n')

        async def receive(name, size):
            await command('sz ' + name + '\r')
            send(header(0))
            await expect(header(1, READY))
            send(offer(name, size))
            return (await event('choose', upload=False, name=name))['requestId']

        for frame in (header(1, READY), header(0)):
            send(frame)
            await expect(CANCEL)
            await resume()
        await command('rz\r')
        send(header(0))
        await expect(CANCEL)
        await resume()
        assert not any(m.get('event') == 'session.zmodem' for m in wire.pending)
        print('PASS unsolicited and wrong-direction handshakes cancelled without a file prompt')

        await command('sz placeholder\r')
        send(header(0))
        await expect(header(1, READY))
        waiting = (await event('waiting'))['requestId']
        await wire.rpc('session.zCancel', sessionId=tab, requestId=waiting)
        await expect(CANCEL)
        await event('cancelled', requestId=waiting)
        await resume()
        print('PASS cancellation while waiting for a file offer')

        source = root / 'source.bin'
        payload = bytes(range(256)) * 3
        large = bytes(range(256)) * 530 + b'last'
        source.write_bytes(large)
        await command('r')
        await command('z\r')
        ready = header(1, READY)
        send(ready[:5])
        send(ready[5:])
        request = (await event('choose', upload=True))['requestId']
        await wire.rpc('session.zUpload', sessionId=tab, requestId='stale', path=str(source), fail=True)
        await wire.rpc('session.zDownload', sessionId=tab, requestId=request, path=str(root / 'wrong'), fail=True)
        await wire.rpc('session.zUpload', sessionId=tab, requestId=request, path='../source.bin', fail=True)
        second_file = root / 'extra.bin'
        second_file.write_bytes(payload)
        await wire.rpc('session.zUpload', sessionId=tab, requestId=request, paths=[str(source), str(source)], fail=True)
        await wire.rpc('session.zUpload', sessionId=tab, requestId=request, paths=[str(source), str(second_file)])
        await wire.rpc('session.zUpload', sessionId=tab, requestId=request, path=str(source), fail=True)
        await expect(offer(source.name, len(large), remaining=2))
        await event('transferring', upload=True, requestId=request)
        for offset in range(0, len(large), 65536):
            send(header(9 if offset == 0 else 3, offset))
            end = min(offset + 65536, len(large))
            block = bytearray(header(10, offset, binary=True))
            for start in range(offset, end, 1024):
                terminator = 0x69 if start + 1024 < end else 0x68 if end == len(large) else 0x6b
                block.extend(packet(large[start:start + 1024], terminator))
            if end == len(large):
                block.extend(header(11, end, binary=True))
            await expect(block)
        send(ready)
        await expect(offer(second_file.name, len(payload)))
        send(header(9, 0))
        await expect(header(10, 0, binary=True) + packet(payload, 0x68) + header(11, len(payload), binary=True))
        send(ready)
        await expect(header(8))
        send(header(8))
        await expect(b'OO')
        assert (await event('done', requestId=request))['completed'] == 2
        print('PASS multi-file split rz command, request binding, single use and byte-exact upload across 3 acknowledged blocks')

        first = await receive('item.bin', len(payload))
        await wire.rpc('session.zDownload', sessionId=tab, requestId=first, path=str(source), replace=True, fail=True)
        destination = root / 'chosen.bin'
        await wire.rpc('session.zDownload', sessionId=tab, requestId=first, path=str(destination))
        await expect(header(9))
        assert not destination.exists()
        send(contents(payload))
        await expect(ready)
        assert destination.read_bytes() == payload and source.read_bytes() == large
        send(offer('empty.bin', 0))
        second = (await event('choose', upload=False, name='empty.bin'))['requestId']
        assert first != second
        empty = root / 'empty.bin'
        await wire.rpc('session.zDownload', sessionId=tab, requestId=first, path=str(empty), fail=True)
        await wire.rpc('session.zDownload', sessionId=tab, requestId=second, path=str(empty))
        await expect(header(9))
        send(contents(b''))
        await expect(ready)
        send(header(8))
        await expect(header(8))
        send(b'OO')
        assert (await event('done', requestId=second))['completed'] == 2 and empty.read_bytes() == b''
        print('PASS sz per-file consent, two downloads, empty file and no overwrite')

        request = await receive('race.bin', 3)
        race = root / 'race.bin'
        await wire.rpc('session.zDownload', sessionId=tab, requestId=request, path=str(race))
        await expect(header(9))
        race.write_bytes(b'existing')
        send(contents(b'new'))
        await expect(CANCEL)
        await event('failed', requestId=request)
        await resume()
        assert race.read_bytes() == b'existing' and not list(root.glob('*.partial'))
        await command('sz bad.bin\r')
        send(header(0))
        await expect(ready)
        send(offer('../bad.bin', 5))
        await expect(CANCEL)
        await resume()
        assert not any(m.get('state') == 'choose' for m in wire.pending)
        print('PASS destination race and unsafe remote filename rejection')

        request = await receive('cancel.bin', 7)
        cancelled = root / 'cancel.bin'
        await wire.rpc('session.zDownload', sessionId=tab, requestId=request, path=str(cancelled))
        await expect(header(9))
        await wire.input(tab, '\x03')
        await expect(CANCEL)
        await event('cancelled', requestId=request)
        await resume()
        assert not cancelled.exists() and not list(root.glob('*.partial'))
        await command('rz\r')
        send(ready)
        request = (await event('choose'))['requestId']
        await wire.rpc('session.zCancel', sessionId=tab, requestId=request)
        await expect(CANCEL)
        await event('cancelled', requestId=request)
        await resume()
        await command('rz\r')
        send(ready)
        request = (await event('choose'))['requestId']
        await wire.rpc('session.close', sessionId=tab)
        await wire.take(event='session.closed', sessionId=tab)
        await wire.rpc('session.zUpload', sessionId=tab, requestId=request, path=str(source), fail=True)
        assert not list(root.glob('*.partial'))
        print('PASS Ctrl+C cleanup, picker cancellation, terminal recovery and close during prompt')


async def main(command):
    if not command:
        raise SystemExit('Specify a bridge executable, or dotnet and a bridge DLL.')
    password = secrets.token_hex(32)
    with tempfile.TemporaryDirectory(prefix='portable-zmodem-') as directory:
        root = Path(directory).resolve()
        process = await asyncio.create_subprocess_exec(
            *command, str(root / 'workspace'), stdin=asyncio.subprocess.PIPE,
            stdout=asyncio.subprocess.PIPE, limit=1 << 20,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        try:
            async with asyncio.timeout(60):
                await exercise(Wire(process, password), root, password)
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
