"""Pinned release files shared by the desktop package inputs."""

import hashlib
import shutil
import tempfile
import urllib.request
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "artifacts" / "portable-package"
TARGETS = ("osx-arm64", "osx-x64", "linux-arm64", "linux-x64")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def checked_download(cache, base_url, name, expected, download, script):
    path = cache / name
    if cache.resolve() != cache or path.resolve() != path or path.is_symlink():
        raise ValueError(f"Linked cache entry {name}")
    if not path.exists() and download:
        print(f"Downloading {name}", flush=True)
        cache.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=cache) as temp:
            partial = Path(temp) / name
            with urllib.request.urlopen(base_url + name, timeout=120) as response:
                with partial.open("xb") as output:
                    shutil.copyfileobj(response, output, 1024 * 1024)
            if digest(partial) != expected:
                raise ValueError(f"Download SHA-256 mismatch for {name}")
            partial.replace(path)
    elif not path.exists():
        raise FileNotFoundError(f"Missing {name}. Run {script} to prepare the cache.")
    elif digest(path) != expected:
        raise ValueError(f"Cache SHA-256 mismatch for {name}")
    print(f"Verified {name} {expected}", flush=True)
    return path
