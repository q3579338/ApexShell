"""Build a script-free macOS product archive including POSIX metadata on Windows."""

from collections import Counter
from concurrent.futures import ThreadPoolExecutor
import hashlib
import lzma
import os
from pathlib import Path, PurePosixPath
import plistlib
import posixpath
import stat
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zlib

from formats import DIRECTORY, EPOCH, require

BLOCK = 16 << 20
COMPONENT = "ApexShell.pkg"
APP = "ApexShell.app"
GO_MODULE = Path(__file__).resolve().parent / "macpkg"


def build_helper(temp):
    exe = temp / ("macpkg.exe" if os.name == "nt" else "macpkg")
    subprocess.run(["go", "build", "-mod=readonly", "-trimpath", "-o", exe, "."],
                   cwd=GO_MODULE, check=True, env={**os.environ, "GOWORK": "off"})
    return exe


def write_cpio(dest, tree):
    # POSIX odc has no padding between headers. The root is the installation
    # directory, so only the app and its contents will be added to /Applications.
    links = Counter(str(PurePosixPath(p).parent) for p, e in tree.items() if stat.S_ISDIR(e.mode))
    with dest.open("xb") as stream:
        def add(ino, name, item):
            label = name.encode("utf8") + b"\0"
            nlink = 2 + links[name.removeprefix("./")] if stat.S_ISDIR(item.mode) else 1
            hdr = (f"070707000000{ino:06o}{item.mode:06o}000000000000{nlink:06o}000000"
                   f"{EPOCH:011o}{len(label):06o}{len(item.data):011o}")
            require(len(hdr) == 76 and b"\0" not in label[:-1], "Invalid cpio header")
            stream.write(hdr.encode("ascii"))
            stream.write(label)
            stream.write(item.data)

        add(1, ".", DIRECTORY)
        for index, (name, entry) in enumerate(tree.items(), 2):
            require((name == APP or name.startswith(APP + "/")) and "\\" not in name and
                    posixpath.normpath(name) == name and
                    (stat.S_ISREG(entry.mode) or stat.S_ISDIR(entry.mode) or stat.S_ISLNK(entry.mode))
                    and not entry.mode & 0o6000, f"Unexpected macOS entry {name}")
            if stat.S_ISLNK(entry.mode):
                link = entry.data.decode("utf8")
                target = posixpath.normpath(posixpath.join(posixpath.dirname(name), link))
                require(target.startswith(APP + "/") and "\0" not in link, f"Unsafe symlink {name}")
            add(index, "./" + name, entry)
        stream.write(b"070707" + b"0" * 35 + b"1" + b"0" * 17 + b"00001300000000000TRAILER!!!\0")


def compress_block(data):
    encoded = lzma.compress(data, preset=6, check=lzma.CHECK_NONE)
    if len(encoded) >= len(data):
        encoded = data
    return struct.pack(">QQ", len(data), len(encoded)) + encoded


def compress_payload(source, dest):
    # Same block size, dictionary and check as pkgbuild --compression latest.
    # Bound queued chunks, even on Python versions without map(buffersize=...).
    with source.open("rb") as src, dest.open("xb") as dst, ThreadPoolExecutor(4) as pool:
        dst.write(b"pbzx" + struct.pack(">Q", BLOCK))
        pending = []
        while chunk := src.read(BLOCK):
            pending.append(pool.submit(compress_block, chunk))
            if len(pending) == 4:
                dst.write(pending.pop(0).result())
        for future in pending:
            dst.write(future.result())


