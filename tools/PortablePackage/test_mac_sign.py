"""Offline signing tests. Never launch the packaged application or an installer."""

import hashlib
import io
import plistlib
import stat
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import electron
import mac_sign
import package
from formats import Entry, directory_tree


class MacSignTests(unittest.TestCase):
    def setUp(self):
        self.assertEqual(mac_sign.OUT.resolve(), mac_sign.OUT)
        mac_sign.OUT.mkdir(parents=True, exist_ok=True)
        work = tempfile.TemporaryDirectory(dir=mac_sign.OUT)
        self.addCleanup(work.cleanup)
        self.work = Path(work.name)

    def test_host_selection(self):
        for system, cpu, target in [
            ("win32", "AMD64", "x86_64-pc-windows-msvc"),
            ("darwin", "arm64", "macos-universal"),
            ("darwin", "x86_64", "macos-universal"),
            ("linux", "aarch64", "aarch64-unknown-linux-musl"),
            ("linux", "x86_64", "x86_64-unknown-linux-musl"),
        ]:
            with patch.object(mac_sign.sys, "platform", system), patch("platform.machine", return_value=cpu):
                self.assertEqual(mac_sign.host(), target)

    def test_unverified_tool_fails_offline(self):
        with patch.object(mac_sign, "SDK", self.work), patch("downloads.urllib.request.urlopen") as fetch:
            with self.assertRaisesRegex(ValueError, "unverified"):
                mac_sign.signer()
            fetch.assert_not_called()
            fetch.return_value = io.BytesIO(b"partial release")
            with self.assertRaisesRegex(ValueError, "Download SHA-256"):
                mac_sign.signer(download=True)
            self.assertEqual(list(self.work.iterdir()), [])

    def test_sign_failure_is_fatal(self):
        with patch("mac_sign.subprocess.run") as run:
            run.return_value.returncode = 1
            run.return_value.stderr = b"fixture failure"
            with self.assertRaisesRegex(ValueError, "fixture failure"):
                mac_sign.sign_path(self.work / "tool", self.work, self.work / "binary")
            self.assertIn("/dev/null", run.call_args.args[0])
            self.assertIn("none", run.call_args.args[0])

    def test_reject_unexpected_inputs(self):
        with self.assertRaisesRegex(ValueError, "Expected only"):
            mac_sign.signed({"sign-local.sh": Entry()})
        with self.assertRaisesRegex(ValueError, "Mach-O"):
            mac_sign.code_directory(b"truncated", "fixture")
        with self.assertRaisesRegex(ValueError, "Unsealed resource"):
            mac_sign.verify_resources({"extra": Entry(b"extra")}, {}, {})

    def test_native_layout_and_verifier_failure(self):
        tree = directory_tree({"ApexShell.app/Contents/MacOS/ApexShell": Entry(b"fixture")})
        with patch("mac_sign.subprocess.run", side_effect=subprocess.CalledProcessError(1, "codesign")) as run:
            with self.assertRaises(subprocess.CalledProcessError):
                mac_sign.verify_on_mac(self.work, tree)
            self.assertEqual(run.call_args.args[0],
                             ["/usr/bin/codesign", "--verify", "--deep", "--strict", self.work / "ApexShell.app"])
            self.assertTrue(run.call_args.kwargs["check"])
            self.assertEqual((self.work / "ApexShell.app/Contents/MacOS/ApexShell").read_bytes(), b"fixture")

    @unittest.skipUnless((electron.CACHE / "SHASUMS256.txt").is_file() and mac_sign.SDK.is_dir(),
                         "prepare Electron and rcodesign first")
    def test_electron_signatures(self):
        sources = electron.archives(("osx-arm64", "osx-x64"))
        for rid, archive in sources.items():
            with self.subTest(rid=rid), patch.object(mac_sign, "OUT", self.work):
                tree = directory_tree(package.electron_tree(archive, rid, "1.0.0-preview.7"))
                link = next(n for n, e in tree.items() if stat.S_ISLNK(e.mode))
                wrong = {**tree, link: Entry(b"unexpected", tree[link].mode)}
                with self.assertRaisesRegex(ValueError, "aliases"):
                    mac_sign.signed(wrong)
                # A signed Mach-O fixture under the private runtime path checks
                # preservation and resource coverage, not FreeRDP functionality.
                client = package.MAC + "/Resources/bridge/freerdp/sdl-freerdp"
                fixture = next(e for n, e in tree.items() if n.endswith("/Resources/ShipIt"))
                tree[client] = fixture
                if rid == "osx-x64":
                    with self.assertRaisesRegex(ValueError, "pre-signed FreeRDP"):
                        mac_sign.signed(tree)
                    del tree[client]
                result = mac_sign.signed(tree)
                self.assertEqual(result, mac_sign.signed(tree))
                self.assertEqual(sum(n.endswith(mac_sign.SEAL) for n in result), 9)
                self.assertEqual(sum(stat.S_ISLNK(e.mode) for e in result.values()), 14)
                for name, original in tree.items():
                    self.assertEqual(original.mode, result[name].mode)
                    if stat.S_ISLNK(original.mode):
                        self.assertEqual(result[name], original)
                if client in tree:
                    self.assertEqual(result[client], fixture)
                    seal = plistlib.loads(result[package.MAC + "/" + mac_sign.SEAL].data)
                    record = seal["files2"][client.removeprefix(package.MAC + "/")]
                    self.assertEqual(record["hash2"], hashlib.sha256(fixture.data).digest())
                main = result[package.MAC + "/MacOS/ApexShell"].data
                corrupt = bytearray(main)
                corrupt[4096] ^= 1
                with self.assertRaisesRegex(ValueError, "Code page mismatch"):
                    mac_sign.code_directory(corrupt, "tampered")
                del tree, result, wrong


if __name__ == "__main__":
    unittest.main()
