"""Unix file metadata for deterministic .app ZIP and Debian binary archives."""

import gzip
import io
import stat
import struct
import tarfile
import zipfile
from dataclasses import dataclass
from pathlib import PurePosixPath


@dataclass(frozen=True)
class Entry:
    data: bytes = b""
    mode: int = stat.S_IFREG | 0o644


EXEC = stat.S_IFREG | 0o755
DIRECTORY = Entry(b"", stat.S_IFDIR | 0o755)
EPOCH = 315532800  # 1980-01-01 UTC, also the first date supported by ZIP


def require(condition, label):
    if not condition:
        raise ValueError(label)


def check_native(data, rid, label):
    os_name, cpu = rid.split("-")
    require(len(data) >= 32, f"Truncated native binary at {label}")
    if os_name == "osx":
        expected = {"x64": 0x01000007, "arm64": 0x0100000C}[cpu]
        valid = data[:4] == b"\xcf\xfa\xed\xfe" and struct.unpack_from("<I", data, 4)[0] == expected
    else:
        expected = {"x64": 62, "arm64": 183}[cpu]
        valid = data[:6] == b"\x7fELF\x02\x01" and struct.unpack_from("<H", data, 18)[0] == expected
    require(valid, f"Expected {rid} native binary at {label}")


def directory_tree(files):
    tree = files.copy()
    for name in files:
        path = PurePosixPath(name)
        require(name and name == str(path) and not path.is_absolute() and
                ".." not in path.parts and "\\" not in name, f"Unsafe archive path {name}")
        for parent in path.parents:
            if parent != PurePosixPath("."):
                require(tree.setdefault(str(parent), DIRECTORY) == DIRECTORY,
                        f"Non-directory ancestor of {name}")
    return dict(sorted(tree.items()))


def write_zip(path, tree):
    with zipfile.ZipFile(path, "x") as zip_out:
        for name, entry in tree.items():
            is_dir = stat.S_ISDIR(entry.mode)
            info = zipfile.ZipInfo(name + ("/" if is_dir else ""))
            info.create_system = 3
            info.external_attr = entry.mode << 16 | (0x10 if is_dir else 0)
            if stat.S_ISREG(entry.mode):
                info.compress_type = zipfile.ZIP_DEFLATED
            zip_out.writestr(info, entry.data)


def verify_zip(path, tree):
    with zipfile.ZipFile(path) as archive:
        require(len(archive.infolist()) == len(tree), f"{path.name} entry count")
        for info, (name, entry) in zip(archive.infolist(), tree.items(), strict=True):
            require(info.filename == name + ("/" if stat.S_ISDIR(entry.mode) else "") and
                    info.create_system == 3 and info.external_attr >> 16 == entry.mode and
                    archive.read(info) == entry.data, f"{path.name} payload mismatch at {name}")


def tar_gz(tree):
    buf = io.BytesIO()
    with gzip.GzipFile(fileobj=buf, mode="wb", mtime=EPOCH, compresslevel=6) as output:
        with tarfile.open(fileobj=output, mode="w", format=tarfile.GNU_FORMAT) as tar:
            for name, entry in tree.items():
                info = tarfile.TarInfo("./" + name)
                info.mtime = EPOCH
                info.mode = stat.S_IMODE(entry.mode)
                info.uname = info.gname = "root"
                if stat.S_ISDIR(entry.mode):
                    info.type = tarfile.DIRTYPE
                elif stat.S_ISLNK(entry.mode):
                    info.type = tarfile.SYMTYPE
                    info.linkname = entry.data.decode()
                else:
                    info.size = len(entry.data)
                tar.addfile(info, io.BytesIO(entry.data))
    return buf.getbuffer()


def ar_header(name, size):
    # Common ar header, fixed 60-byte ASCII record. No long member names.
    header = f"{name:<16}{EPOCH:<12}{0:<6}{0:<6}{'100644':<8}{size:<10}" + "\x60\n"
    require(len(header) == 60, "Debian ar header overflow")
    return header.encode("ascii")


def write_deb(path, control, tree):
    with path.open("xb") as package:
        package.write(b"!<arch>\n")
        for name, value in (("debian-binary", b"2.0\n"), ("control.tar.gz", control), ("data.tar.gz", tree)):
            payload = value if isinstance(value, bytes) else tar_gz(value)
            package.write(ar_header(name, len(payload)))
            package.write(payload)
            if len(payload) % 2:
                package.write(b"\n")


def verify_tar(payload, tree):
    with tarfile.open(fileobj=io.BytesIO(payload), mode="r:gz") as tar:
        for info, (name, entry) in zip(tar, tree.items(), strict=True):
            require(info.name == "./" + name and info.uid == info.gid == 0 and
                    info.mode == stat.S_IMODE(entry.mode), f"Metadata mismatch at {name}")
            if stat.S_ISDIR(entry.mode):
                require(info.isdir(), name)
            elif stat.S_ISLNK(entry.mode):
                require(info.issym() and info.linkname.encode() == entry.data, name)
            else:
                require(info.isfile() and tar.extractfile(info).read() == entry.data, name)


def verify_deb(path, control, tree):
    with path.open("rb") as package:
        require(package.read(8) == b"!<arch>\n", "Missing ar header")
        for name, expected in (("debian-binary", None), ("control.tar.gz", control), ("data.tar.gz", tree)):
            header = package.read(60)
            size = int(header[48:58])
            require(header == ar_header(name, size), f"Malformed {name}")
            payload = package.read(size)
            require(len(payload) == size, f"Truncated {name}")
            if expected is None:
                require(payload == b"2.0\n", "Unsupported Debian package format")
            else:
                verify_tar(payload, expected)
            if size % 2:
                require(package.read(1) == b"\n", f"Missing padding after {name}")
        require(not package.read(1), "Unexpected Debian archive member")
