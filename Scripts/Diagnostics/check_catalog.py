"""Read the active native VinylStudio catalog in one explicitly selected Vodka process."""
from __future__ import annotations

import argparse
import ctypes
import hashlib
import json
import os
import re
import stat
import struct
import sys
from pathlib import Path


# 1.0.2.1 only. Validate the mapped image and a stock item before reading
# requested cards. A vehicle's part vector lives in SPECS, not the optional
# slot list associated with a currently loaded 3D model.
SESSION = re.compile(r"VinylStudio\.asi \| (?:native|Vodka 0\.7\.2) \| pid ([1-9][0-9]{0,9})")
BUILD = "1.0.2.1"
REFERENCE = Path(__file__).with_name("catalog-1.0.2.1.json")
WIDE = (0x9D559D03, 0x30D0F378, 0xE5D8A3874CCC4C3D, 0x800)
IDB, PRICES, HEAP, MODS, SPECS = 0xABB75A0, 0xABB9AA8, 0xAB83EC0, 0xAB83EB8, 0xA922F20
SLOT = 0x46268FEE
CATEGORY = 0x12D416B7
GROUP = 0x7A5E4819
SIG = {
    0x4AAAB00: "d2c82876ea45607a93e08fb2771d08c60394e752895d01dc24878e52f13fd76b",
    0x4AACC20: "b2fc8a2eaa24121ba170e191af439591a1c5a58910b4d2241bb10b052c6d0565",
    0x20A0750: "b8eefbb7bf950a797d5bc72a64411a8f7308b0b0c0427317883240b8a3ff38c2",
}


class Unavailable(Exception):
    """No conclusion can be drawn from this run."""


def key(n):
    return f"{n:08X}"


def u32(data, pos=0):
    return struct.unpack_from("<I", data, pos)[0]


def u64(data, pos=0):
    return struct.unpack_from("<Q", data, pos)[0]


def address(p):
    if not 0x10000 <= p < 0x0000800000000000:
        raise Unavailable("catalog pointer unavailable")
    return p


def reference():
    """Frozen numeric IDs from Native/card.rs (token order) and Native/vehicles.json."""
    data = json.loads(REFERENCE.read_text("utf-8"))
    try:
        cards = [tuple(int(k, 16) for k in row) for row in data["cards"]]
        vehicles = {}
        for code, (spec, stock) in data["vehicles"].items():
            parts = {}
            for row in stock:
                mid, item, shops = (int(k, 16) for k in row.split(":"))
                parts[mid] = (item, shops)
            if not parts or len(parts) != len(stock):
                raise ValueError
            vehicles[code] = (int(spec, 16), parts)
        if (len(cards) != 46 or len(vehicles) != 147 or
                len({item for item, mid, model in cards}) != len(cards) or
                len({mid for item, mid, model in cards}) != len(cards)):
            raise ValueError
    except (AttributeError, KeyError, TypeError, ValueError):
        raise Unavailable("unsupported or incomplete reference catalog") from None
    return cards, vehicles


def regular(path):
    info = path.lstat()
    if getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT or stat.S_ISLNK(info.st_mode):
        raise Unavailable(f"unexpected link in the native library: {path.name}")
    return info


def small(path, limit, *, prefix=False):
    if not stat.S_ISREG(regular(path).st_mode):
        raise Unavailable(f"expected a regular file: {path.name}")
    with path.open("rb") as stream:
        raw = stream.read(limit if prefix else limit + 1)
    if len(raw) > limit:
        raise Unavailable(f"{path.name} exceeds {limit} bytes")
    return raw.decode("utf-8-sig", "replace" if prefix else "strict").strip()


def selected(folder):
    if (folder / "disabled").exists():
        raise Unavailable("native library is disabled")
    generation = small(folder / "native.txt", 64)
    if generation in ("", "off"):
        raise Unavailable("no active generation in native.txt")
    if not re.fullmatch(r"[a-fA-F0-9]{32}", generation):
        raise Unavailable("invalid generation ID in native.txt")
    legacy = folder / "active.txt"
    if legacy.exists() and small(legacy, 64) not in ("", "off"):
        raise Unavailable("legacy library is active. Reconnect in the editor")
    return generation