def metadata(tree, rid):
    info = plistlib.loads(tree[APP + "/Contents/Info.plist"].data)
    identifier = info["CFBundleIdentifier"]
    version = info["CFBundleVersion"]
    short = info["CFBundleShortVersionString"]
    cpu = {"osx-arm64": "arm64", "osx-x64": "x86_64"}[rid]
    minimum = info.get("LSMinimumSystemVersion", "13.0")
    if APP + "/Contents/Resources/bridge/freerdp/sdl-freerdp" in tree and int(minimum.split(".")[0]) < 14:
        minimum = "14.0"
    kb = sum((len(e.data) + 1023) // 1024 for e in tree.values())
    bundle = f'<bundle id="{identifier}"/>'
    component = f"""<?xml version="1.0" encoding="utf-8"?>
<pkg-info overwrite-permissions="false" relocatable="false" identifier="{identifier}" postinstall-action="none"
 version="{version}" format-version="2" install-location="/Applications" auth="root">
 <payload numberOfFiles="{len(tree)+1}" installKBytes="{kb}"/>
 <bundle path="./{APP}" id="{identifier}" CFBundleShortVersionString="{short}" CFBundleVersion="{version}"/>
 <bundle-version>{bundle}</bundle-version>
 <upgrade-bundle>{bundle}</upgrade-bundle>
 <update-bundle/><atomic-update-bundle/>
 <strict-identifier>{bundle}</strict-identifier><relocate/>
</pkg-info>
"""
    distribution = f"""<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<installer-gui-script minSpecVersion="2">
 <title>ApexShell</title>
 <options customize="never" require-scripts="false" hostArchitectures="{cpu}"/>
 <domains enable_localSystem="true" enable_currentUserHome="false" enable_anywhere="false"/>
 <volume-check><allowed-os-versions><os-version min="{minimum}"/></allowed-os-versions></volume-check>
 <choices-outline><line choice="default"><line choice="apexshell"/></line></choices-outline>
 <choice id="default"/>
 <choice id="apexshell" visible="false"><pkg-ref id="{identifier}"/></choice>
 <pkg-ref id="{identifier}" version="{version}" onConclusion="none" installKBytes="{kb}">#{COMPONENT}</pkg-ref>
</installer-gui-script>
"""
    return {"Distribution": distribution.encode(), COMPONENT + "/PackageInfo": component.encode()}


def verify_payload(payload, source):
    # Never extract an installer to the filesystem. Compare all cpio bytes,
    # including modes, link targets, owner, timestamps and the trailer.
    require(payload[:12] == b"pbzx" + struct.pack(">Q", BLOCK), "Bad pbzx header")
    with source.open("rb") as src:
        offset = 12
        while chunk := src.read(BLOCK):
            require(offset + 16 <= len(payload), "Truncated pbzx header")
            size, packed = struct.unpack_from(">QQ", payload, offset)
            offset += 16
            require(size == len(chunk) and 0 < packed <= size and
                    offset + packed <= len(payload), "Invalid pbzx chunk")
            data = payload[offset:offset + packed]
            if packed != size:
                reader = lzma.LZMADecompressor(format=lzma.FORMAT_XZ, memlimit=32 << 20)
                data = reader.decompress(data, max_length=size + 1)
                require(reader.eof and not reader.unused_data, "Unexpected XZ data")
            require(data == chunk, "Installer content mismatch")
            offset += packed
        require(offset == len(payload), "Trailing pbzx data")


def verify_pkg(path, expected, source):
    with path.open("rb") as package:
        header = package.read(28)
        require(len(header) == 28, "Truncated xar")
        magic, length, version, packed, size, alg = struct.unpack(">4sHHQQI", header)
        require((magic, length, version, alg) == (b"xar!", 28, 1, 3) and
                0 < packed < 1 << 20 and 0 < size < 1 << 20, "Invalid xar header")
        compressed = package.read(packed)
        heap = package.tell()
        require(package.read(32) == hashlib.sha256(compressed).digest(), "Invalid xar TOC checksum")
        xml = zlib.decompress(compressed)
        require(len(xml) == size, "Invalid xar TOC")
        toc = ET.fromstring(xml).find("toc")
        require(toc is not None and toc.findtext("checksum/size") == "32" and
                toc.findtext("checksum/offset") == "0", "Invalid xar checksum record")
        entries = {}
        for top in toc.findall("file"):
            name = top.findtext("name")
            if name == COMPONENT:
                require(top.findtext("type") == "directory", "Missing component")
                for item in top.findall("file"):
                    entries[name + "/" + item.findtext("name")] = item
            else:
                entries[name] = top
        require(len(list(toc.iter("file"))) == 5 and entries.keys() == expected.keys() | {COMPONENT + "/Payload"},
                "Unexpected xar content")
        intervals = []
        for name, entry in entries.items():
            data = entry.find("data")
            require(entry.findtext("type") == "file" and data.find("encoding").get("style") ==
                    "application/octet-stream", "Unexpected xar encoding")
            start, length = int(data.findtext("offset")), int(data.findtext("length"))
            require(length == int(data.findtext("size")) and 32 <= start and
                    heap + start + length <= path.stat().st_size, "Invalid member size")
            intervals.append((start, start + length))
            package.seek(heap + start)
            contents = package.read(length)
            checksum = hashlib.sha256(contents).hexdigest()
            require(all(data.findtext(k).lower() == checksum for k in ("archived-checksum", "extracted-checksum")),
                    "Invalid xar entry digest")
            if name in expected:
                require(contents == expected[name], f"Installer metadata mismatch at {name}")
            else:
                verify_payload(contents, source)
        last = 32
        for begin, end in sorted(intervals):
            require(begin == last, "Unexpected xar data")
            last = end
        require(heap + last == path.stat().st_size, "Unexpected xar trailer")


def installer(path, tree, rid, verify_only=False):
    with tempfile.TemporaryDirectory(dir=path.parent) as temp:
        work = Path(temp)
        exe = build_helper(work)
        source = work / "app.cpio"
        write_cpio(source, tree)
        expected = metadata(tree, rid)
        with source.open("rb") as stream:
            receipt = subprocess.check_output([exe, "bom"], stdin=stream)
        require(receipt.startswith(b"BOMStore"), "Invalid Mac bill of materials")
        expected[COMPONENT + "/Bom"] = receipt
        if not verify_only:
            (work / COMPONENT).mkdir()
            for name, value in expected.items():
                (work / name).write_bytes(value)
            compress_payload(source, work / COMPONENT / "Payload")
            with path.open("xb") as output:
                subprocess.run([exe, "xar"], cwd=work, stdout=output, check=True)
        verify_pkg(path, expected, source)
