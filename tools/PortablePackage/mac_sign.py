"""Offline ad hoc signing for the ApexShell preview. No identity or notarization."""

import argparse
import hashlib
import os
import platform
import plistlib
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import zipfile
from pathlib import Path, PurePosixPath

from downloads import OUT, checked_download, digest
from formats import Entry, directory_tree, require


APP = "ApexShell.app"
SEAL = "_CodeSignature/CodeResources"
SDK = OUT / "sdk"
URL = "https://github.com/indygreg/apple-platform-rs/releases/download/apple-codesign/0.29.0/"
# Upstream SHA256SUMS for the release archive, then SHA-256 of rcodesign inside.
RELEASES = {
    "x86_64-pc-windows-msvc": ("54bb500e2da7a8de02fcae0f331d1cac6e6d7173b4281042ff9c528ba3159aaa",
                               "4763d9e8a66a01a5cff91ad77071ec8a7032f2ebd103ba78fccddab397bb5dea"),
    "macos-universal": ("d98372d5524226ccf9dc0eda03d4e4f5826182dabb2fc3f2bd303ed9113a748d",
                        "75ef370d4de9fc99d8b26a168bed9c256da8364d8b9fdb2be762ab42fc6a9978"),
    "aarch64-unknown-linux-musl": ("4af92c87ddf52f5f2d1258a3b4e56c7dcb8f1b2468df744976c5f139e031961f",
                                  "79e9d9a5e36df464f42d23da5ccb97f041b0ad3207e57c9dc0053198193441f5"),
    "x86_64-unknown-linux-musl": ("dbe85cedd8ee4217b64e9a0e4c2aef92ab8bcaaa41f20bde99781ff02e600002",
                                 "dab9a7465f96aba3c81e793775510f745b91a46b6418e89f7317b5d8fc7bcea2"),
}


def host():
    cpu = platform.machine().lower()
    cpu = {"arm64": "aarch64", "amd64": "x86_64"}.get(cpu, cpu)
    target = {"darwin": "macos-universal", "win32": cpu + "-pc-windows-msvc",
              "linux": cpu + "-unknown-linux-musl"}.get(sys.platform)
    require(target in RELEASES, f"No pinned rcodesign for {sys.platform} {cpu}")
    return target


def signer(download=False):
    target = host()
    archive_hash, binary_hash = RELEASES[target]
    windows = target.endswith("windows-msvc")
    exe = SDK / "rcodesign.exe" if windows else SDK / target / "rcodesign"
    require(exe.resolve() == exe and not exe.is_symlink(), "Linked rcodesign path")
    if download and not exe.exists():
        stem = "apple-codesign-0.29.0-" + target
        archive = checked_download(SDK, URL, stem + (".zip" if windows else ".tar.gz"),
                                   archive_hash, True, "mac_sign.py --fetch-signer")
        member = stem + "/" + exe.name
        if windows:
            with zipfile.ZipFile(archive) as source:
                data = source.read(member)
        else:
            with tarfile.open(archive) as source:
                require(source.getmember(member).isfile(), "Invalid rcodesign archive member")
                data = source.extractfile(member).read()
        require(hashlib.sha256(data).hexdigest() == binary_hash, "Wrong rcodesign executable")
        exe.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=exe.parent) as work:
            temp = Path(work) / exe.name
            with open(temp, "xb", opener=lambda p, flags: os.open(p, flags, 0o700)) as output:
                output.write(data)
            temp.replace(exe)
    require(exe.is_file() and digest(exe) == binary_hash,
            "Missing or unverified rcodesign 0.29.0. Prepare with mac_sign.py --fetch-signer")
    return exe