def receipt(directory, generation):
    """Match the plugin's generation and fragment trailers, not a full integrity test."""
    parts = small(directory / "ready", 1024).splitlines()
    if len(parts) != 10 or parts[:2] != ["VINYL2", generation]:
        raise Unavailable("generation has no matching VINYL2 receipt")
    fragments = (("shop", 0, 2), ("paint", 2, 3), ("story", 3, 8), ("text", 4, 9))
    for name, kind, field in fragments:
        path = directory / (name + ".smr")
        info = regular(path)
        if not stat.S_ISREG(info.st_mode) or not 88 <= info.st_size <= 160 * 1024 * 1024:
            raise Unavailable(f"invalid fragment: {path.name}")
        with path.open("rb") as stream:
            magic, target, count = struct.unpack("<8sII", stream.read(16))
            stream.seek(-32, 2)
            trailer = stream.read(32)
        if (magic != b"COMETv1\0" or target != kind or not 1 <= count <= 2048 or
                len(trailer) != 32 or trailer.hex() != parts[field]):
            raise Unavailable(f"{path.name} does not match the current receipt")


def published_parts(work):
    """Mirror the exported finishes in Editor/NativeLibrary.cs and Native/body_parts.rs."""
    parts = work.get("parts", [])
    if not isinstance(parts, list) or len(parts) > 24:
        raise Unavailable("invalid parts in manifest")
    groups = {}
    for part in parts:
        if not isinstance(part, dict):
            raise Unavailable("invalid part in manifest")
        group, pid, finish, color = (part.get(k) for k in ("group", "id", "finish", "color"))
        if (group not in ("spoiler", "splitter") or group in groups or not isinstance(pid, str)
                or not isinstance(color, str) or not re.fullmatch(r"#[a-fA-F0-9]{6}", color)):
            raise Unavailable("invalid or duplicate part in manifest")
        if group == "spoiler":
            if finish != "Solid" or not re.fullmatch(r"spoiler(?:_histr|_mu)?_[0-9]{2}", pid):
                raise Unavailable("unsupported spoiler in manifest")
        elif (work["code"] != "dominator7" or pid != "splitter_01"
              or finish not in ("Solid", "Livery")):
            raise Unavailable("unsupported splitter in manifest")
        groups[group] = (pid, finish, color)
    return groups


def manifest(doc, generation, cards, vehicles):
    if not isinstance(doc, dict) or doc.get("generation") != generation:
        raise Unavailable("manifest and native.txt select different generations")
    # Earlier native exports omitted nativeVersion but used the same token format.
    version = doc.get("nativeVersion", 1)
    if type(version) is not int or version != 1:
        raise Unavailable("unsupported manifest version")
    works = doc.get("works")
    if not isinstance(works, list) or not 1 <= len(works) <= 16:
        raise Unavailable("expected 1 to 16 works in the active manifest")
    result, skipped, seen, ids = [], [], set(), set()
    for work in works:
        if not isinstance(work, dict):
            raise Unavailable("invalid project entry in manifest")
        token, code, name = (work.get(k) for k in ("token", "code", "name"))
        wid = work.get("id")
        if not isinstance(wid, str) or not re.fullmatch(r"[a-fA-F0-9]{32}", wid) or wid.lower() in ids:
            raise Unavailable("invalid or duplicate project ID")
        if not isinstance(code, str) or code not in vehicles:
            raise Unavailable(f"no vehicle reference for project {wid}")
        ids.add(wid.lower())
        mid = work.get("mid")
        if ("nativeVersion" not in doc and token is None and isinstance(mid, str)
                and re.fullmatch(r"[a-fA-F0-9]{8}", mid)):
            skipped.append(wid)
            continue
        if mid != "new" or work.get("primary") is not False:
            raise Unavailable("unsupported product type in manifest")
        if type(token) is not int or not 0 <= token < len(cards) or token in seen:
            raise Unavailable("missing, duplicate or unsupported card token")
        if (not isinstance(name, str) or not name.strip() or len(name.encode("utf-16-le")) > 128
                or not name.isprintable() or any(ch in "~<>%" for ch in name)):
            raise Unavailable(f"invalid card name for project {wid}")
        seen.add(token)
        result.append(dict(token=token, code=code, name=name, id=wid, parts=published_parts(work),
                           legacy_single="nativeVersion" not in doc and "parts" not in work))
    if not result:
        raise Unavailable("no independent cards in this generation. Existing-slot replacements are excluded")
    return result, skipped


