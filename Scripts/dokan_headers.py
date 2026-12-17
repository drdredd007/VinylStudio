"""Fetch only the Dokan SDK header declarations, pinned by SHA-256."""
import argparse
import hashlib
from pathlib import Path
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "work" / "dokan"
UPSTREAM = "https://raw.githubusercontent.com/dokan-dev/dokany/v2.3.1.1000/"
HEADERS = {
    "dokan/dokan.h": "986dad86d25a422089f430d7976d914a3c8babb04e0c5bd041e9544c26f8322e",
    "dokan/fileinfo.h": "c463ca2e97804865ddef3397d30a9d36e74853cef47dae0e123ab47d2471b7a1",
    "sys/public.h": "d8485c7600947a396500a0d847ccf44d65ca831e3c63c1f92c724da36bf90895",
}


def prepare(offline=False):
    OUT.mkdir(exist_ok=True, parents=True)
    for path, digest in HEADERS.items():
        dest = OUT / Path(path).name
        if dest.is_file() and hashlib.sha256(dest.read_bytes()).hexdigest() == digest:
            continue
        if offline:
            raise RuntimeError(f"Missing verified Dokan header {path}")
        with urllib.request.urlopen(UPSTREAM + path, timeout=60) as response:
            data = response.read(150_000)
        if hashlib.sha256(data).hexdigest() != digest:
            raise RuntimeError(f"Unverified Dokan header {path}")
        dest.write_bytes(data)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--offline", action="store_true")
    prepare(**vars(parser.parse_args()))