def code_directory(data, name):
    """Check the primary SHA-256 CodeDirectory used by these thin Mach-O inputs."""
    require(len(data) >= 32 and data[:4] == b"\xcf\xfa\xed\xfe", f"Expected Mach-O at {name}")
    count, size = struct.unpack_from("<II", data, 16)
    pos = 32
    require(pos + size <= len(data), f"Truncated load commands at {name}")
    for _ in range(count):
        require(pos + 8 <= 32 + size, f"Missing load command at {name}")
        command, length = struct.unpack_from("<II", data, pos)
        require(8 <= length <= 32 + size - pos, f"Invalid load command at {name}")
        if command == 0x1D:  # LC_CODE_SIGNATURE
            require(length == 16, f"Invalid signature command at {name}")
            offset, length = struct.unpack_from("<II", data, pos + 8)
            break
        pos += length
    else:
        require(pos == 32 + size, f"Incomplete load commands at {name}")
        return None

    require(offset >= 32 + size and length >= 20 and offset + length == len(data),
            f"Invalid signature extent at {name}")
    blob = memoryview(data)[offset:offset + length]
    magic, total, count, slot, start = struct.unpack_from(">5I", blob)
    require(magic == 0xFADE0CC0 and 0 < count and slot == 0 and
            12 + 8 * count <= start <= total - 44 and total <= length, f"Bad signature at {name}")
    magic, size, _, _, hashes, _, special, pages, limit, width, algorithm, _, shift = struct.unpack_from(
        ">9I4B", blob, start)
    require(magic == 0xFADE0C02 and start + size <= total and limit == offset and
            (width, algorithm) == (32, 2) and shift in (12, 14) and pages == (limit - 1) // (1 << shift) + 1 and
            44 + special * width <= hashes and hashes + pages * width <= size,
            f"Invalid or unsupported CodeDirectory at {name}")
    directory = bytes(blob[start:start + size])
    code = memoryview(data)[:limit]
    for i in range(pages):
        page = code[i << shift:(i + 1) << shift]
        index = hashes + i * width
        require(hashlib.sha256(page).digest() == directory[index:index + width],
                f"Code page mismatch at {name} page {i}")
    return directory


def verify_bundle(directory, info, seal, name):
    flags, hashes, identifier, special = struct.unpack_from(">4I", directory, 12)
    bundle_id = plistlib.loads(info)["CFBundleIdentifier"].encode() + b"\0"
    require(flags & 2 and special >= 3 and directory.startswith(bundle_id, identifier) and
            directory[hashes - 32:hashes] == hashlib.sha256(info).digest() and
            directory[hashes - 96:hashes - 64] == hashlib.sha256(seal).digest(),
            f"Bundle signature mismatch at {name}")


def bundle_path(base):
    return base.removesuffix("Contents/").removesuffix("Versions/A/").rstrip("/")


def verify_resources(tree, bundles, cdhashes):
    """Verify nested CodeDirectory references and each sealed resource, including FreeRDP."""
    nested = {bundle_path(base): binary for binary, (base, _) in bundles.items()}
    covered = set()
    for binary, (base, info) in bundles.items():
        covered.update((binary, info, base + SEAL, base + "PkgInfo"))
        for relative, record in plistlib.loads(tree[base + SEAL].data)["files2"].items():
            name = base + relative
            if "cdhash" in record:
                expected = cdhashes.get(nested.get(name, name))
                require(expected and expected == record["cdhash"], f"Nested signature mismatch at {name}")
            else:
                require(name in tree and hashlib.sha256(tree[name].data).digest() == record["hash2"],
                        f"Resource mismatch at {name}")
            covered.add(name)
    require(nested.keys() - {APP} <= covered, "Unsealed nested bundle")
    for name, entry in tree.items():
        require(not stat.S_ISREG(entry.mode) or name in covered, f"Unsealed resource at {name}")


def sign_path(tool, root, path):
    # Never consult a personal rcodesign profile, identity or timestamp service.
    env = {"TMP": str(root), "TEMP": str(root), "TMPDIR": str(root),
           "SYSTEMROOT": os.environ.get("SYSTEMROOT", "")}
    command = [tool, "-C", "/dev/null", "sign", "--timestamp-url", "none", "--shallow", path]
    result = subprocess.run(command, cwd=root, env=env, stdin=subprocess.DEVNULL, capture_output=True,
                            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=180)
    if result.returncode:
        raise ValueError(f"Ad hoc signing failed for {path.name}: {result.stderr.decode(errors='replace')}")


def signing_path(name):
    # The framework signature covers Versions/A. Present that version directly
    # as a framework to rcodesign. Windows never needs to create its aliases.
    return name.replace(".framework/Versions/A/", ".framework/")


