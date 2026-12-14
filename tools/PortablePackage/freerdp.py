"""Prepare and verify private FreeRDP 3 clients for optional, distribution-specific previews."""

import argparse
import hashlib
import io
import os
import re
import struct
import subprocess
import tarfile

from downloads import OUT, checked_download
from formats import EXEC, Entry, check_native, require


CACHE = OUT / "freerdp-research"
VERSIONS = {"debian13": "3.34.1+dfsg-2~bpo13+1", "ubuntu2404": "3.33.1+dfsg-0ubuntu0.24.04.1",
            "ubuntu2604": "3.33.1+dfsg-0ubuntu0.26.04.1"}
FLAVORS = tuple(VERSIONS)
ARCHES = {"linux-x64": ("amd64", "x86_64"), "linux-arm64": ("arm64", "aarch64")}
DEBIAN = "https://deb.debian.org/debian/pool/main/"
UBUNTU = {"amd64": "https://security.ubuntu.com/ubuntu/pool/",
          "arm64": "https://ports.ubuntu.com/ubuntu-ports/pool/"}
SSO = DEBIAN + "s/sso-mib/"
SSO_VERSION = "0.10.2-1~bpo13+1"
SSO_SOURCES = {
    f"sso-mib_{SSO_VERSION}.dsc": "c34a1387a0235b3d107eb180c7b693646d58b8af1b2d9469cd59874f4dc5c52a",
    "sso-mib_0.10.2.orig.tar.gz": "1946b830b6e627d315755b94aa69b93de82952d1fbb25010b6f363fc02a07f0c",
    f"sso-mib_{SSO_VERSION}.debian.tar.xz": "4f137c3537726df3b08196c4972d1d167ae2ad5f923d7fcb35f4ec197d307529",
}
APACHE = "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"
LIBS = {"libfreerdp-client3-3": "libfreerdp-client3.so.3", "libfreerdp3-3": "libfreerdp3.so.3",
        "libwinpr3-3": "libwinpr3.so.3"}
# Packages.xz in trixie-backports, noble-security and resolute-security.
# Order: X11 client, FreeRDP client library, core, WinPR and (Debian only) sso-mib.
HASHES = {
    ("debian13", "amd64"): (
        "472ef079417a4a6ab8d8b9aaf8a7cdd19d643323206d2a2c4f4b6c95bcde0fe3",
        "502214be008df5e472cfc646675e0c58631578a380c731701650883f5074a979",
        "19327ebc72376ce7485f526e5a5dfdcff76e74b937775d1dc7c90e89f3ba8810",
        "e8c84f807c400861736c99574a6f4b325e12a4ec8ed51c78acdbf748eb15edab",
        "89121d9069ad8e179d16f1f5f230a42233d4ed9b829564048f25c17e466b157d",
    ),
    ("debian13", "arm64"): (
        "a113835157254fa660d9cbd3e73dff8cf074e44a55a06187dd3b1bcc8d5e672a",
        "92b3d13b8f03a196d1d3baffb574dc2cadc9fbdf3a97d6e3b64b3fe7cbebad7d",
        "870cad0281a329145963db46ce818517902df3b402ec49a259d91b0fb8a57fec",
        "93d1d22e88de8c11764f3bb36810b71bddcb2324d07e7f0c93d9b1bb417cfacb",
        "564e1515ec7930d917d8a9e470c2dd416425dc45148e5ed5aecdbe234466a6e1",
    ),
    ("ubuntu2404", "amd64"): (
        "7dd8a8c8356b538cfcb5c80f4401bee8e5eabb1079ab2fcc5e38109252caff79",
        "18bf708992ef1c5ac260a22cc3c3d00bddeb95e7bd3e5d61a8bc8bcf8242faae",
        "29fb7b6cec3ac1768406600ac8daaf089033be1125e495e6870635f510500e0c",
        "8bd8c9249d543c6c513743d630b6b7a4b687398c4ad51af74a84d129218248e3",
    ),
    ("ubuntu2404", "arm64"): (
        "ac78637f48cf0b89b4fe4694d674cc0542ee3db9c7ed39da75f17281d48efd12",
        "efa0ecb6181d8db2592a8939cdb0d261f7dea7c7c9b51e45ee1b6a1de4c4e2be",
        "7e6a72bf4fd85830afe5d6db03f3a550a0eac953fc77e4a9f447a3de399f1060",
        "9847d442ea8270d2230744147d6de9472de9d3e5e4566b3954d1d422d788a207",
    ),
    ("ubuntu2604", "amd64"): (
        "dbf6457de966f795d04213f162c2849f367d8f053f76f7f42bb058821c6e82de",
        "bdfc8b56f4c409f5185d73eee616dde99ffae117722a09275c2d8b5cc44d17f7",
        "ea11eadafc49a923baff4cb61c7f35efb6aecd054c57d0e3a530593b6da60f6a",
        "4ada820d3da3be05853746039cf0482327573d436c4e8ed4a870ce1226df47cc",
    ),
    ("ubuntu2604", "arm64"): (
        "36b65a139c87a1a12183ebaf797168514535719a1ab6053f2a5b5de56cd001ef",
        "39db393391776d1a348ddf92b1be37e7497e7fa1e86afd37691df8bd7c797b69",
        "bb40688709aed23b6c2838170ecb56cdbd83d8449d5ab5df6043adbd7af24c27",
        "36cb93dc6911e7e62e52c334332adeb442722cba64beceb90c2fad27c544e03f",
    ),
}

