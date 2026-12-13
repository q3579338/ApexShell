"""Isolated archive tests. No app launch, installer execution or real workspaces."""

import plistlib
import posixpath
import stat
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import electron
import package
from formats import EXEC, Entry, directory_tree, verify_deb, verify_zip, write_deb, write_zip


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
        for write, check, args in [
            (write_zip, verify_zip, (tree,)),
            (write_deb, verify_deb, (package.deb_control(tree, "linux-x64", "1.0.0-preview.1"), tree)),
        ]:
            a, b = (self.root / (write.__name__ + i) for i in ("a", "b"))
            write(a, *args)
            check(a, *args)
            write(b, *args)
            self.assertEqual(a.read_bytes(), b.read_bytes())
            wrong = dict(tree, **{"app/bridge": Entry(b"fixture")})
            with self.assertRaises(ValueError):
                check(a, *args[:-1], wrong)

    def test_plist_paths(self):
        for target in ("Electron.app", "Electron.app/Contents/Frameworks/Electron Helper (Renderer).app"):
            plist_path = package.mac_name(target + "/Contents/Info.plist")
            raw = package.mac_plist(plist_path, plistlib.dumps({}), "1.0.0-preview.1")
            metadata = plistlib.loads(raw)
            product = metadata["CFBundleExecutable"]
            self.assertTrue(plist_path.endswith(product + ".app/Contents/Info.plist"))
            self.assertTrue(metadata["CFBundleIdentifier"].startswith(package.BUNDLE_ID))
            self.assertEqual(metadata["CFBundleVersion"], "1.0.0")

    @unittest.skipUnless((electron.CACHE / "SHASUMS256.txt").is_file(), "prepare Electron first")
    def test_electron_layouts(self):
        for rid, source in electron.archives(electron.TARGETS).items():
            with self.subTest(rid=rid):
                tree = directory_tree(package.electron_tree(source, rid, "1.0.0-preview.1"))
                self.assertFalse(any(n.endswith("default_app.asar") for n in tree))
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
                    self.assertEqual({n for n in tree if "/" not in n}, {"ApexShell.app", "sign-local.sh"})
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


if __name__ == "__main__":
    unittest.main()
