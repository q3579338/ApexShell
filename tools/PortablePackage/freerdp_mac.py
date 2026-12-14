"""Check local thin macOS SDL clients, or prepare the pinned FreeRDP source tarball."""

import argparse
import hashlib
import os
import re
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path, PurePosixPath

from downloads import OUT, checked_download
from formats import EXEC, Entry, check_native, require


VERSION = "3.34.2"
SOURCE = f"freerdp-{VERSION}.tar.gz"
URL = "https://pub.freerdp.com/releases/"
SOURCE_SHA256 = "190007b45a08cccc9a46cd1f792e7e67680a2c545398a3a9a3e99b142e64ba94"
LICENSE_SHA256 = "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"
NOTICE_SHA256 = "c870d52f42a8f93023b99a85fe68d02637d6b04e5f35bbcd7f98759adb4e4d49"
CLIENT = "sdl-freerdp"
MAC_ROOT = OUT / "freerdp-research" / "mac-native"
TARGETS = ("osx-arm64", "osx-x64")
DYLIB = r"lib[A-Za-z0-9_+.-]+\.dylib"
DOCUMENTS = {"licenses/SOURCE.txt", "licenses/LICENSE.FreeRDP.txt", "licenses/NOTICE.txt",
             "licenses/LICENSE.Dependencies.txt"}


def source(download):
    path = checked_download(OUT / "freerdp-research", URL, SOURCE, SOURCE_SHA256, download,
                            "freerdp_mac.py --fetch-source")
    with tarfile.open(path) as archive:
        base = f"freerdp-{VERSION}/"
        require(archive.extractfile(base + ".source_version").read().strip() == VERSION.encode(),
                "Wrong FreeRDP source version")
        require(hashlib.sha256(archive.extractfile(base + "LICENSE").read()).hexdigest() == LICENSE_SHA256,
                "Wrong FreeRDP license")
        notice = archive.extractfile(base + "winpr/libwinpr/sysinfo/cpufeatures/NOTICE").read()
        require(hashlib.sha256(notice).hexdigest() == NOTICE_SHA256, "Wrong FreeRDP NOTICE")
        require(archive.getmember(base + "client/SDL/SDL3/CMakeLists.txt").isfile(), "SDL3 client source missing")
    return path


