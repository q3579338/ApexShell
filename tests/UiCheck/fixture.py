"""Local SSH and SFTP endpoint for the private-desktop UI test. Only fixed PTY probes, no evaluation of received commands."""
import asyncio
import os
import secrets
import shutil
import sys
import subprocess
import tempfile
import time
from pathlib import Path

import asyncssh


async def run():
    key = asyncssh.generate_private_key("ssh-ed25519")
    login_key = asyncssh.generate_private_key("ssh-ed25519")
    phrase = secrets.token_hex(24)
    if len(sys.argv) == 2:
        key_path = Path(sys.argv[1])
        key_path.write_bytes(login_key.export_private_key())
        key_path.with_suffix(".pub").write_bytes(login_key.export_public_key())
        key_path.with_suffix(".locked").write_bytes(login_key.export_private_key(passphrase=phrase))
    tick = 0
    slow_reader = None
    compare_number = 0
    shell_number = 0
    soak_rows = int(os.getenv("APEXSHELL_SOAK_ROWS") or "4")
    if not 1 <= soak_rows <= 128:
        raise ValueError("Invalid APEXSHELL_SOAK_ROWS")

    class LocalServer(asyncssh.SSHServer):
        def public_key_auth_supported(self):
            return True

        def validate_public_key(self, username, public_key):
            return username == "key-demo" and public_key == login_key.convert_to_public()

        def password_auth_supported(self):
            return True

        def validate_password(self, username, password):
            return username == "demo" and secrets.compare_digest(password, phrase)

    async def serve(proc):
        nonlocal tick, slow_reader, compare_number, shell_number
        if not proc.command:
            shell_number += 1
            shell_id = shell_number
            proc.stdout.write("demo@workspace:~$ ")
            while True:
                try:
                    line = await proc.stdin.readline()
                except asyncssh.TerminalSizeChanged:
                    continue
                if not line:
                    break
                if line.strip() == "fixture-compare":
                    compare_number += 1
                    result = "唯一" if compare_number == 3 else "相同"
                    proc.stdout.write(f"回环结果 {result}\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-delayed-echo":
                    proc.stdout.write("first-part\r\n")
                    await asyncio.sleep(3.7)
                    proc.stdout.write("late-part\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-cwd":
                    target = Path(remote) / "documents" / ".config demo"
                    target.mkdir(exist_ok=True)
                    (target / "logs").mkdir(exist_ok=True)
                    (target / "settings.yaml").write_text("demo: true",encoding="utf8")
                    (target / "report.json").write_text("{}",encoding="utf8")
                    proc.stdout.write("\r\n\x1b[32mdemo@workspace\x1b[0m:\x1b[34m~/documents/.config demo\x1b[0m$ ")
                elif line.strip() == "fixture-home":
                    proc.stdout.write("\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-osc":
                    proc.stdout.write("\r\n\x1b]7;file://workspace/documents/.config%20demo/logs\x07demo@workspace:~$ ")
                elif line.strip() == "fixture-osc-home":
                    proc.stdout.write("\r\n\x1b]7;file://workspace/\x07demo@workspace:~$ ")
                elif line.strip() in ("fixture-check", "fixture-history"):
                    proc.stdout.write("input-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-after-ctrl-c":
                    proc.stdout.write("prompt-works-after-ctrl\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-enter":
                    proc.stdout.write("enter-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-left":
                    proc.stdout.write("left-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-button":
                    proc.stdout.write("button-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-right":
                    proc.stdout.write("right-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-drag":
                    proc.stdout.write("drag-input-received\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-navigation":
                    proc.channel.set_line_mode(False)
                    try:
                        proc.stdout.write("navigation-ready\r\n")
                        expected = "\x1b[A\x1b[B\x1b[H\x1b[F\x7f\x1b[3~\x04\x1a\x0b\x0d\x1b[200~one\rtwo\x1b[201~"
                        actual = await asyncio.wait_for(proc.stdin.readexactly(len(expected)),timeout=6)
                        proc.stdout.write(("navigation-ok" if actual == expected else "navigation-failed") + "\r\n")
                    finally:
                        proc.channel.set_line_mode(True)
                elif line.strip() in ("fixture-pty-ignore", "fixture-pty-menu", "fixture-pty-eof", "fixture-pty-suspend", "fixture-pty-line", "fixture-pty-ime", "fixture-pty-list", "fixture-pty-button", "fixture-pty-browser"):
                    probe = line.strip().split("-")[-1]
                    if proc.get_terminal_mode(asyncssh.PTY_VINTR) != 3 or proc.get_terminal_mode(asyncssh.PTY_ISIG) != 1:
                        proc.stdout.write("missing-tty-modes\r\n")
                        continue
                    proc.channel.set_line_mode(False)
                    worker = None
                    try:
                        mode = "ignore" if probe == "menu" else probe if probe in ("ignore", "eof", "suspend", "line") else "interrupt"
                        test_dir = tempfile.TemporaryDirectory()
                        Path(test_dir.name, "apexsample.txt").touch()
                        worker = await asyncio.create_subprocess_exec(
                            os.getenv("APEXSHELL_TEST_PERL") or shutil.which("perl") or "C:/Program Files/Git/usr/bin/perl.exe",
                            str(Path(__file__).resolve().with_name("pty_interrupt.pl")), mode, cwd=test_dir.name,
                            creationflags=subprocess.CREATE_NO_WINDOW,
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                        if (await worker.stdout.readline()).strip() != b"ready":
                            proc.stdout.write("pty-start-failed\r\n")
                            continue
                        proc.stdout.write(f"waiting-{probe} New password: ")
                        if mode == "ignore":
                            first = await asyncio.wait_for(proc.stdin.readexactly(1), timeout=5)
                            if first != "\x03":
                                proc.stdout.write("unexpected-control\r\n")
                                continue
                            worker.stdin.write(first.encode())
                            await worker.stdin.drain()
                            if (await worker.stdout.readline()).strip() != b"still-reading":
                                proc.stdout.write("pty-signal-failed\r\n")
                                continue
                            proc.stdout.write(f"\r\nstill-reading-{probe} New password: ")
                            char = await asyncio.wait_for(proc.stdin.readexactly(2), timeout=5)
                            if char != "\x15\x04":
                                proc.stdout.write("unexpected-control\r\n")
                                continue
                        else:
                            char = await asyncio.wait_for(proc.stdin.readexactly(12 if mode == "line" else 1), timeout=8)
                        out, _ = await asyncio.wait_for(worker.communicate(char.encode()), timeout=4)
                        if out.strip() != b"passed" or worker.returncode:
                            proc.stdout.write("pty-signal-failed\r\n")
                            continue
                        try:
                            extra = await asyncio.wait_for(proc.stdin.read(1),timeout=.18)
                            if extra:
                                proc.stdout.write("duplicate-interrupt\r\n")
                                continue
                        except asyncio.TimeoutError:
                            pass
                        proc.stdout.write(f"\r\ninterrupted-{probe}\r\ndemo@workspace:~$ ")
                    finally:
                        if worker and worker.returncode is None:
                            worker.kill()
                            await worker.wait()
                        test_dir.cleanup()
                        proc.channel.set_line_mode(True)
                elif line.strip() == "fixture-interrupt":
                    proc.channel.set_line_mode(False)
                    try:
                        proc.stdout.write("waiting-without-echo\r\n")
                        char = await asyncio.wait_for(proc.stdin.read(1), timeout=12)
                        result = "received-etx-03" if char == "\x03" else "unexpected-control"
                        proc.stdout.write(result + "\r\ndemo@workspace:~$ ")
                    finally:
                        proc.channel.set_line_mode(True)
                elif line.strip() == "fixture-size":
                    cols, rows, _, _ = proc.get_terminal_size()
                    proc.stdout.write(f"pty-size={cols}x{rows};\r\n")
                elif line.strip().startswith("fixture-soak-") and line.strip()[13:].isdigit():
                    batch = int(line.strip()[13:])
                    print("soak", batch, shell_id, flush=True)
                    proc.stdout.write("\r\n" + "".join(
                        f"soak:{shell_id}:{batch}:{i} 中文\r\n" for i in range(soak_rows)) + "demo@workspace:~$ ")
                    await proc.stdout.drain()
                elif line.strip().startswith("fixture-load-") and line.strip()[13:].isdigit():
                    batch = int(line.strip()[13:])
                    print(batch, id(proc), time.time_ns() // 1000000, flush=True)
                    if batch == 0 and slow_reader is None:
                        slow_reader = id(proc)
                        await asyncio.sleep(1.5)
                    for chunk in range(0, 16, 4):
                        proc.stdout.write("".join(f"load-{batch:02d}-{i:02d} 中文\r\n" for i in range(chunk, chunk + 4)))
                        await proc.stdout.drain()
                        await asyncio.sleep(.002)
                    proc.stdout.write("demo@workspace:~$ ")
                elif line.strip().startswith("fixture-fanout-") and line.strip()[15:].isdigit():
                    batch = int(line.strip()[15:])
                    print(batch, id(proc), time.time_ns() // 1000000, flush=True)
                    if batch == 16 and slow_reader is None:
                        slow_reader = id(proc)
                        await asyncio.sleep(1.2)
                    if batch == 6:
                        for start in range(0, 240, 8):
                            proc.stdout.write("".join(f"fanout-output-{i:03d}\r\n" for i in range(start, start + 8)))
                            await proc.stdout.drain()
                            await asyncio.sleep(.018)
                    proc.stdout.write(f"received-round-{batch}!\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-stream":
                    for start in range(0, 240, 8):
                        proc.stdout.write("".join(f"workbench-output-{i:03d}\r\n" for i in range(start, start + 8)))
                        await proc.stdout.drain()
                        await asyncio.sleep(.018)
                    proc.stdout.write("stream-finished\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-burst":
                    # Repeated in-place progress updates exercise byte limits without
                    # relying on thousands of lines of retained terminal history.
                    for start in range(0, 1024, 64):
                        proc.stdout.write("".join(
                            "updating current progress...\r" * 12 + f"burst-{i:04d} 中文 ✓\x1b[K\r\n"
                            for i in range(start, start + 64)))
                        await proc.stdout.drain()
                    proc.stdout.write("burst-finished\r\ndemo@workspace:~$ ")
                elif line.strip() == "fixture-disconnect":
                    proc.exit(0)
                    return
                else:
                    proc.stdout.write("unexpected-input\r\n")
            return
        if proc.command == "LC_ALL=C head -c 1048576 /dev/zero":
            proc.stdout.write("\x00" * 1048576)
            await proc.stdout.drain()
            proc.exit(0)
            return
        if "MemAvailable:" not in proc.command or "/proc/net/dev" not in proc.command:
            proc.exit(1)
            return
        await asyncio.sleep(.4)  # A visible monitor must not block tab creation on this round trip.
        tick += 1
        proc.stdout.write(
            f"cpu {2000+tick*100} {1000+tick*66}\nmem 8589934592 5368709120\ndisk 42949672960 17179869184\n"
            f"net {409600*tick} {30720*tick}\nnic eth0 {409600*tick} {30720*tick}\n"
            "up 46220\nload 0.25 0.32 0.21\nswap 0 0\nmount 42949672960 25769803776 /\n"
            "mount 1048576 524288 /run\n"
            "20 21.5 7.5 629145 Fri Dec 11 10:11:12 2026 demo worker\n"
            "30 12.5 1.5 125829 Fri Dec 11 10:11:11 2026 nginx\n"
        )
        proc.exit(0)

    with tempfile.TemporaryDirectory(prefix="workbench-ui-remote-") as remote:
        (Path(remote) / "documents").mkdir()
        (Path(remote) / "sample.txt").write_text("local fixture", encoding="utf-8")
        async with asyncssh.listen("127.0.0.1", 0, server_factory=LocalServer, server_host_keys=[key],
                                   process_factory=serve, sftp_factory=lambda ch: asyncssh.SFTPServer(
                                       ch, chroot=os.fsencode(remote))) as server:
            async def wait_for_parent(port):
                print(port, key.get_fingerprint(), phrase, flush=True)
                await asyncio.to_thread(sys.stdin.readline)

            if sys.argv[1:2] == ["--delay"]:
                delay = int(sys.argv[2]) / 1000

                async def relay(reader, writer):
                    remote_reader, remote_writer = await asyncio.open_connection("127.0.0.1", server.get_port())

                    async def copy(source, target):
                        try:
                            while chunk := await source.read(65536):
                                await asyncio.sleep(delay)
                                target.write(chunk)
                                await target.drain()
                        finally:
                            target.close()

                    await asyncio.gather(copy(reader, remote_writer), copy(remote_reader, writer), return_exceptions=True)

                async with await asyncio.start_server(relay, "127.0.0.1", 0) as proxy:
                    await wait_for_parent(proxy.sockets[0].getsockname()[1])
            else:
                await wait_for_parent(server.get_port())


if __name__ == "__main__":
    asyncio.run(run())