def verify_on_mac(root, tree):
    # Check the actual package layout, including Versions/Current aliases,
    # separately from the flattened view used by the cross-platform signer.
    for name, entry in tree.items():
        path = root / name
        if stat.S_ISDIR(entry.mode):
            path.mkdir()
        elif stat.S_ISLNK(entry.mode):
            path.symlink_to(entry.data.decode())
        else:
            with open(path, "xb", opener=lambda p, flags: os.open(p, flags, stat.S_IMODE(entry.mode))) as output:
                output.write(entry.data)
    subprocess.run(["/usr/bin/codesign", "--verify", "--deep", "--strict", root / APP],
                   check=True, stdin=subprocess.DEVNULL, timeout=180)


def signed(tree):
    tree = directory_tree(tree)
    require(APP in tree and all((n == APP or n.startswith(APP + "/")) and ":" not in n for n in tree),
            "Expected only ApexShell.app")
    require(OUT.resolve() == OUT, "Linked signing workspace")
    tool = signer()
    bundles = {}
    links = {}
    for name, entry in tree.items():
        if name.endswith(".app/Contents/Info.plist"):
            base = name.removesuffix("Info.plist")
            binary = base + "MacOS/" + PurePosixPath(base).parent.stem
        elif name.endswith(".framework/Versions/A/Resources/Info.plist"):
            base = name.removesuffix("Resources/Info.plist")
            framework = base.removesuffix("Versions/A/")
            binary = base + PurePosixPath(framework).stem
            links[framework + "Versions/Current"] = b"A"
            for child in (PurePosixPath(binary).name, "Resources", "Helpers", "Libraries"):
                if base + child in tree:
                    links[framework + child] = ("Versions/Current/" + child).encode()
        else:
            continue
        require(binary in tree and tree[binary].mode & 0o111 and
                plistlib.loads(entry.data)["CFBundleExecutable"] == PurePosixPath(binary).name,
                f"Invalid bundle executable at {name}")
        bundles[binary] = (base, name)
    require(len(bundles) == 9 and len(links) == 14 and
            {n: e.data for n, e in tree.items() if stat.S_ISLNK(e.mode)} == links,
            "Unexpected Electron bundles or framework aliases")

    with tempfile.TemporaryDirectory(dir=OUT) as temp:
        root = Path(temp)
        update = set(bundles)
        cdhashes = {}
        for name, entry in tree.items():
            if stat.S_ISDIR(entry.mode) or stat.S_ISLNK(entry.mode):
                continue
            require(stat.S_ISREG(entry.mode), f"Unsupported signing input {name}")
            path = root / signing_path(name)
            path.parent.mkdir(parents=True, exist_ok=True)
            with path.open("xb") as output:
                output.write(entry.data)
            freerdp = "/Resources/bridge/freerdp/" in name
            if not (entry.mode & 0o111):
                require(not freerdp, f"Expected an executable FreeRDP input at {name}")
                continue
            directory = code_directory(entry.data, name)
            if freerdp:
                require(directory, f"Expected a pre-signed FreeRDP input at {name}")
            # Linker-only signatures on Electron's Helpers lack a designated
            # requirement. rcodesign binds those helpers to the framework.
            if name in bundles or ".framework/Versions/A/Helpers/" in name:
                require(directory is None or struct.unpack_from(">I", directory, 12)[0] & 2,
                        f"Refusing to replace an identity signature at {name}")
                update.add(name)
            elif directory is None:
                sign_path(tool, root, path)
                update.add(name)

        # Sign children before the containing app. Shallow signing leaves
        # already-signed standalone .NET and other runtime binaries intact.
        for base, _ in sorted(bundles.values(), key=lambda item: -item[0].count("/")):
            sign_path(tool, root, root / bundle_path(base))
            seal = base + SEAL
            tree[seal] = Entry((root / signing_path(seal)).read_bytes())
        for name in sorted(update):
            data = (root / signing_path(name)).read_bytes()
            directory = code_directory(data, name)
            require(directory is not None, f"Missing signature at {name}")
            cdhashes[name] = hashlib.sha256(directory).digest()[:20]
            if name in bundles:
                base, info = bundles[name]
                verify_bundle(directory, tree[info].data, tree[base + SEAL].data, name)
            tree[name] = Entry(data, tree[name].mode)
        verify_resources(tree, bundles, cdhashes)
    tree = directory_tree(tree)
    if sys.platform == "darwin":
        with tempfile.TemporaryDirectory(dir=OUT) as temp:
            verify_on_mac(Path(temp), tree)
    return tree


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fetch-signer", action="store_true", help="prepare the pinned host rcodesign")
    print(signer(parser.parse_args().fetch_signer))