def _linked(data, rid, name):
    """Read LC_* load commands in a little-endian 64-bit, single-architecture Mach-O."""
    check_native(data, rid, name)
    filetype, count, size = struct.unpack_from("<III", data, 12)
    require(filetype == (2 if name == CLIENT else 6), f"Wrong Mach-O type: {name}")
    offset, end = 32, 32 + size
    require(end <= len(data) and 0 < count <= size // 8, f"Invalid Mach-O header: {name}")
    libraries = []
    rpaths = set()
    deployment = []
    for _ in range(count):
        require(offset + 8 <= end, f"Truncated load commands: {name}")
        kind, length = struct.unpack_from("<II", data, offset)
        require(length >= 8 and length % 8 == 0 and offset + length <= end, f"Invalid load command: {name}")
        command = data[offset:offset + length]
        offset += length
        # LC_DYLD_ENVIRONMENT can override the checked library resolution.
        require(kind != 0x27, f"Embedded dyld environment: {name}")
        if kind == 0x32:  # LC_BUILD_VERSION
            require(length >= 24 and struct.unpack_from("<I", command, 8)[0] == 1, f"Not macOS: {name}")
            deployment.append(struct.unpack_from("<I", command, 12)[0])
        elif kind == 0x24 and length >= 16:  # LC_VERSION_MIN_MACOSX
            deployment.append(struct.unpack_from("<I", command, 8)[0])
        elif kind in (0xC, 0x80000018, 0x8000001F, 0x20, 0x80000023, 0x8000001C, 0xE):
            # load, weak load, re-export, lazy load, upward load, rpath, dynamic linker
            require(length >= 16, f"Invalid load path: {name}")
            start = struct.unpack_from("<I", command, 8)[0]
            stop = command.find(b"\0", start)
            require(12 <= start < stop, f"Invalid load path: {name}")
            value = command[start:stop].decode("utf-8")
            if kind == 0x8000001C:
                require(value in ("@loader_path", "@executable_path"), f"External RPATH: {value}")
                rpaths.add(value)
            elif kind == 0xE:
                require(value == "/usr/lib/dyld", f"Unexpected dynamic linker: {value}")
            else:
                libraries.append(value)
    require(offset == end and len(deployment) == 1 and 0 < deployment[0] <= (14 << 16),
            f"Missing or unsupported macOS deployment target: {name}")
    require("/usr/lib/libSystem.B.dylib" in libraries, f"Missing system runtime: {name}")
    dependencies = set()
    for path in libraries:
        if path.startswith(("/usr/lib/", "/System/Library/Frameworks/")):
            require(".." not in PurePosixPath(path).parts, f"Unsafe dependency: {path}")
            continue
        prefix, _, library = path.partition("/")
        require((prefix in ("@loader_path", "@executable_path") or (prefix == "@rpath" and rpaths))
                and re.fullmatch(DYLIB, library), f"External dependency: {path}")
        dependencies.add(library)
    return dependencies


def _verify_signature(path):
    require(sys.platform == "darwin", "Mac FreeRDP inputs require macOS codesign verification")
    subprocess.run(["/usr/bin/codesign", "--verify", "--strict", str(path)], check=True,
                   stdin=subprocess.DEVNULL, capture_output=True, timeout=30)


def _manifest(data):
    return "".join(f"{hashlib.sha256(content).hexdigest()}  {name}\n"
                   for name, content in sorted(data.items())).encode()


def _read_local(path):
    path = Path(path).absolute()
    require(path.resolve() == path and not path.is_symlink() and path.is_file(), f"Missing or linked input: {path}")
    return path.read_bytes()


def prepare(rid, client, libraries, provenance, dependency_licenses):
    """Stage an already built, signed SDL client and only the libraries it references."""
    require(rid in TARGETS, "Unsupported FreeRDP Mac target")
    require(MAC_ROOT.resolve() == MAC_ROOT, "Linked FreeRDP output root")
    destination = MAC_ROOT / rid
    require(not destination.is_symlink() and not destination.exists(), f"Existing Mac input: {destination}")
    data = {"licenses/SOURCE.txt": _read_local(provenance),
            "licenses/LICENSE.Dependencies.txt": _read_local(dependency_licenses)}
    with tarfile.open(source(False)) as archive:
        base = f"freerdp-{VERSION}/"
        data["licenses/LICENSE.FreeRDP.txt"] = archive.extractfile(base + "LICENSE").read()
        data["licenses/NOTICE.txt"] = archive.extractfile(base + "winpr/libwinpr/sysinfo/cpufeatures/NOTICE").read()
    pending = {CLIENT}
    while pending:
        name = pending.pop()
        if "bin/" + name in data:
            continue
        binary = _read_local(client if name == CLIENT else Path(libraries) / name)
        pending.update(_linked(binary, rid, name))
        data["bin/" + name] = binary
    data["SHA256SUMS"] = _manifest(data)
    MAC_ROOT.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=MAC_ROOT) as temp:
        folder = Path(temp) / rid
        (folder / "bin").mkdir(parents=True)
        (folder / "licenses").mkdir()
        for name, content in data.items():
            mode = 0o755 if name.startswith("bin/") else 0o644
            with open(folder / name, "xb", opener=lambda p, flags: os.open(p, flags, mode)) as output:
                output.write(content)
        verified_payload(rid, temp)
        require(not destination.is_symlink() and not destination.exists(), f"Existing Mac input: {destination}")
        folder.rename(destination)
    return destination


