"""Ephemeral, localhost-only SSH/SFTP fixture. No shell commands are executed."""
import asyncio
import contextlib
import os
import secrets
import socket
import sys
import tempfile

import asyncssh


async def main(executable):
    key = asyncssh.generate_private_key('ssh-ed25519')
    password = secrets.token_hex(32)
    tick = 0
    host = '127.0.0.1'
    occupied = [socket.socket() for _ in range(2)]
    for sock in occupied:
        sock.bind((host, 0))
    forward, reverse = (sock.getsockname()[1] for sock in occupied)

    class Fixture(asyncssh.SSHServer):
        def password_auth_supported(self):
            return True

        def validate_password(self, username, value):
            return username == 'fixture' and secrets.compare_digest(value, password)

        def connection_requested(self, dest_host, dest_port, orig_host, orig_port):
            return dest_host == host and dest_port == port

        def server_requested(self, listen_host, listen_port):
            return listen_host == host and listen_port == reverse

    async def process(proc):
        nonlocal tick
        if not proc.command:
            await proc.stdin.read()
            return
        if 'MemAvailable:' in proc.command and '/proc/net/dev' in proc.command:
            tick += 1
            proc.stdout.write(f'cpu {1000 + 100*tick} {620 + 60*tick}\n'
                              'mem 8589934592 3221225472\ndisk 42949672960 12884901888\n'
                              f'net {10000 + 2048*tick} {5000 + 1024*tick}\n'
                              '230  7.6 10.2 Fri Dec 11 03:20:01 2026 sample service\n'
                              '1 0.0 0.1 Wed Dec  9 05:02:01 2026 init\n')
            proc.exit(0)
        elif "Fri Dec 11 03:20:01 2026" in proc.command and proc.command.endswith('kill -TERM 230'):
            proc.exit(0)
        else:
            proc.exit(1)

    async def proxy_test(reader, writer):
        # Only the specific test server is reachable, irrespective of request bytes.
        other = None
        try:
            first = await reader.readexactly(1)
            dest = port.to_bytes(2, 'big')
            address = socket.inet_aton(host)
            if first == b'C':
                request = await reader.readuntil(b'\r\n\r\n')
                assert request.startswith(f'ONNECT {host}:{port} '.encode())
                writer.write(b'HTTP/1.1 200 Connection established\r\n\r\n')
            elif first == b'\x04':
                assert await reader.readexactly(7) == b'\x01' + dest + address
                await reader.readuntil(b'\x00')
                writer.write(b'\x00\x5a' + dest + address)
            elif first == b'\x05':
                await reader.readexactly((await reader.readexactly(1))[0])
                writer.write(b'\x05\x00')
                await writer.drain()
                assert await reader.readexactly(10) == b'\x05\x01\x00\x01' + address + dest
                writer.write(b'\x05\x00\x00\x01' + address + dest)
            else:
                return
            await writer.drain()
            upstream, other = await asyncio.open_connection(host, port)

            async def copy(source, target):
                try:
                    while data := await source.read(65536):
                        target.write(data)
                        await target.drain()
                finally:
                    target.close()
            await asyncio.gather(copy(reader, other), copy(upstream, writer), return_exceptions=True)
        except (asyncio.IncompleteReadError, ConnectionError):
            pass
        finally:
            writer.close()
            if other:
                other.close()

    with tempfile.TemporaryDirectory(prefix='workbench-remote-') as remote:
        async with asyncssh.listen(host, 0, server_factory=Fixture, server_host_keys=[key],
                                   process_factory=process, sftp_factory=lambda channel:
                                   asyncssh.SFTPServer(channel, chroot=os.fsencode(remote))) as listener:
            port = listener.get_port()
            async with await asyncio.start_server(proxy_test, host, 0) as proxy:
                for sock in occupied:
                    sock.close()
                proc = await asyncio.create_subprocess_exec(
                    executable, 'fixture', str(port), key.get_fingerprint(), str(forward), str(reverse),
                    str(proxy.sockets[0].getsockname()[1]), stdin=asyncio.subprocess.PIPE)
                await proc.communicate(password.encode())
                return proc.returncode


if __name__ == '__main__':
    sys.exit(asyncio.run(main(sys.argv[1])))