def session_pid(lines):
    # Accept both the native receipt and the previous plugin's literal header.
    match = SESSION.fullmatch(lines[0] if lines else "")
    if not match or int(match[1]) >= 1 << 32:
        raise Unavailable("no supported session PID for this installation")
    return int(match[1])


def session(folder, pid, generation, started):
    path = folder / "native-session.log"
    if regular(path).st_mtime < started - 2:
        raise Unavailable("native-session.log predates this process")
    lines = small(path, 16384, prefix=True).splitlines()
    if session_pid(lines) != pid:
        raise Unavailable("native-session.log does not match the requested PID")
    if f"Ready {generation}" not in lines:
        reason = next((line for line in lines if line.startswith(("Skipped", "Disabled", "Ready "))), "no Ready message")
        raise Unavailable(f"current generation was not confirmed at launch ({reason}). Restart after export")


def from_vodka(path, library):
    """Select one exact installation via the plugin's own session receipt."""
    path = Path(os.path.abspath(path))
    if path.is_dir():
        path = path / "vodka.exe"
    if path.name.lower() != "vodka.exe" or not stat.S_ISREG(regular(path).st_mode):
        raise Unavailable("specify the exact vodka.exe or its containing folder")
    folder = (library or path.parent / "mods" / "VinylStudio").absolute()
    regular(folder)
    first = small(folder / "native-session.log", 16384, prefix=True).splitlines()
    return path, folder, session_pid(first)


def launch_log(root, pid, started):
    """Use a current launcher's log or a matching isolated QA session sidecar."""
    default = root / "logs" / "launcher.log"
    if default.is_file() and default.stat().st_mtime >= started - 2:
        return default

    # In a redirected QA run the PID is in the first line of the sidecar.
    # Never follow a log path supplied by the file itself.
    matches = []
    sessions = root / "Sessions"
    if sessions.is_dir():
        regular(sessions)
        for directory in sessions.iterdir():
            if not stat.S_ISDIR(regular(directory).st_mode):
                continue
            logs = directory / "logs"
            if not logs.is_dir():
                continue
            regular(logs)
            for status in logs.glob("*.status"):
                if regular(status).st_mtime < started - 2:
                    continue
                lines = small(status, 8192, prefix=True).splitlines()
                if not lines or lines[0] != f"vodka.exe PID {pid}" or any(
                        line.startswith("Vodka exit ") for line in lines):
                    continue
                candidate = status.with_suffix(".log")
                if candidate.is_file() and regular(candidate).st_mtime >= started - 2:
                    matches.append(candidate)
    if len(matches) != 1:
        raise Unavailable("no unique current launcher log. Specify the exact launch log with -Log")
    return matches[0]


def read_export(folder, cards, vehicles):
    """Read the selected export on disk, without asserting that Vodka loaded it."""
    regular(folder)
    generation = selected(folder)
    directory = folder / "sets" / generation
    regular(directory.parent)
    regular(directory)
    receipt(directory, generation)
    doc = json.loads(small(directory / "manifest.json", 256 * 1024))
    works, skipped = manifest(doc, generation, cards, vehicles)
    return generation, works, skipped


def load_library(folder, pid, started, cards, vehicles):
    generation, works, skipped = read_export(folder, cards, vehicles)
    session(folder, pid, generation, started)
    return generation, works, skipped


def launch_header(log, started):
    """Find only the last boot, including when a launcher appends several runs."""
    metadata = log.stat()
    if not stat.S_ISREG(metadata.st_mode):
        raise Unavailable("expected a regular Vodka launch log")
    if metadata.st_mtime < started - 2:
        raise Unavailable("launch log predates this PID")
    # Identify the last boot even when an unstamped core has just started.
    markers = (b"VODKA-BUILD-ID:", b"[launcher] Play ")
    with log.open("rb") as stream:
        stream.seek(0, 2)
        end, following = stream.tell(), b""
        while end:
            start = max(0, end - 512 * 1024)
            stream.seek(start)
            block = stream.read(end - start).replace(b"\0", b"") + following
            pos = max(block.rfind(marker) for marker in markers)
            if pos >= 0:
                return block[pos:].decode("utf-8", "replace")
            following = block[:512 * 1024]
            end = start
    raise Unavailable("no Vodka startup entry. Supply the log of this game launch with -Log")


