"""Isolated archive tests. No app launch, installer execution or real workspaces."""

import hashlib
import io
import plistlib
import posixpath
import stat
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

import electron
import mac_installer as mac
import package
import xray
from formats import EXEC, Entry, directory_tree, verify_deb, write_deb


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.assertEqual(electron.OUT.resolve(), electron.OUT)
        electron.OUT.mkdir(parents=True, exist_ok=True)
        temp = tempfile.TemporaryDirectory(dir=electron.OUT)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_reproducible_archives(self):
        tree = directory_tree({
            "app/bridge": Entry(b"fixture", EXEC),
            "app/current": Entry(b"bridge", stat.S_IFLNK | 0o755),
            "app/legal/LICENSE": Entry(b"license"),
        })
        control = package.deb_control(tree, "linux-x64", "1.0.0-preview.7")
        a, b = self.root / "first.deb", self.root / "second.deb"
        write_deb(a, control, tree)
        verify_deb(a, control, tree)
        write_deb(b, control, tree)
        self.assertEqual(a.read_bytes(), b.read_bytes())
        self.assertIn(b"data.tar.xz", a.read_bytes())
        with self.assertRaises(ValueError):
            verify_deb(a, control, dict(tree, **{"app/bridge": Entry(b"fixture")}))

    def test_installers(self):
        folder = "ApexShell.app/Contents/"
        metadata = dict(CFBundleIdentifier=package.BUNDLE_ID, CFBundleVersion="1.0.0b7",
                        CFBundleShortVersionString="1.0.0", LSMinimumSystemVersion="13.0")
        tree = directory_tree({
            folder + "Info.plist": Entry(plistlib.dumps(metadata)),
            folder + "MacOS/ApexShell": Entry(b"fixture", EXEC),
            folder + "Frameworks/A": Entry(b"../MacOS/ApexShell", stat.S_IFLNK | 0o777),
            folder + "Resources/test": Entry(b"compressible" * 8192),
        })
        first, second = self.root / "one.pkg", self.root / "two.pkg"
        mac.installer(first, tree, "osx-arm64")
        mac.installer(first, tree, "osx-arm64", True)
        mac.installer(second, tree, "osx-arm64")
        self.assertEqual(first.read_bytes(), second.read_bytes())
        with self.assertRaises(ValueError):
            mac.installer(first, tree, "osx-x64", True)
        with self.assertRaises(ValueError):
            mac.installer(first, dict(tree, **{folder + "Resources/test": Entry(b"bad")}), "osx-arm64", True)
        broken = first.read_bytes()
        first.write_bytes(broken[:-1] + bytes([broken[-1] ^ 1]))
        with self.assertRaises(ValueError):
            mac.installer(first, tree, "osx-arm64", True)
        for name, entry in (("install.sh", Entry()), (folder + "outside", Entry(b"../../../etc", stat.S_IFLNK | 0o777))):
            with self.assertRaises(ValueError), tempfile.TemporaryDirectory(dir=self.root) as work:
                mac.write_cpio(Path(work) / "bad", {name:entry})

    def test_mac_upgrade_sequence(self):
        versions = ["1.0.0-preview.7", "1.0.0-preview.10", "1.0.0", "1.0.1-preview.1", "1.1.0"]
        numbers = [(1, 0, 0)] + [tuple(map(int, package.mac_build_number(v).split("."))) for v in versions]
        self.assertTrue(all(a < b for a, b in zip(numbers, numbers[1:])))
        with self.assertRaises(ValueError):
            package.mac_build_number("1.0.0-preview.99")

    def test_plist_paths(self):
        for target in ("Electron.app", "Electron.app/Contents/Frameworks/Electron Helper (Renderer).app"):
            plist_path = package.mac_name(target + "/Contents/Info.plist")
            raw = package.mac_plist(plist_path, plistlib.dumps({}), "1.0.0-preview.2")
            metadata = plistlib.loads(raw)
            product = metadata["CFBundleExecutable"]
            self.assertTrue(plist_path.endswith(product + ".app/Contents/Info.plist"))
            self.assertTrue(metadata["CFBundleIdentifier"].startswith(package.BUNDLE_ID))
            self.assertEqual(metadata["CFBundleVersion"], "100.0.2")

    @unittest.skipUnless((electron.CACHE / "SHASUMS256.txt").is_file(), "prepare Electron first")
    def test_electron_layouts(self):
        for rid, source in electron.archives(electron.TARGETS).items():
            with self.subTest(rid=rid):
                tree = directory_tree(package.electron_tree(source, rid, "1.0.0-preview.2"))
                self.assertFalse(any(n.endswith("default_app.asar") for n in tree))
                packs = [n for n in tree if n.endswith("/locale.pak") or "/locales/" in n]
                for required in (("en.lproj", "zh_CN.lproj", "zh_TW.lproj") if rid.startswith("osx-")
                                 else ("en-US.pak", "zh-CN.pak", "zh-TW.pak")):
                    self.assertTrue(any(required in n for n in packs))
                self.assertFalse(any("/fr." in n or "/de." in n for n in packs))
                links = {n: posixpath.normpath(posixpath.join(posixpath.dirname(n), e.data.decode())).lstrip("/")
                         for n, e in tree.items() if stat.S_ISLNK(e.mode)}
                for target in links.values():
                    for _ in range(len(links) + 1):
                        key = next((k for k in links if target == k or target.startswith(k + "/")), None)
                        if not key:
                            break
                        target = links[key] + target[len(key):]
                    self.assertIn(target, tree)
                    self.assertNotIn(target, links)
                if rid.startswith("osx-"):
                    self.assertEqual({n for n in tree if "/" not in n}, {"ApexShell.app"})
                    identifiers = set()
                    for name, entry in tree.items():
                        if name.endswith(".app/Contents/Info.plist"):
                            plist = plistlib.loads(entry.data)
                            identifiers.add(plist["CFBundleIdentifier"])
                            binary = posixpath.dirname(name) + "/MacOS/" + plist["CFBundleExecutable"]
                            self.assertEqual(tree[binary].mode, EXEC)
                    self.assertEqual(len(identifiers), 5)
                else:
                    self.assertEqual(links["usr/bin/apexshell"], "opt/apexshell/apexshell")
                    self.assertEqual(tree["opt/apexshell/chrome-sandbox"].mode, EXEC)
                    self.assertFalse(any(e.mode & 0o6000 for e in tree.values()))
                del tree

    def test_reject_nonrelease_inputs(self):
        with patch.object(package, "PUBLISH", self.root):
            app = self.root / "app"
            app.mkdir()
            for name in ("state.apx", "main.test.js", "test.js", "trace.log", ".env", "sample.pem"):
                (app / name).write_bytes(b"fixture")
                with self.assertRaises(ValueError):
                    package.published_files("app")
                (app / name).unlink()
            with self.assertRaises(ValueError):
                package.check_native(b"\x7fELF\x02\x01" + bytes(26), "linux-arm64", "test")
            with self.assertRaises(ValueError):
                directory_tree({"../fixture": Entry()})
            with self.assertRaises(ValueError):
                directory_tree({"app": Entry(), "app/child": Entry()})

    def test_reject_wrong_download_hash(self):
        with patch.object(electron, "CACHE", self.root):
            (self.root / "archive").write_bytes(b"fixture")
            with self.assertRaises(ValueError):
                electron.checked_file("archive", "0" * 64, download=False)

    @unittest.skipUnless(xray.CACHE.is_dir(), "prepare Xray first")
    def test_xray_releases(self):
        expected_license = (package.ROOT / "vendor/Xray/LICENSE.Xray.txt").read_bytes()
        self.assertEqual(set(xray.RELEASES), set(electron.TARGETS))
        for rid, (name, archive_hash, binary_hash) in xray.RELEASES.items():
            with self.subTest(rid=rid):
                files = xray.payload(rid)
                self.assertEqual(set(files), {"bridge/xray", "licenses/LICENSE.Xray.txt", "licenses/SOURCE.Xray.txt"})
                self.assertEqual(files["bridge/xray"].mode, EXEC)
                self.assertEqual(files["licenses/LICENSE.Xray.txt"], Entry(expected_license))
                source = files["licenses/SOURCE.Xray.txt"].data.decode()
                for line in (f"{xray.PROJECT}/tree/v{xray.VERSION}", xray.BASE_URL + name, archive_hash, binary_hash):
                    self.assertIn(line, source)

    def test_xray_requires_verified_cache(self):
        name = xray.RELEASES["linux-x64"][0]
        path = self.root / name
        with patch.object(xray, "CACHE", self.root), patch("downloads.urllib.request.urlopen") as network:
            with self.assertRaisesRegex(FileNotFoundError, "xray.py"):
                xray.payload("linux-x64")
            path.write_bytes(b"bad cache")
            with self.assertRaisesRegex(ValueError, "Cache SHA-256"):
                xray.payload("linux-x64", download=True)
            self.assertEqual(path.read_bytes(), b"bad cache")
            network.assert_not_called()

    def test_reject_corrupt_xray_download(self):
        with patch.object(xray, "CACHE", self.root), patch("downloads.urllib.request.urlopen") as network:
            network.return_value = io.BytesIO(b"partial archive")
            with self.assertRaisesRegex(ValueError, "Download SHA-256"):
                xray.payload("linux-x64", download=True)
            network.assert_called_once_with(xray.BASE_URL + "Xray-linux-64.zip", timeout=120)
            self.assertEqual(list(self.root.iterdir()), [])

    def test_reject_invalid_xray_executable(self):
        binary = b"\x7fELF\x02\x01" + bytes(12) + b"\x3e\x00" + bytes(12)
        binary_hash = hashlib.sha256(binary).hexdigest()
        for rid, mode, checksum, reason in [
            ("linux-x64", EXEC, "0" * 64, "xray SHA-256"),
            ("linux-x64", stat.S_IFREG | 0o644, binary_hash, "Invalid xray mode"),
            ("linux-arm64", EXEC, binary_hash, "Expected linux-arm64"),
            ("osx-x64", EXEC, binary_hash, "Expected osx-x64"),
        ]:
            with self.subTest(reason=reason), patch.object(xray, "CACHE", self.root):
                path = self.root / "fixture.zip"
                with zipfile.ZipFile(path, "w") as archive:
                    info = zipfile.ZipInfo("xray")
                    info.external_attr = mode << 16
                    archive.writestr(info, binary)
                    archive.writestr("LICENSE", b"fixture")
                release = (path.name, package.digest(path), checksum)
                with patch.dict(xray.RELEASES, {rid: release}), self.assertRaisesRegex(ValueError, reason):
                    xray.payload(rid)


if __name__ == "__main__":
    unittest.main()