def verified_payload(rid, root):
    require(rid in TARGETS, "Unsupported FreeRDP Mac target")
    folder = Path(root).absolute() / rid
    require(folder.resolve() == folder and folder.is_dir(), f"Missing or linked input: {folder}")
    data = {}
    for path in sorted(folder.rglob("*")):
        name = path.relative_to(folder).as_posix()
        require(path.resolve() == path and not path.is_symlink(), f"Linked Mac input: {name}")
        if path.is_dir():
            require(name in ("bin", "licenses"), f"Unexpected directory: {name}")
            continue
        require(path.is_file() and (name in DOCUMENTS or name in ("SHA256SUMS", "bin/" + CLIENT)
                                    or re.fullmatch("bin/" + DYLIB, name)), f"Unexpected Mac input: {name}")
        if name.startswith("bin/"):
            require(stat.S_IMODE(path.stat().st_mode) == 0o755, f"Expected mode 0755: {name}")
        data[name] = path.read_bytes()
        require(data[name], f"Empty Mac input: {name}")
    require(DOCUMENTS | {"SHA256SUMS", "bin/" + CLIENT} <= data.keys(), "Incomplete macOS FreeRDP input")
    sums = data.pop("SHA256SUMS")
    require(sums == _manifest(data), "Mac FreeRDP SHA256SUMS mismatch")
    require(hashlib.sha256(data["licenses/LICENSE.FreeRDP.txt"]).hexdigest() == LICENSE_SHA256,
            "Incorrect FreeRDP license")
    require(hashlib.sha256(data["licenses/NOTICE.txt"]).hexdigest() == NOTICE_SHA256,
            "Incorrect FreeRDP NOTICE")
    provenance = data["licenses/SOURCE.txt"].decode("utf-8")
    require(URL + SOURCE in provenance and SOURCE_SHA256 in provenance, "Missing FreeRDP source provenance")
    graph, files = {}, {"licenses/freerdp/SHA256SUMS": Entry(sums)}
    for name, content in data.items():
        subdir, filename = name.split("/")
        if subdir == "licenses":
            require("\0" not in content.decode("utf-8"), f"Invalid license document: {name}")
            files["licenses/freerdp/" + filename] = Entry(content)
            continue
        require(filename in provenance, f"Missing component provenance: {filename}")
        graph[filename] = _linked(content, rid, filename)
        _verify_signature(folder / name)
        require((folder / name).read_bytes() == content, f"Changed Mac input: {name}")
        files["bridge/freerdp/" + filename] = Entry(content, EXEC)
    pending, included = {CLIENT}, set()
    while pending:
        name = pending.pop()
        require(name in graph, f"Missing private dependency: {name}")
        included.add(name)
        pending.update(graph[name] - included)
    require(included == graph.keys(), "Unreferenced private Mac libraries")
    require(any(VERSION.encode() + b"\0" in data["bin/" + name] for name in included
                if name == CLIENT or name.startswith("libfreerdp")), "FreeRDP version marker missing")
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    inputs = parser.add_mutually_exclusive_group(required=True)
    inputs.add_argument("--fetch-source", action="store_true")
    inputs.add_argument("--verify-source", action="store_true")
    inputs.add_argument("--freerdp-root", type=Path)
    inputs.add_argument("--prepare-client", type=Path, help="local signed SDL executable")
    parser.add_argument("--rid", choices=TARGETS)
    parser.add_argument("--libraries", type=Path, help="flat folder of signed local dylibs")
    parser.add_argument("--provenance", type=Path, help="reviewed UTF-8 source and version record")
    parser.add_argument("--dependency-licenses", type=Path, help="reviewed third-party notices and licenses")
    args = parser.parse_args()
    if args.prepare_client:
        if not (args.rid and args.provenance and args.dependency_licenses):
            parser.error("--prepare-client requires --rid, --provenance and --dependency-licenses")
        print(prepare(args.rid, args.prepare_client, args.libraries or args.prepare_client.parent,
                      args.provenance, args.dependency_licenses))
    elif args.freerdp_root:
        for rid in (args.rid,) if args.rid else TARGETS:
            files = verified_payload(rid, args.freerdp_root)
            print(f"Verified {rid} FreeRDP ({len(files)} entries)")
    else:
        print(source(args.fetch_source))


if __name__ == "__main__":
    main()