def launcher_label(header):
    match = re.match(r"VODKA-BUILD-ID:([A-Za-z0-9._+/-]{1,149});", header)
    return match[1] if match else "native"


def mapped(header, folder):
    if not re.search(r"\bbuild\s+Series X 1\.0\.2\.1\b", header) or not re.search(r"\btitle\s+7952987A\b", header, re.I):
        raise Unavailable("expected Series X 1.0.2.1 and title 7952987A. Check the latest boot")
    plugins = re.findall(r"Mod VinylStudio loaded \((.+?\.asi)\)\.", header, re.I)
    if not plugins:
        plugins = re.findall(r"mod loaded mod_name=VinylStudio path=(.+?\.asi)\s*$", header, re.I | re.M)
    if not plugins or Path(os.path.abspath(plugins[-1])) != Path(os.path.abspath(folder.with_suffix(".asi"))):
        raise Unavailable("this log does not confirm VinylStudio.asi next to the library. Check -Log and -Library")
    maps = re.findall(r"mapped at\s+0x([0-9a-f]{5,16})\s+\(preferred 0x140000000\)", header, re.I)
    if len(set(maps)) != 1:
        raise Unavailable("missing or ambiguous game mapping in the latest boot")
    return address(int(maps[0], 16))


class Vodka:
    """Open only the requested Vodka process. No process enumeration, writes or debugger."""
    def __init__(self, pid):
        if sys.platform != "win32" or ctypes.sizeof(ctypes.c_void_p) != 8:
            raise Unavailable("64-bit Python on Windows is required")
        import ctypes.wintypes as wt
        k = ctypes.WinDLL("kernel32", use_last_error=True)
        self.close = k.CloseHandle
        self.close.argtypes = [wt.HANDLE]
        self.close.restype = wt.BOOL
        op = k.OpenProcess
        op.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
        op.restype = wt.HANDLE
        name = k.QueryFullProcessImageNameW
        name.argtypes = [wt.HANDLE, wt.DWORD, wt.LPWSTR, ctypes.POINTER(wt.DWORD)]
        name.restype = wt.BOOL
        self.rpm = k.ReadProcessMemory
        self.rpm.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
        self.rpm.restype = wt.BOOL
        if not 0 < pid < (1 << 32):
            raise Unavailable("explicit live PID required")
        self.handle = op(0x1000 | 0x0010, False, pid)  # QUERY_LIMITED_INFORMATION | VM_READ
        if not self.handle:
            raise Unavailable(f"cannot open this PID for reading (Windows {ctypes.get_last_error()})")
        try:
            n = wt.DWORD(32768)
            buf = ctypes.create_unicode_buffer(n.value)
            if not name(self.handle, 0, buf, ctypes.byref(n)) or Path(buf.value).name.lower() != "vodka.exe":
                raise Unavailable("PID does not belong to vodka.exe")
            self.path = Path(buf.value)
            times = k.GetProcessTimes
            times.argtypes = [wt.HANDLE] + [ctypes.POINTER(wt.FILETIME)] * 4
            times.restype = wt.BOOL
            stamps = [wt.FILETIME() for _ in range(4)]
            if not times(self.handle, *map(ctypes.byref, stamps)):
                raise Unavailable("cannot verify process start time")
            self.started = (stamps[0].dwHighDateTime << 32 | stamps[0].dwLowDateTime) / 10_000_000 - 11644473600
        except BaseException:
            self.close(self.handle)
            raise
        self.calls = self.total = 0

    def read(self, p, n):
        address(p)
        if not 0 < n <= 1024 * 1024 or self.calls >= 130000 or self.total + n > 24 * 1024 * 1024:
            raise Unavailable("catalog read limit exceeded")
        self.calls += 1
        self.total += n
        data = ctypes.create_string_buffer(n)
        received = ctypes.c_size_t()
        if not self.rpm(self.handle, p, data, n, ctypes.byref(received)) or received.value != n:
            raise Unavailable(f"read failed (Windows {ctypes.get_last_error()}). Check PID, mapping log and loading state")
        return data.raw

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close(self.handle)


