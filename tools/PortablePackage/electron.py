"""Fetch pinned Electron release archives without running npm install scripts."""

import hashlib
import shutil
import tempfile
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "artifacts" / "portable-package"
VERSION = "45.7.0"
BASE_URL = f"https://github.com/electron/electron/releases/download/v{VERSION}/"
CACHE = OUT / "cache" / VERSION
# The four release hashes in this file also match electron@45.7.0/checksums.json.
CHECKSUM_LIST_HASH = "a04d985a0c34bad2136546036f81829eeed663423886b7cfab46595ea42da4fd"
TARGETS = ("osx-arm64", "osx-x64", "linux-arm64", "linux-x64")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def checked_file(name, expected, download):
    path = CACHE / name
    if path.resolve() != path or path.is_symlink():
        raise ValueError(f"Linked cache entry {name}")
    if not path.exists() and download:
        print(f"Downloading {name}", flush=True)
        with tempfile.TemporaryDirectory(dir=CACHE) as temp:
            partial = Path(temp) / name
            with urllib.request.urlopen(BASE_URL + name, timeout=120) as response:
                with partial.open("xb") as output:
                    shutil.copyfileobj(response, output, 1024 * 1024)
            if digest(partial) != expected:
                raise ValueError(f"Download SHA-256 mismatch for {name}")
            partial.replace(path)
    elif not path.exists():
        raise FileNotFoundError(f"Missing {name}. Run electron.py to prepare the cache.")
    elif digest(path) != expected:
        raise ValueError(f"Cache SHA-256 mismatch for {name}")
    print(f"Verified {name} {expected}", flush=True)
    return path


def archives(targets, download=False):
    if CACHE.resolve() != CACHE:
        raise ValueError("Linked Electron cache")
    CACHE.mkdir(parents=True, exist_ok=True)
    sums = checked_file("SHASUMS256.txt", CHECKSUM_LIST_HASH, download)
    hashes = {}
    for line in sums.read_text(encoding="utf-8").splitlines():
        checksum, filename = line.split()
        hashes[filename.lstrip("*")] = checksum

    def get(rid):
        name = f"electron-v{VERSION}-{rid.replace('osx-', 'darwin-')}.zip"
        return checked_file(name, hashes[name], download)

    with ThreadPoolExecutor(max_workers=4) as pool:
        return dict(zip(targets, pool.map(get, targets), strict=True))


if __name__ == "__main__":
    archives(TARGETS, download=True)
