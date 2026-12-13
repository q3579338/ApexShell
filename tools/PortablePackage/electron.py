"""Fetch pinned Electron release archives without running npm install scripts."""

from concurrent.futures import ThreadPoolExecutor

from downloads import OUT, ROOT, TARGETS, checked_download, digest


VERSION = "45.7.0"
BASE_URL = f"https://github.com/electron/electron/releases/download/v{VERSION}/"
CACHE = OUT / "cache" / VERSION
# The four release hashes in this file also match electron@45.7.0/checksums.json.
CHECKSUM_LIST_HASH = "a04d985a0c34bad2136546036f81829eeed663423886b7cfab46595ea42da4fd"


def checked_file(name, expected, download):
    return checked_download(CACHE, BASE_URL, name, expected, download, "electron.py")


def archives(targets, download=False):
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