def identity(read, base):
    head = read(base, 0x130)
    nt = u32(head, 0x3C)
    # Vodka prepares an image with entry point zero. Original headers may be restored.
    if (head[:2] != b"MZ" or nt != 0x78 or head[nt:nt+6] != b"PE\0\0\x64\x86"
            or u32(head, nt + 8) != 0x6AF783D4 or u32(head, nt + 0x50) != 0xB06D000
            or u32(head, nt + 0x28) not in (0, 0x56A1EC8)):
        raise Unavailable("wrong mapping or unsupported game build")
    for rva, sig in SIG.items():
        if hashlib.sha256(read(base + rva, 40)).hexdigest() != sig:
            raise Unavailable("catalog ABI differs from local 1.0.2.1")


class Rows:
    """Sorted product definitions and the two price tables."""
    def __init__(self, read, p, stride):
        self.read, self.ptr, self.count, self.stride = read, *struct.unpack("<QH", read(p, 10)), stride
        if self.count:
            address(self.ptr)
        self.keys = {}

    def find(self, target):
        lo, hi = 0, self.count
        while lo < hi:
            i = (hi + lo) // 2
            p = self.ptr + i * self.stride
            if i not in self.keys:
                self.keys[i] = u32(self.read(p, 4))
            k = self.keys[i]
            if target == k:
                return p
            if target < k:
                hi = i
            else:
                lo = i + 1
        return None

    def item(self, target):
        p = self.find(target)
        if not p:
            return None
        # The ItemDatabase search returns the row + 8, not the row base.
        r = self.read(p + 0x10, 0x24)
        if u32(r) != target:
            raise Unavailable("inconsistent product key")
        return u32(r, 4), u32(r, 8), u64(r, 0x18), u32(r, 0x20)


def price_count(prices, item):
    if not prices:
        return None
    for table in prices:
        p = table.find(item)
        if p:
            n = struct.unpack("<H", table.read(p + 0x20, 2))[0]
            if n:
                return n
    return 0


class Registry:
    """Vehicle and mod registries use 32-bit offsets into the metadata heap."""
    def __init__(self, read, heap, p, limit):
        self.read, self.heap = read, heap
        self.count, refs, ordered, dirty = struct.unpack("<IQBB", read(p + 0x14, 14))
        if not 0 < self.count <= limit:
            raise Unavailable("vehicle registry not ready or unexpected size")
        self.sorted = ordered == 1 and dirty != 1
        self.refs = struct.unpack(f"<{self.count}I", read(address(refs), 4 * self.count))
        self.known = {}
        self.all = None

    def at(self, i):
        if i not in self.known:
            if not self.refs[i]:
                raise Unavailable("sparse catalog, wait until loaded")
            data = self.read(self.heap + self.refs[i] + 0x10, 0x14)
            self.known[i] = (u32(data, 0x10), u64(data) if data[9] == 1 else 0)
        return self.known[i]

    def find(self, target):
        if not self.sorted:
            if self.all is None:
                self.all = dict(self.at(i) for i in reversed(range(self.count)))
            return self.all.get(target)
        lo, hi = 0, self.count
        while lo < hi:
            i = (hi + lo) // 2
            k, val = self.at(i)
            if k == target:
                return val
            if target < k:
                hi = i
            else:
                lo = i + 1
        return None

    def mod(self, mid, *, features=False):
        p = self.find(mid)
        if not p:
            return None
        b = self.read(address(p) + 8, 64)
        result = dict(mid=u32(b), slot=u32(b, 4), item=u32(b, 8), shops=u64(b, 56) & ((1 << 44) - 1))
        if features:
            n, rows = struct.unpack_from("<IQ", b, 0x34 - 8)
            if n > 32:
                raise Unavailable("unexpected feature count")
            result["features"] = struct.unpack(f"<{n}I", self.read(address(rows), n * 4)) if n else ()
        return result

    def parts(self, spec):
        # Native/pack/insert.rs inserts the MID into this list after the template.
        p = self.find(spec)
        if not p or u32(self.read(address(p) + 8, 4)) != spec:
            raise Unavailable(f"no matching vehicle specification {key(spec)}")
        start = self.read(p + 0x2C, 12)
        n, rows = struct.unpack("<IQ", start)
        if not 0 < n <= 2048:
            raise Unavailable("unexpected part count in vehicle specification")
        ids = struct.unpack(f"<{n}I", self.read(address(rows), n * 4))
        if self.read(p + 0x2C, 12) != start:
            raise Unavailable("vehicle parts changed while checking")
        return ids