# Every direct DT_NEEDED entry must be either a private library or covered by Depends.
SYSTEM = {
    "libc.so.6": "libc6", "libm.so.6": "libc6", "ld-linux-x86-64.so.2": "libc6",
    "ld-linux-aarch64.so.1": "libc6", "libgcc_s.so.1": "libgcc-s1", "libz.so.1": "zlib1g",
    "libX11.so.6": "libx11-6", "libXext.so.6": "libxext6", "libXinerama.so.1": "libxinerama1",
    "libXcursor.so.1": "libxcursor1", "libXi.so.6": "libxi6", "libXrender.so.1": "libxrender1",
    "libXrandr.so.2": "libxrandr2", "libXfixes.so.3": "libxfixes3", "libxkbfile.so.1": "libxkbfile1",
    "libusb-1.0.so.0": "libusb-1.0-0", "libcups.so.2": "libcups2t64", "libasound.so.2": "libasound2t64",
    "libpulse.so.0": "libpulse0", "libfuse3.so.3": "libfuse3-3", "libfuse3.so.4": "libfuse3-4",
    "libkrb5.so.3": "libkrb5-3", "libk5crypto.so.3": "libk5crypto3", "libcbor.so.0.10": "libcbor0.10",
    "libfido2.so.1": "libfido2-1", "libsndio.so.7": "libsndio7.0", "libgobject-2.0.so.0": "libglib2.0-0t64",
    "libglib-2.0.so.0": "libglib2.0-0t64", "libgio-2.0.so.0": "libglib2.0-0t64",
    "libjson-glib-1.0.so.0": "libjson-glib-1.0-0", "libuuid.so.1": "libuuid1", "libcairo.so.2": "libcairo2",
    "libssl.so.3": "libssl3t64", "libcrypto.so.3": "libssl3t64", "libopus.so.0": "libopus0",
    "libswscale.so.8": "libswscale8", "libavutil.so.59": "libavutil59", "libavcodec.so.61": "libavcodec61",
    "libswresample.so.5": "libswresample5", "libsystemd.so.0": "libsystemd0", "libjson-c.so.5": "libjson-c5",
    "libpng16.so.16": "libpng16-16t64", "libwebp.so.7": "libwebp7", "libjpeg.so.8": "libjpeg8",
    "libjpeg.so.62": "libjpeg62-turbo", "liburiparser.so.1": "liburiparser1",
    **{f"libicuuc.so.{v}": f"libicu{v}" for v in (74, 76, 78)},
}


def _input(url, name, expected, download):
    path = checked_download(CACHE, url, name, expected, download, "freerdp.py")
    data = path.read_bytes()
    require(hashlib.sha256(data).hexdigest() == expected, f"Changed FreeRDP input {name}")
    return data


def _members(data):
    require(data.startswith(b"!<arch>\n"), "Invalid deb magic")
    offset = 8
    result = {}
    for part in ("debian-binary", "control", "data"):
        header = data[offset:offset + 60]
        require(header.endswith(b"\x60\n"), "Truncated deb header")
        name = header[:16].rstrip().decode("ascii")
        size = int(header[48:58])
        offset += 60
        require(0 < size <= len(data) - offset, f"Invalid deb member size {name}")
        content = data[offset:offset + size]
        if part == "debian-binary":
            require(name == part and content == b"2.0\n", "Invalid Debian binary format")
        else:
            require(name in (part + ".tar.xz", part + ".tar.zst"), f"Unexpected deb member {name}")
            result[part] = (name, content)
        offset += size + size % 2
    require(offset == len(data), "Unexpected trailing deb data")
    return result


