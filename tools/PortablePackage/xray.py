"""Fetch and verify the original Xray executables for the four desktop packages."""

import hashlib
import zipfile

from downloads import OUT, TARGETS, checked_download
from formats import EXEC, Entry, check_native, require


VERSION = "26.11.9"
PROJECT = "https://github.com/XTLS/Xray-core"
BASE_URL = f"{PROJECT}/releases/download/v{VERSION}/"
CACHE = OUT / "cache" / f"xray-{VERSION}"
# Release filename, official ZIP SHA-256 (also in .dgst), unmodified xray SHA-256.
RELEASES = {
    "osx-arm64": ("Xray-macos-arm64-v8a.zip",
                  "233f0c66681cd0726f81a6b2b6ed6a5710869e312047b522e46ed53035bebd26",
                  "1b2d5ebe3a4c332203db24b81a052c6d6688a7f80705090f031b7416013ee1b2"),
    "osx-x64": ("Xray-macos-64.zip",
                "488963e676e06f5e48547f9dd38116aaca8de4234959b4272ae8f284e658dfd0",
                "e0421c5877c4819f672b5bc56e553502a4e14efcc17ec88691240a5d7f52cc31"),
    "linux-arm64": ("Xray-linux-arm64-v8a.zip",
                    "64ed6858982a7f5eb85d88b811089063bd4f17561f4c8f44e0f1dc8e6f6430be",
                    "c2d1e66a130556d32089adcf38202fcb6f9027e41fb456cc2cda9a5fabdc093a"),
    "linux-x64": ("Xray-linux-64.zip",
                  "b651f7e1d9966ee2c1b1ee1bf8b52c72771824d3065dce96bbc8bcc19ed95f82",
                  "e87bce586acdb9136aa5b1f1d9c8db9f1ea1d145b6d86368c7f6f662f9f6a66d"),
}


def payload(rid, download=False):
    name, archive_hash, binary_hash = RELEASES[rid]
    path = checked_download(CACHE, BASE_URL, name, archive_hash, download, "xray.py")
    with zipfile.ZipFile(path) as archive:
        require(archive.getinfo("xray").external_attr >> 16 == EXEC, f"Invalid xray mode in {name}")
        binary = archive.read("xray")
        license_text = archive.read("LICENSE")
    require(hashlib.sha256(binary).hexdigest() == binary_hash, f"xray SHA-256 mismatch in {name}")
    check_native(binary, rid, name)
    source = f"""Xray-core v{VERSION} ({rid}, unmodified executable)
License: Mozilla Public License 2.0, see LICENSE.Xray.txt
Source: {PROJECT}/tree/v{VERSION}
Binary: {BASE_URL}{name}
Archive SHA-256: {archive_hash}
xray SHA-256: {binary_hash}
"""
    return {"bridge/xray": Entry(binary, EXEC),
            "licenses/LICENSE.Xray.txt": Entry(license_text),
            "licenses/SOURCE.Xray.txt": Entry(source.encode())}


if __name__ == "__main__":
    for target in TARGETS:
        payload(target, download=True)