def stock_summary(stock, parts, items, mods, prices):
    """Count only known stock references, never unknown mods or hidden aliases."""
    errors, priced = {}, 0
    for mid, (item, mask) in stock.items():
        product = items.item(item)
        part = mods.mod(mid)
        issues = []
        if not product or product[:2] != (CATEGORY, GROUP) or product[3] != mid:
            issues.append("product link")
        if not part or part != dict(mid=mid, slot=SLOT, item=item, shops=mask):
            issues.append("mod or shop mask")
        if parts.count(mid) != 1:
            issues.append("vehicle part list")
        if issues:
            errors[key(mid)] = issues
        if price_count(prices, item):
            priced += 1
    return dict(confirmed=len(stock) - len(errors), expected=len(stock), priced=priced, errors=errors)


def feature_ids(work):
    """Match Native/card.rs: JSON string values, numeric token, BLAKE3 words 1 and 4."""
    name = f'VinylStudio.2/{json.dumps(work["id"])}/{json.dumps(work["code"])}/{work["token"]}'
    words = _id_words(name.encode("ascii"))
    return words[1], words[4]


def _id_words(data):
    """BLAKE3 for short project identifiers only (one chunk, at most two blocks).

    The portable checker needs no Python package or native binary. The algorithm
    follows the BLAKE3 team's CC0 reference implementation. The first 32 bytes
    are returned as little-endian words, as consumed by the native exporter.
    """
    if not 1 <= len(data) <= 128:
        raise Unavailable("unsupported project identifier length")
    iv = [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
          0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19]
    permutation = (2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8)
    mask = 0xFFFFFFFF

    def rotate(value, n):
        return ((value >> n) | (value << (32 - n))) & mask

    def mix(a, b, c, d, x, y):
        for word, left, right in ((x, 16, 12), (y, 8, 7)):
            state[a] = (state[a] + state[b] + word) & mask
            state[d] = rotate(state[d] ^ state[a], left)
            state[c] = (state[c] + state[d]) & mask
            state[b] = rotate(state[b] ^ state[c], right)

    cv = iv
    for start in range(0, len(data), 64):
        block = data[start:start + 64]
        flags = 1 if start == 0 else 0  # CHUNK_START
        if start + len(block) == len(data):
            flags |= 2 | 8  # CHUNK_END | ROOT
        state = cv + iv[:4] + [0, 0, len(block), flags]
        words = struct.unpack("<16I", block.ljust(64, b"\0"))
        for _ in range(7):
            for i in range(4):
                mix(i, 4 + i, 8 + i, 12 + i, words[2*i], words[2*i + 1])
            for i in range(4):
                mix(i, 4 + (i+1) % 4, 8 + (i+2) % 4, 12 + (i+3) % 4,
                    words[8 + 2*i], words[9 + 2*i])
            words = [words[i] for i in permutation]
        cv = [state[i] ^ state[i+8] for i in range(8)]
    return cv


def game_key(name):
    """name_hash32 for the exporter's ASCII identifiers."""
    value = 0
    for byte in name.lower().encode("ascii"):
        value = ((value + byte) * 1025) & 0xFFFFFFFF
        value ^= value >> 6
    value = (value * 9) & 0xFFFFFFFF
    return ((value ^ (value >> 11)) * 32769) & 0xFFFFFFFF


def feature_check(work, observed, required, mid):
    primary, diffuse = feature_ids(work)
    keys = dict(primary=primary, diffuse=diffuse)
    if "spoiler" in work["parts"]:
        # A splitter is baked into the body atlas. Only a solid spoiler adds links.
        prefix = f"vinylstudio_spoiler_{mid:08x}_"  # Native/pack/insert/part_colour.rs
        keys["route"], keys["paint"] = game_key(prefix + "layout"), game_key(prefix + "albedo")
    expected = tuple(keys.values())
    valid_lengths = (1, 2) if work["legacy_single"] else (len(expected),)
    if len(observed) not in valid_lengths:
        allowed = " or ".join(map(str, valid_lengths))
        issue = f"expected {allowed} feature(s), found {len(observed)}"
    elif required is not None and len(observed) != required:
        issue = f"expected {required} feature(s), found {len(observed)}"
    elif observed == (diffuse, primary):
        issue = "features reversed"
    elif observed != expected[:len(observed)]:
        issue = "feature ID mismatch"
    else:
        issue = None
    return dict(feature_count=len(observed), features=[key(k) for k in observed],
                feature_keys={name: key(value) for name, value in keys.items()},
                features_valid=issue is None), issue


