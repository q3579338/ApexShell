"""Static checks only. Never launch a client, open a workspace or use a user keychain."""

import hashlib
import io
import stat
import struct
import tarfile
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import freerdp
import freerdp_mac as mac
from formats import EXEC, Entry, directory_tree, verify_deb, write_deb


def sha(data):
    return hashlib.sha256(data).hexdigest()


def macho(*links, client=True, system=14):
    # Synthetic load commands for the dependency parser, not an executable.
    commands = [struct.pack("<6I", 0x32, 24, 1, system << 16, 0, 0)]
    for kind, value in ((0xC, "/usr/lib/libSystem.B.dylib"), *links):
        name = value.encode() + b"\0"
        size = (24 + len(name) + 7) // 8 * 8
        commands.append((struct.pack("<6I", kind, size, 24, 0, 0, 0) + name).ljust(size, b"\0"))
    body = b"".join(commands)
    header = struct.pack("<8I", 0xfeedfacf, 0x0100000C, 0, 2 if client else 6, len(commands), len(body), 0, 0)
    return header + body + mac.VERSION.encode() + b"\0"


class FreeRDPTests(unittest.TestCase):
    def setUp(self):
        self.assertEqual(freerdp.CACHE.resolve(), freerdp.CACHE)
        freerdp.CACHE.mkdir(parents=True, exist_ok=True)
        work = tempfile.TemporaryDirectory(dir=freerdp.CACHE)
        self.addCleanup(work.cleanup)
        self.work = Path(work.name)
        network = patch("downloads.urllib.request.urlopen", side_effect=AssertionError("Unexpected network"))
        self.network = network.start()
        self.addCleanup(network.stop)

    def test_missing_or_wrong_cache_never_replaced(self):
        with patch.object(freerdp, "CACHE", self.work):
            with self.assertRaisesRegex(FileNotFoundError, "freerdp.py"):
                freerdp.payload("linux-x64", "ubuntu2404")
            bad = self.work / f"freerdp3-x11_{freerdp.VERSIONS['ubuntu2404']}_amd64.deb"
            bad.write_bytes(b"bad")
            with self.assertRaisesRegex(ValueError, "Cache SHA-256"):
                freerdp.payload("linux-x64", "ubuntu2404", download=True)
            self.assertEqual(bad.read_bytes(), b"bad")
        self.network.assert_not_called()

    def test_wrong_target_and_archive(self):
        for args in [("linux-x64", "ubuntu"), ("osx-arm64", "ubuntu2404")]:
            with self.assertRaisesRegex(ValueError, "Unsupported"):
                freerdp.payload(*args)
        for data in [b"bad", b"!<arch>\n", b"!<arch>\n" + bytes(60)]:
            with self.assertRaises(ValueError):
                freerdp._members(data)
        with self.assertRaisesRegex(ValueError, "Expected linux-x64"):
            freerdp._elf(macho(), "linux-x64", "xfreerdp3")

    def test_links_and_duplicates_rejected(self):
        for kind in [tarfile.SYMTYPE, tarfile.LNKTYPE, tarfile.REGTYPE]:
            buf = io.BytesIO()
            with tarfile.open(fileobj=buf, mode="w") as output:
                item = tarfile.TarInfo("./client")
                item.mode, item.type = 0o755, kind
                if kind == tarfile.REGTYPE:
                    item.size = 1
                    for _ in range(2):
                        output.addfile(item, io.BytesIO(b"x"))
                else:
                    item.linkname = "../other"
                    output.addfile(item)
            with freerdp._tar("data.tar.xz", buf.getvalue()) as tar, self.assertRaises(ValueError):
                freerdp._regular(tar, "./client", 0o755)

    @unittest.skipUnless((freerdp.CACHE / "LICENSE-2.0.txt").is_file(), "prepare FreeRDP first")
    def test_pinned_packages_and_dependency_graph(self):
        for flavor, icu in (("ubuntu2404", "libicu74"), ("ubuntu2604", "libicu78"), ("debian13", "libicu76")):
            for rid in freerdp.ARCHES:
                with self.subTest(rid=rid, flavor=flavor):
                    files = freerdp.payload(rid, flavor)
                    deps = freerdp.depends(rid, flavor)
                    self.assertIn(icu, deps)
                    self.assertIn("libx11-6", deps)
                    self.assertNotRegex(deps, r"freerdp|libwinpr|libsso-mib")
                    libraries = set(freerdp.LIBS.values())
                    if flavor == "debian13":
                        libraries.add("libsso-mib.so.0")
                        self.assertIn("libjson-glib-1.0-0", deps)
                        for name, expected in freerdp.SSO_SOURCES.items():
                            self.assertEqual(sha(files["licenses/freerdp/sso-mib/" + name].data), expected)
                        self.assertIn(b"GNU LESSER GENERAL PUBLIC LICENSE",
                                      files["licenses/freerdp/sso-mib/LGPL-2.1.txt"].data)
                    self.assertEqual({n.split("/")[-1] for n in files if n.startswith("bridge/")},
                                     libraries | {"xfreerdp3"})
                    for doc in ("copyright", "NOTICE", "SOURCE.txt", "LICENSE-2.0.txt"):
                        self.assertTrue(files["licenses/freerdp/" + doc].data)
                    source = files["licenses/freerdp/SOURCE.txt"].data
                    for checksum in freerdp.HASHES[flavor, freerdp.ARCHES[rid][0]]:
                        self.assertIn(checksum.encode(), source)
                    for path, entry in files.items():
                        self.assertEqual(entry.mode, EXEC if path.endswith("/xfreerdp3") else Entry().mode)
                        if path.startswith("bridge/"):
                            self.assertIn(sha(entry.data).encode(), source)
                    tree = directory_tree(files)
                    control = {"control": Entry(("Depends: " + deps + "\n").encode())}
                    path = self.work / f"{rid}-{flavor}.deb"
                    write_deb(path, control, tree)
                    verify_deb(path, control, tree)
        self.network.assert_not_called()

    @unittest.skipUnless((freerdp.CACHE / "LICENSE-2.0.txt").is_file(), "prepare FreeRDP first")
    def test_reject_undeclared_library_and_wrong_soname(self):
        with patch.dict(freerdp.SYSTEM, {"libX11.so.6": "wrong"}):
            with self.assertRaisesRegex(ValueError, "Unresolved"):
                freerdp.payload("linux-x64", "debian13")
        package = next(p for p in freerdp._packages("linux-x64", "debian13", False) if p[0] == "libwinpr3-3")
        with freerdp._tar(*package[3]) as archive:
            data = freerdp._regular(archive, package[2])
        with self.assertRaisesRegex(ValueError, "Wrong SONAME"):
            freerdp._elf(data, "linux-x64", "libfreerdp3.so.3")
        with self.assertRaisesRegex(ValueError, "Expected linux-arm64"):
            freerdp._elf(data, "linux-arm64", package[1])
        with self.assertRaisesRegex(ValueError, "Invalid ELF"):
            freerdp._elf(data[:64], "linux-x64", package[1])

    @unittest.skipUnless((freerdp.CACHE / mac.SOURCE).is_file(), "prepare macOS source first")
    def test_mac_release_source(self):
        self.assertEqual(mac.source(False).name, mac.SOURCE)
        self.network.assert_not_called()

    def test_macho_dependencies(self):
        valid = macho((0x8000001C, "@loader_path"), (0xC, "@rpath/libfoo.dylib"),
                      (0x80000018, "@loader_path/libbar.dylib"))
        self.assertEqual(mac._linked(valid, "osx-arm64", mac.CLIENT), {"libfoo.dylib", "libbar.dylib"})
        invalid = [valid[:40], macho((0xC, "/opt/homebrew/lib/libx.dylib")),
                   macho((0xC, "@rpath/libmissing.dylib")), macho((0x8000001C, "/usr/local/lib")),
                   macho((0x27, "DYLD_LIBRARY_PATH=/tmp")), macho((0xC, "@loader_path/../x.dylib")),
                   macho((0xC, "/usr/lib/../../tmp/libx.dylib")), macho(system=15), macho(client=False)]
        for data in invalid:
            with self.assertRaises(ValueError):
                mac._linked(data, "osx-arm64", mac.CLIENT)
        with self.assertRaisesRegex(ValueError, "Expected osx-x64"):
            mac._linked(valid, "osx-x64", mac.CLIENT)

    def test_mac_manifest_and_closure_with_mock_signature(self):
        folder = self.work / "osx-arm64"
        (folder / "bin").mkdir(parents=True)
        (folder / "licenses").mkdir()
        data = {name: b"fixture" for name in mac.DOCUMENTS}
        data["licenses/SOURCE.txt"] = (mac.URL + mac.SOURCE + "\n" + mac.SOURCE_SHA256 +
                                       "\nsdl-freerdp libfoo.dylib\n").encode()
        data["bin/sdl-freerdp"] = macho((0xC, "@loader_path/libfoo.dylib"))

        def write_inputs():
            for name, content in data.items():
                (folder / name).write_bytes(content)
            lines = "".join(f"{sha(content)}  {name}\n" for name, content in sorted(data.items()))
            (folder / "SHA256SUMS").write_bytes(lines.encode())

        with patch.object(mac, "LICENSE_SHA256", sha(b"fixture")), patch.object(mac, "NOTICE_SHA256", sha(b"fixture")), \
                patch.object(mac, "_verify_signature") as verify, patch.object(stat, "S_IMODE", return_value=0o755):
            write_inputs()
            with self.assertRaisesRegex(ValueError, "Missing private dependency"):
                freerdp.mac_payload("osx-arm64", self.work)
            data["bin/libfoo.dylib"] = macho(client=False)
            write_inputs()
            files = freerdp.mac_payload("osx-arm64", self.work)
            self.assertEqual(files["bridge/freerdp/sdl-freerdp"].mode, EXEC)
            self.assertEqual(files["bridge/freerdp/libfoo.dylib"].mode, EXEC)
            self.assertTrue(verify.called)
            verify.side_effect = ValueError("signature rejected")
            with self.assertRaisesRegex(ValueError, "signature rejected"):
                freerdp.mac_payload("osx-arm64", self.work)
            (folder / "licenses/SOURCE.txt").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "SHA256SUMS mismatch"):
                freerdp.mac_payload("osx-arm64", self.work)
            (folder / "bin/extra").write_bytes(b"extra")
            with self.assertRaisesRegex(ValueError, "Unexpected Mac input"):
                freerdp.mac_payload("osx-arm64", self.work)

    def test_native_signature_required(self):
        with patch.object(mac.sys, "platform", "win32"), patch.object(mac.subprocess, "run") as run:
            with self.assertRaisesRegex(ValueError, "macOS codesign"):
                mac._verify_signature(self.work / mac.CLIENT)
            run.assert_not_called()

    @unittest.skipUnless((freerdp.CACHE / mac.SOURCE).is_file(), "prepare macOS source first")
    def test_stage_only_referenced_libraries_with_mock_signature(self):
        client = self.work / "local-client"
        client.write_bytes(macho((0xC, "@loader_path/libfoo.dylib")))
        (self.work / "libfoo.dylib").write_bytes(macho(client=False))
        (self.work / "libunused.dylib").write_bytes(b"unused")
        origins = self.work / "origins.txt"
        origins.write_text(mac.URL + mac.SOURCE + "\n" + mac.SOURCE_SHA256 + "\nsdl-freerdp libfoo.dylib\n",
                           encoding="utf-8")
        licenses = self.work / "licenses.txt"
        licenses.write_bytes(b"synthetic dependency license")
        args = ("osx-arm64", client, self.work, origins, licenses)
        with patch.object(mac, "MAC_ROOT", self.work / "out"), patch.object(mac, "_verify_signature") as verify, \
                patch.object(stat, "S_IMODE", return_value=0o755):
            verify.side_effect = ValueError("bad signature")
            with self.assertRaisesRegex(ValueError, "bad signature"):
                mac.prepare(*args)
            self.assertFalse((self.work / "out/osx-arm64").exists())
            verify.side_effect = None
            output = mac.prepare(*args)
            self.assertEqual(sorted(p.name for p in (output / "bin").iterdir()), ["libfoo.dylib", "sdl-freerdp"])
            self.assertEqual((output / "bin/sdl-freerdp").read_bytes(), client.read_bytes())
            self.assertTrue((output / "SHA256SUMS").is_file())
            self.assertEqual(len(mac.verified_payload("osx-arm64", output.parent)), 7)
            with self.assertRaisesRegex(ValueError, "Existing Mac input"):
                mac.prepare(*args)
        self.network.assert_not_called()


if __name__ == "__main__":
    unittest.main()