def _tar(name, data):
    if name.endswith(".zst"):
        # Python 3.11-3.13 has no zstd module. Use the existing Node build dependency.
        code = ("const a = require('node:fs').readFileSync(0);"
                "process.stdout.write(require('node:zlib').zstdDecompressSync(a,{maxOutputLength:16777216}))")
        env = {k: v for k, v in os.environ.items() if k.upper() not in ("NODE_OPTIONS", "NODE_PATH")}
        data = subprocess.run(["node", "-e", code], input=data, capture_output=True, check=True, timeout=30,
                              env=env, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout
    return tarfile.open(fileobj=io.BytesIO(data), mode="r:*")


def _regular(archive, name, mode=0o644):
    matches = [m for m in archive.getmembers() if m.name == name]
    require(len(matches) == 1 and matches[0].isfile() and matches[0].mode == mode and matches[0].size > 0,
            f"Missing or invalid FreeRDP file {name}")
    return archive.extractfile(matches[0]).read()


def _elf(data, rid, target):
    check_native(data, rid, target)
    require(len(data) >= 64 and struct.unpack_from("<H", data, 16)[0] == 3, f"Not ELF DYN: {target}")
    offset = struct.unpack_from("<Q", data, 40)[0]
    size, count = struct.unpack_from("<HH", data, 58)
    require(size == 64 and offset + size * count <= len(data), f"Invalid ELF sections: {target}")
    sections = [struct.unpack_from("<IIQQQQIIQQ", data, offset + i * size) for i in range(count)]
    dynamic = [s for s in sections if s[1] == 6]  # SHT_DYNAMIC
    require(len(dynamic) == 1 and dynamic[0][6] < count, f"Invalid dynamic section: {target}")
    table = dynamic[0]
    strings = sections[table[6]]
    require(strings[1] == 3 and strings[4] + strings[5] <= len(data) and table[9] == 16
            and table[5] % 16 == 0 and table[4] + table[5] <= len(data), f"Invalid ELF tables: {target}")
    names = data[strings[4]:strings[4] + strings[5]]
    needed, sonames = set(), []
    for tag, value in struct.iter_unpack("<QQ", data[table[4]:table[4] + table[5]]):
        require(tag not in (15, 29), f"Unexpected RPATH or RUNPATH: {target}")
        if tag in (1, 14):  # DT_NEEDED or DT_SONAME
            end = names.find(b"\0", value)
            require(end > value, f"Invalid dependency in {target}")
            name = names[value:end].decode("ascii")
            if tag == 1:
                needed.add(name)
            else:
                sonames.append(name)
    require(sonames == ([] if target == "xfreerdp3" else [target]), f"Wrong SONAME for {target}")
    return needed


def _packages(rid, flavor, download):
    require(rid in ARCHES and flavor in FLAVORS, "Unsupported FreeRDP target")
    arch, triple = ARCHES[rid]
    x11 = "freerdp3-x11" if flavor == "ubuntu2404" else "freerdp-x11"
    libraries = LIBS.copy()
    if flavor == "debian13":
        libraries["libsso-mib0"] = "libsso-mib.so.0"
    for package, expected in zip((x11, *libraries), HASHES[flavor, arch], strict=True):
        version = VERSIONS[flavor]
        if package == "libsso-mib0":
            base, version = SSO, SSO_VERSION
        elif flavor == "debian13":
            base = DEBIAN + "f/freerdp3/"
        else:
            base = UBUNTU[arch] + ("universe" if package == x11 else "main") + "/f/freerdp3/"
        name = f"{package}_{version}_{arch}.deb"
        parts = _members(_input(base, name, expected, download))
        with _tar(*parts["control"]) as archive:
            fields = dict(line.split(": ", 1) for line in _regular(archive, "./control").decode().splitlines()
                          if not line.startswith(" ") and ": " in line)
        require((fields["Package"], fields["Architecture"], fields["Version"]) == (package, arch, version),
                f"Wrong FreeRDP package {name}")
        dependencies = fields["Depends"].split(", ")
        target = libraries.get(package, "xfreerdp3")
        original = "xfreerdp3" if flavor == "ubuntu2404" else "xfreerdp"
        path = (f"./usr/bin/{original}" if package == x11 else
                f"./usr/lib/{triple}-linux-gnu/{target}.{version.split('+')[0].split('-')[0].split('.', 1)[1]}")
        yield package, target, path, parts["data"], dependencies, base + name, expected


def depends(rid, flavor):
    """Keep each system constraint from the pinned control files, excluding bundled libraries."""
    packages = list(_packages(rid, flavor, False))
    private = {item[0] for item in packages}
    return ", ".join(sorted({dep for item in packages for dep in item[4] if dep.split()[0] not in private}))


def payload(rid, flavor, download=False):
    """Return entries relative to resources/. No execution or extraction of the downloaded packages."""
    packages = list(_packages(rid, flavor, download))
    private = {p[1]: p[0] for p in packages if p[1] != "xfreerdp3"}
    files = {}
    notes = [f"FreeRDP X11 {VERSIONS[flavor]} ({flavor}, {rid})",
             "Original unmodified binaries under local names. See copyright, NOTICE and LICENSE-2.0.txt.",
             "Source: " + ("https://packages.debian.org/source/trixie-backports/freerdp3" if flavor == "debian13"
                           else "https://launchpad.net/ubuntu/+source/freerdp3/" + VERSIONS[flavor])]
    referenced = set()
    for package, target, path, data, deps, url, checksum in packages:
        executable = target == "xfreerdp3"
        with _tar(*data) as archive:
            binary = _regular(archive, path, 0o755 if executable else 0o644)
            if package == "libwinpr3-3":
                for doc in ("copyright", "NOTICE"):
                    files["licenses/freerdp/" + doc] = Entry(_regular(archive, f"./usr/share/doc/{package}/{doc}"))
            if package == "libsso-mib0":
                files["licenses/freerdp/sso-mib/copyright"] = Entry(
                    _regular(archive, "./usr/share/doc/libsso-mib0/copyright"))
        needed = _elf(binary, rid, target)
        expected = {dep.split()[0] for dep in deps}
        require({private.get(d, SYSTEM.get(d)) for d in needed} == expected,
                f"Unresolved or undeclared native dependencies in {package}")
        referenced.update(needed)
        files["bridge/freerdp/" + target] = Entry(binary, EXEC) if executable else Entry(binary)
        notes.extend(("", url, f"Archive SHA-256: {checksum}", f"{path} -> {target}",
                      f"Binary SHA-256: {hashlib.sha256(binary).hexdigest()}", "Needs: " + ", ".join(sorted(needed))))
    require(private.keys() <= referenced, "Unused private FreeRDP library")
    license_text = _input("https://www.apache.org/licenses/", "LICENSE-2.0.txt", APACHE, download)
    files["licenses/freerdp/LICENSE-2.0.txt"] = Entry(license_text)
    if flavor == "debian13":
        notes.extend(("", "libsso-mib.so.0 (LGPL-2.1) is used as a replaceable shared library.",
                      "Modification for personal use and reverse engineering for debugging those changes are permitted.",
                      "Complete corresponding Debian source and build files are in sso-mib/ alongside its license."))
        for name, sha in SSO_SOURCES.items():
            data = _input(SSO, name, sha, download)
            files["licenses/freerdp/sso-mib/" + name] = Entry(data)
            notes.extend((SSO + name, f"Source SHA-256: {sha}"))
            if name.endswith(".orig.tar.gz"):
                with _tar(name, data) as archive:
                    text = _regular(archive, "sso-mib-0.10.2/LICENSES/LGPL-2.1-only.txt", 0o664)
                files["licenses/freerdp/sso-mib/LGPL-2.1.txt"] = Entry(text)
    files["licenses/freerdp/SOURCE.txt"] = Entry(("\n".join(notes) + "\n").encode())
    return files


def mac_payload(rid, root):
    from freerdp_mac import verified_payload
    return verified_payload(rid, root)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--flavor", choices=FLAVORS)
    parser.add_argument("--rid", choices=tuple(ARCHES))
    parser.add_argument("--verify-only", action="store_true")
    args = parser.parse_args()
    for flavor in (args.flavor,) if args.flavor else FLAVORS:
        for rid in (args.rid,) if args.rid else ARCHES:
            files = payload(rid, flavor, not args.verify_only)
            print(f"Verified {flavor} {rid} ({len(files)} entries)", flush=True)


if __name__ == "__main__":
    main()