def feature_counts(rows):
    return dict(cards=len(rows), single=sum(r["feature_count"] == 1 for r in rows),
                paired=sum(r["feature_count"] == 2 for r in rows),
                quadruple=sum(r["feature_count"] == 4 for r in rows),
                other=sum(r["feature_count"] not in (1, 2, 4) for r in rows),
                links=sum(r["feature_count"] for r in rows),
                matches=sum(r["features_valid"] for r in rows))


def observe(work, expected, parts, items, mods, prices, required):
    item, mid, model = expected
    product = items.item(item)
    part = mods.mod(mid, features=True)
    count = price_count(prices, item)
    occurrences = parts.count(mid)
    issues = []
    if not product:
        issues.append("item missing")
    elif product != (CATEGORY, GROUP, model, mid):
        issues.append("item class, model or MID mismatch")
    if not part:
        issues.append("mod missing")
    else:
        if (part["mid"], part["item"], part["slot"]) != (mid, item, SLOT):
            issues.append("mod MID, item or livery slot mismatch")
        if not part["shops"]:
            issues.append("no shop flags")
    features, error = feature_check(work, part["features"] if part else (), required, mid)
    if error:
        issues.append(error)
    if occurrences != 1:
        issues.append(f"MID occurs {occurrences} times in vehicle specification")
    if count == 0:
        issues.append("no price variants")
    return dict(id=work["id"], name=work["name"], token=work["token"], code=work["code"],
                item=key(item), mid=key(mid), model=f"{model:016X}",
                item_mid=key(product[3]) if product else None,
                item_model=f"{product[2]:016X}" if product else None,
                mod_item=key(part["item"]) if part else None,
                slot=key(part["slot"]) if part else None,
                shops=hex(part["shops"]) if part else None,
                **features,
                price_variants=count, occurrences=occurrences, issues=issues)


def snapshot(read, base, works, cards, vehicles, required=None):
    def roots():
        return tuple(u64(read(base + rva, 8)) for rva in (IDB, PRICES, HEAP, MODS, SPECS))

    before = roots()
    if not all(before):
        raise Unavailable("catalogs are not ready. Wait for a loaded save and retry")
    ip, pp, heap, mp, sp = map(address, before)
    items = Rows(read, ip + 0x58, 0x68)
    prices = [Rows(read, pp + n, 40) for n in (0x30, 0x48)]
    mods = Registry(read, heap, mp, 180000)
    specs = Registry(read, heap, sp, 16384)
    item, mid, model, mask = WIDE
    if (items.item(item) != (CATEGORY, GROUP, model, mid) or
            mods.mod(mid) != dict(mid=mid, slot=SLOT, item=item, shops=mask) or
            not price_count(prices, item)):
        raise Unavailable("stock Wide Stripe control or price data unavailable. Wait for a loaded save")
    reports = []
    for code in sorted({w["code"] for w in works}):
        spec, stock = vehicles[code]
        parts = specs.parts(spec)
        rows = [observe(w, cards[w["token"]], parts, items, mods, prices, required)
                for w in works if w["code"] == code]
        reports.append(dict(code=code, spec=key(spec), parts=len(parts),
                            stock=stock_summary(stock, parts, items, mods, prices),
                            feature_counts=feature_counts(rows), cards=rows))
    if roots() != before:
        raise Unavailable("catalog pointers changed during the check. Retry")
    return reports


def summarize(vehicles):
    if any(v["stock"]["errors"] for v in vehicles):
        return "inconclusive"
    if any(card["issues"] for v in vehicles for card in v["cards"]):
        return "mismatch"
    return "registered"


def check(pid, log, library, vodka=None, required=None):
    cards, vehicles = reference()
    if vodka is not None:
        vodka, library, pid = from_vodka(vodka, library)
    with Vodka(pid) as process:
        if vodka is not None and process.path.resolve() != vodka.resolve():
            raise Unavailable("session PID belongs to a different Vodka executable")
        folder = (library or process.path.parent / "mods" / "VinylStudio").absolute()
        log = log or launch_log(process.path.parent, pid, process.started)
        generation, works, skipped = load_library(folder, pid, process.started, cards, vehicles)
        header = launch_header(log, process.started)
        base = mapped(header, folder)
        identity(process.read, base)
        results = snapshot(process.read, base, works, cards, vehicles, required)
        if (generation, works, skipped) != load_library(folder, pid, process.started, cards, vehicles):
            raise Unavailable("active generation changed during the check. Retry")
    return dict(status=summarize(results), pid=pid, vodka=launcher_label(header), game=BUILD,
                generation=generation, vehicles=results, skipped_existing_slots=skipped,
                required_feature_count=required,
                feature_counts=feature_counts([row for v in results for row in v["cards"]]))


SCOPE = ("Registration only. Check the listing and preview in Customizable Liveries in the game. "
         "Purchase, repaint and persistence are unverified.")


def report(result):
    if "error" in result:
        print(f"Inconclusive: {result['error']}")
        print("Check the vodka.exe PID, launch log and native export, then retry after loading a save.")
        return
    print(f"Vodka {result['vodka']} | PID {result['pid']} | generation {result['generation']}")
    counts = result["feature_counts"]
    policy = result["required_feature_count"] or "from manifest"
    print(f"Features | required {policy} per card | {counts['matches']}/{counts['cards']} match | "
          f"{counts['single']} single, {counts['paired']} paired, {counts['quadruple']} quadruple, "
          f"{counts['other']} other | {counts['links']} links")
    for vehicle in result["vehicles"]:
        stock = vehicle["stock"]
        print(f"{vehicle['code']} | spec {vehicle['spec']} | "
              f"stock {stock['confirmed']}/{stock['expected']} confirmed, {stock['priced']} priced")
        for mid, issues in stock["errors"].items():
            print(f"  Stock MID {mid}: {', '.join(issues)}")
        for row in vehicle["cards"]:
            state = " / ".join(row["issues"]) or "links present"
            print(f"  {row['name']} [token {row['token']}] | item {row['item']} | MID {row['mid']} | {state}")
            print(f"    spec entries {row['occurrences']} | price variants {row['price_variants']} | "
                  f"shops {row['shops'] or '-'} | features ({row['feature_count']}) {', '.join(row['features']) or '-'}")
            if not row["features_valid"]:
                print("    project IDs: " + ", ".join(f"{k} {v}" for k, v in row["feature_keys"].items()))
            if row["issues"]:
                print(f"    observed item MID {row['item_mid'] or '-'} | mod item {row['mod_item'] or '-'} | "
                      f"slot {row['slot'] or '-'} | model {row['item_model'] or '-'}")
    if result["skipped_existing_slots"]:
        print(f"Skipped existing-slot replacements: {len(result['skipped_existing_slots'])}")
    print(f"{result['status'].upper()}. {SCOPE}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--pid", type=int, help="PID of the active vodka.exe game process")
    target.add_argument("--vodka", type=Path, help="exact vodka.exe or installation directory")
    parser.add_argument("--feature-count", type=int, choices=(1, 2, 4),
                        help="also require exactly this many features on every card")
    parser.add_argument("--log", type=Path, help="launch log (default: current launcher log or unique QA log)")
    parser.add_argument("--library", type=Path, help="folder containing native.txt (default mods/VinylStudio)")
    parser.add_argument("--json", action="store_true", help="print a JSON report to stdout")
    args = parser.parse_args(argv)
    try:
        result = check(args.pid, args.log, args.library, args.vodka, args.feature_count)
    except (Unavailable, OSError, ValueError, struct.error, RecursionError) as error:
        result = dict(status="inconclusive", pid=args.pid, error=str(error))
    if args.json:
        print(json.dumps(dict(**result, scope=SCOPE), ensure_ascii=True, indent=2))
    else:
        report(result)
    return {"registered": 0, "mismatch": 2, "inconclusive": 3}[result["status"]]


if __name__ == "__main__":
    sys.exit(main())
