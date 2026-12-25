"""Offline checks with synthetic metadata, logs and receipts. No process access."""
import io
import json
import re
import stat
import struct
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import check_catalog as c
import view_catalog as view


BASE = 0x140000000
CARDS, CARS = c.reference()
GEN = "f" * 32
PID = 12345
EXPECTED = (0x53843C8B, 0x1024C576)
# Card MIDs E73CA5A7 (token 1) and F5942C47 (token 45), layout then albedo.
WING_IDS = (0xAF6C64B9, 0xDCB886C6)
SECOND_WING_IDS = (0x92DA5562, 0xE13CCD60)
WING = dict(id="spoiler_02", group="spoiler", finish="Solid", color="#1A473B")
SPLITTER = dict(id="splitter_01", group="splitter", finish="Livery", color="#738251")
FOLDER = Path("mods") / "VinylStudio"
WORK = dict(id="1" * 32, name="Test", code="cometretro", token=1, mid="new", primary=False)
HEADER = (f"VODKA-BUILD-ID:v0.7.2-local;\nMod VinylStudio loaded ({FOLDER.with_suffix('.asi')}).\n"
          "build          Series X 1.0.2.1 (test)\n"
          "mapped at      0x140000000 (preferred 0x140000000)\n"
          "title          7952987A, storage test\n")


class Memory:
    def __init__(self):
        self.data = {}
        self.heap = BASE + 0x11800000
        self.cur = self.heap + 0x100
        self.calls = 0

    def write(self, p, fmt, *values):
        for i, b in enumerate(struct.pack("<" + fmt, *values)):
            self.data[p + i] = b

    def read(self, p, size):
        self.calls += 1
        return bytes(self.data[p + off] for off in range(size))

    def alloc(self, size):
        self.cur += (size + 15) & ~15
        p = self.cur - size
        self.data.update(dict.fromkeys(range(p, p + size), 0))
        return p

    def root(self, key, size):
        p = self.alloc(size)
        self.write(BASE + key, "Q", p)
        return p

    def registry(self, root, rows, ordered):
        target = self.root(root, 0x28)
        off = self.alloc(4 * len(rows))
        self.write(target + 0x14, "IQBB", len(rows), off, int(ordered), int(not ordered))
        for i, (k, meta) in enumerate(sorted(rows, reverse=not ordered)):
            r = self.alloc(0x28)
            self.write(off + 4*i, "I", r - self.heap)
            self.write(r + 0x10, "QxB6xI", meta, 1, k)
        return target

    def rows(self, p, stride, ids):
        block = self.alloc(stride * len(ids))
        self.write(p, "QH", block, len(ids))
        for i, key in enumerate(sorted(ids)):
            ptr = block + i * stride
            self.write(ptr, "I", key)
            yield key, ptr


def fixture(which="ok", ordered=True, features=EXPECTED[:1], second=None):
    m = Memory()
    m.write(BASE + c.HEAP, "Q", m.heap)
    ip = m.root(c.IDB, 0x68)
    pp = m.root(c.PRICES, 0x58)
    item, mid, model = CARDS[WORK["token"]]
    spec, stock = CARS[WORK["code"]]
    products = {k: (v, c.WIDE[2], mask) for v, (k, mask) in stock.items()}
    products[item] = (mid, model, 0x800)
    links = {item: features}
    if second is not None:
        item2, mid2, model2 = CARDS[45]
        products[item2] = (mid2, model2, 0x800)
        links[item2] = second
    if which == "bad_control":
        products[c.WIDE[0]] = (mid, 0, 0)
    all_items = set(products)
    omit = {item} if which in ("no_item", "empty") else set()
    for product, row in m.rows(ip + 0x58, 0x68, all_items - omit):
        part, model, shops = products[product]
        if product == item and which == "wrong_model":
            model = 77
        m.write(row + 0x10, "III12xQI", product, c.CATEGORY, c.GROUP, model, part)
    for product, row in m.rows(pp + 0x30, 40, all_items - links.keys()):
        m.write(row + 0x20, "H", 1)
    if which not in ("no_price", "empty"):
        for product, row in m.rows(pp + 0x48, 40, links):
            m.write(row + 0x20, "H", 2)
    rows = []
    for product, (part, model, shops) in products.items():
        if product == item and which in ("no_mod", "empty"):
            continue
        slot = 33 if product == item and which == "slot" else c.SLOT
        if product == item and which == "no_shops":
            shops = 0
        meta = m.alloc(0x48)
        m.write(meta + 8, "III", part, slot, product)
        m.write(meta + 0x40, "Q", shops)
        ids = links.get(product)
        if ids and which != "no_feature":
            feature = m.alloc(4 * len(ids))
            m.write(feature, f"{len(ids)}I", *ids)
            m.write(meta + 0x34, "IQ", len(ids), feature)
        rows.append((part, meta))
    m.registry(c.MODS, rows, ordered)
    ms = list(stock) + ([] if which in ("not_listed", "empty") else [mid])
    if second is not None:
        ms.append(mid2)
    if which == "repeat":
        ms += [mid]
    if which == "stock_missing":
        ms.remove(next(iter(stock)))
    a = m.alloc(len(ms) * 4)
    m.write(a, f"{len(ms)}I", *ms)
    meta = m.alloc(0x40)
    m.write(meta + 8, "I", spec)
    m.write(meta + 0x2C, "IQ", len(ms), a)
    m.registry(c.SPECS, [(spec, meta)], ordered)
    if which == "not_ready":
        m.write(BASE + c.SPECS, "Q", 0)
    if which == "bad_pointer":
        m.write(BASE + c.MODS, "Q", 1)
    return m


def probe(*args, required=None, **kwargs):
    works, _ = c.manifest(dict(generation=GEN, works=[WORK]), GEN, CARDS, CARS)
    return c.snapshot(fixture(*args, **kwargs).read, BASE, works, CARDS, CARS, required)


class CatalogTest(unittest.TestCase):
    def test_control(self):
        for ordered in (True, False):
            result = probe(ordered=ordered)
            self.assertEqual(c.summarize(result), "registered")
            self.assertEqual(result[0]["stock"]["confirmed"], 22)
            row = result[0]["cards"][0]
            self.assertEqual(row["mid"], "E73CA5A7")
            self.assertEqual(row["item"], "FFFFB809")
            self.assertEqual(row["features"], ["53843C8B"])
            self.assertEqual(row["price_variants"], 2)

    def test_feature_keys_match_native_rust_blake3(self):
        # Independent vectors from Native/card.rs using Rust blake3 1.8.7.
        # Includes 63, 64, 69 and 70 byte identifiers.
        for code, token, primary, diffuse in (
                ("cometretro", 1, 0x53843C8B, 0x1024C576),
                ("cometretro", 45, 0x8D029B64, 0x90B8EFBB),
                ("reclaimerclassic", 1, 0x9D909BEE, 0x8C015F9B),
                ("reclaimerclassic", 45, 0x31DB757F, 0x39DA5F90)):
            work = dict(WORK, code=code, token=token, name="Renamed")
            with self.subTest(code=code, token=token):
                self.assertEqual(c.feature_ids(work), (primary, diffuse))

    def test_feature_modes_and_counts(self):
        for size in (1, 2):
            for required in (None, 1, 2):
                with self.subTest(size=size, required=required):
                    vehicle = probe(features=EXPECTED[:size], required=required)[0]
                    card = vehicle["cards"][0]
                    match = required in (None, size)
                    self.assertEqual(card["feature_count"], size)
                    self.assertEqual(card["features_valid"], match)
                    self.assertEqual(card["feature_keys"], dict(primary="53843C8B", diffuse="1024C576"))
                    self.assertEqual(c.summarize([vehicle]), "registered" if match else "mismatch")
                    self.assertEqual(vehicle["feature_counts"]["matches"], int(match))
        rows = [probe(features=ids)[0]["cards"][0] for ids in (EXPECTED[:1], EXPECTED, ())]
        self.assertEqual(c.feature_counts(rows), dict(cards=3, single=1, paired=1, quadruple=0,
                                                     other=1, links=3, matches=2))

    def test_native_mixed_features(self):
        second = dict(WORK, token=45, id="2" * 32, parts=[WING])
        doc = dict(generation=GEN, nativeVersion=1, works=[WORK, second])
        works, _ = c.manifest(doc, GEN, CARDS, CARS)
        pair = c.feature_ids(second)
        valid = pair + SECOND_WING_IDS

        def mixed(first=EXPECTED, wing=valid, required=None):
            mem = fixture(features=first, second=wing)
            return c.snapshot(mem.read, BASE, works, CARDS, CARS, required)

        result = mixed()
        self.assertEqual(c.summarize(result), "registered")
        self.assertEqual(result[0]["feature_counts"], dict(cards=2, single=0, paired=1, quadruple=1,
                                                          other=0, links=6, matches=2))
        row = result[0]["cards"][1]
        self.assertEqual(row["feature_keys"]["route"], "92DA5562")
        self.assertEqual(row["feature_keys"]["paint"], "E13CCD60")
        for bad in ((), pair[:1], pair, valid[:3], valid + (1,), pair + WING_IDS, pair + (1, 2),
                    pair + SECOND_WING_IDS[::-1], valid[:3] + valid[2:3], valid[::-1]):
            with self.subTest(wing=bad):
                result = mixed(wing=bad)
                self.assertEqual(c.summarize(result), "mismatch")
                self.assertEqual(result[0]["feature_counts"]["matches"], 1)
        for bad in (EXPECTED[:1], EXPECTED + WING_IDS):
            self.assertEqual(c.summarize(mixed(first=bad)), "mismatch")
        for required in (1, 2, 4):
            self.assertEqual(c.summarize(mixed(required=required)), "mismatch")
        # A forced count cannot downgrade a missing route or a missing diffuse link.
        self.assertEqual(c.summarize(mixed(wing=pair, required=2)), "mismatch")
        self.assertEqual(c.summarize(mixed(EXPECTED[:1], pair[:1], required=1)), "mismatch")

    def test_coating_and_atlas_links(self):
        for finish in ("Solid", "Livery"):
            for parts in ([dict(SPLITTER, finish=finish)], [WING, dict(SPLITTER, finish=finish)]):
                work = dict(WORK, code="dominator7", parts=parts)
                doc = dict(generation=GEN, nativeVersion=1, works=[work])
                parsed = c.manifest(doc, GEN, CARDS, CARS)[0][0]
                pair = c.feature_ids(work)
                for ids in (pair, pair + WING_IDS):
                    row, _ = c.feature_check(parsed, ids, len(ids), CARDS[1][1])
                    self.assertEqual(row["features_valid"], (WING in parts) == (len(ids) == 4))

    def test_invalid_coating_metadata(self):
        for parts in (None, {}, [None], [WING, WING], [SPLITTER], [dict(WING, finish="Livery")],
                      [dict(WING, group=[])], [dict(WING, id="splitter_01")],
                      [dict(WING, group="unknown")], [dict(WING, color=None)]):
            with self.subTest(parts=parts), self.assertRaises(c.Unavailable):
                doc = dict(generation=GEN, nativeVersion=1, works=[dict(WORK, parts=parts)])
                c.manifest(doc, GEN, CARDS, CARS)

    def test_feature_report_for_missing_material(self):
        # Part metadata alone is sufficient to require four IDs, even without a version.
        doc = dict(generation=GEN, works=[dict(WORK, parts=[WING])])
        works, _ = c.manifest(doc, GEN, CARDS, CARS)
        vehicles = c.snapshot(fixture(features=EXPECTED).read, BASE, works, CARDS, CARS)
        result = dict(status=c.summarize(vehicles), pid=PID, vodka=c.launcher_label(HEADER), generation=GEN,
                      vehicles=vehicles, skipped_existing_slots=[], required_feature_count=4,
                      feature_counts=vehicles[0]["feature_counts"])
        with patch.object(c, "check", return_value=result) as check, redirect_stdout(io.StringIO()) as out:
            self.assertEqual(c.main(["--pid", str(PID), "--feature-count", "4"]), 2)
        self.assertEqual(check.call_args.args[-1], 4)
        self.assertIn("route AF6C64B9, paint DCB886C6", out.getvalue())

    def test_reversed_wrong_and_extra_features(self):
        first, second = EXPECTED
        for ids in ((), (0,), (second,), (first + 1,), (second, first), (first, first),
                    (first, second + 1), (first, second, first)):
            with self.subTest(features=ids):
                result = probe(features=ids)
                self.assertEqual(c.summarize(result), "mismatch")
                self.assertFalse(result[0]["cards"][0]["features_valid"])
        with self.assertRaises(c.Unavailable):
            probe(features=(first,) * 33)

    def test_registration_faults(self):
        for fault in ("no_item", "no_mod", "empty", "no_shops", "slot", "wrong_model",
                      "no_price", "not_listed", "repeat", "no_feature"):
            with self.subTest(fault=fault):
                self.assertEqual(c.summarize(probe(fault)), "mismatch")

    def test_incomplete_stock_is_not_a_pass(self):
        self.assertEqual(c.summarize(probe("stock_missing")), "inconclusive")

    def test_guardrails(self):
        for fault in ("bad_control", "not_ready", "bad_pointer"):
            with self.subTest(fault=fault), self.assertRaises(c.Unavailable):
                probe(fault)
        with self.assertRaises(c.Unavailable):
            c.identity(lambda addr, size: bytes(size), BASE)

    def test_manifest(self):
        doc = dict(generation=GEN, nativeVersion=1,
                   works=[dict(WORK, token=45, id="2" * 32), WORK])
        works, skipped = c.manifest(doc, GEN, CARDS, CARS)
        self.assertEqual([w["token"] for w in works], [45, 1])
        self.assertEqual(skipped, [])
        legacy = dict(WORK, token=None, mid="a1234567", id="2" * 32)
        mixed = dict(generation=GEN, works=[WORK, legacy])
        self.assertEqual(c.manifest(mixed, GEN, CARDS, CARS)[1], [legacy["id"]])
        for bad in (dict(works=[WORK, legacy]), dict(works=[WORK, {}]), dict(nativeVersion=2), dict(works=[WORK, WORK]), dict(generation="abc"),
                    dict(works=[dict(WORK, code="unknown")]), dict(works=[dict(WORK, token=True)]),
                    dict(works=[dict(WORK, token=46)]), dict(works=[dict(WORK, primary=True)]),
                    dict(works=[dict(WORK, mid="old", token=None)])):
            with self.subTest(bad=bad), self.assertRaises(c.Unavailable):
                c.manifest(dict(doc, **bad), GEN, CARDS, CARS)

    def test_log(self):
        self.assertEqual(c.mapped(HEADER, FOLDER), BASE)
        self.assertEqual(c.mapped(HEADER, Path("elsewhere") / ".." / FOLDER), BASE)
        for tag in ("v0.7.21", "da4549a76632-20261219050901", "v0.8.1"):
            header = HEADER.replace("v0.7.2-local", tag)
            self.assertEqual(c.mapped(header, FOLDER), BASE)
            self.assertEqual(c.launcher_label(header), tag)
        unstamped = HEADER.replace("VODKA-BUILD-ID:v0.7.2-local;", "[launcher] Play • vodka.exe")
        self.assertEqual(c.mapped(unstamped, FOLDER), BASE)
        self.assertEqual(c.launcher_label(unstamped), "native")
        for bad in (HEADER.replace("1.0.2.1", "1.0.2.2"),
                    HEADER.replace("7952987A", "71529871"), HEADER.replace("mods", "wrong"),
                    HEADER.replace("0x140000000", "0")):
            with self.subTest(bad=bad), self.assertRaises(c.Unavailable):
                c.mapped(bad, FOLDER)
        # A fresh boot which has not mapped yet must not inherit the previous mapping.
        boots = (HEADER + "VODKA-BUILD-ID:v0.7.2;\n" + " " * 540000).encode("utf-16-le")
        with patch.object(Path, "stat", return_value=SimpleNamespace(st_mtime=20, st_mode=stat.S_IFREG)), \
                patch.object(Path, "open", return_value=io.BytesIO(boots)):
            with self.assertRaises(c.Unavailable):
                c.mapped(c.launch_header(Path("launch.log"), 10), FOLDER)

    def test_exit_codes(self):
        for status, expected in (("registered", 0), ("mismatch", 2), ("inconclusive", 3)):
            with patch.object(c, "check", return_value={"status": status}), redirect_stdout(io.StringIO()) as out:
                self.assertEqual(c.main(["--pid", str(PID), "--json"]), expected)
                self.assertEqual(json.loads(out.getvalue())["status"], status)


class InstallationTest(unittest.TestCase):
    def test_pid_from_exact_path(self):
        folder = Path("My Vodka").absolute()
        executable = folder / "vodka.exe"
        native = folder / "mods" / "VinylStudio"
        metadata = SimpleNamespace(st_mode=stat.S_IFREG)
        with patch.object(Path, "is_dir", lambda p: p == folder), \
                patch.object(c, "regular", return_value=metadata), patch.object(c, "small") as receipt:
            receipt.return_value = f"VinylStudio.asi | Vodka 0.7.2 | pid {PID}\nReady {GEN}"
            for target in (folder, executable):
                self.assertEqual(c.from_vodka(target, None), (executable, native, PID))
            receipt.assert_called_with(native / "native-session.log", 16384, prefix=True)
            with self.assertRaises(c.Unavailable):
                c.from_vodka(folder / "other.exe", None)
            for bad in ("", "Vodka 0.7.2 | pid 1010", "VinylStudio.asi | Vodka 0.7.2 | pid 0",
                        "VinylStudio.asi | Vodka 0.7.3 | pid 12345"):
                receipt.return_value = bad
                with self.assertRaises(c.Unavailable):
                    c.from_vodka(folder, None)

    def test_wrong_installation_stops_before_read(self):
        exe = Path("first") / "vodka.exe"
        with patch.object(c, "from_vodka", return_value=(exe, FOLDER, PID)), \
                patch.object(c, "Vodka") as target:
            proc = target.return_value.__enter__.return_value
            proc.path = Path("second") / "vodka.exe"
            with self.assertRaises(c.Unavailable):
                c.check(None, None, None, exe)
            target.assert_called_once_with(PID)
            proc.read.assert_not_called()

    def test_session_logs(self):
        root = Path("local")
        standard = root / "logs" / "launcher.log"
        sessions = root / "Sessions"
        logs = sessions / "first" / "logs"
        status = logs / "first.status"
        another = logs / "second.status"
        stamp = SimpleNamespace(st_mtime=20, st_mode=stat.S_IFDIR)
        entries = {status: f"vodka.exe PID {PID}", another: "vodka.exe PID 1000"}
        files = {path.with_suffix(".log") for path in entries}
        with patch.object(Path, "is_file", lambda p: p in files), \
                patch.object(Path, "is_dir", lambda p: p in (sessions, logs)), \
                patch.object(Path, "iterdir", lambda p: iter([logs.parent])), \
                patch.object(Path, "glob", lambda *args: iter(entries)), \
                patch.object(Path, "stat", return_value=stamp), \
                patch.object(c, "regular", return_value=stamp), \
                patch.object(c, "small", side_effect=lambda p, *a, **kw: entries[p]):
            self.assertEqual(c.launch_log(root, PID, 15), status.with_suffix(".log"))
            with self.assertRaises(c.Unavailable):
                c.launch_log(root, PID, 25)
            entries[another] = entries[status]
            with self.assertRaises(c.Unavailable):
                c.launch_log(root, PID, 15)
            entries[another] += "\nVodka exit 0"
            self.assertEqual(c.launch_log(root, PID, 15), status.with_suffix(".log"))
            files.add(standard)
            self.assertEqual(c.launch_log(root, PID, 15), standard)


class NativeLibraryTest(unittest.TestCase):
    def setUp(self):
        self.dir = FOLDER / "sets" / GEN
        receipt = ["VINYL2", GEN] + ["-"] * 8
        self.files = {
            FOLDER / "native.txt": GEN.encode(),
            FOLDER / "native-session.log": f"VinylStudio.asi | native | pid {PID}\nReady {GEN}\n".encode(),
            self.dir / "manifest.json": json.dumps(dict(generation=GEN, works=[WORK])).encode()
        }
        for kind, field, name in [(0, 2, "shop"), (2, 3, "paint"), (3, 8, "story"), (4, 9, "text")]:
            trailer = bytes([kind]) * 32
            self.files[self.dir / (name + ".smr")] = struct.pack("<8sII", b"COMETv1\0", kind, 2) + bytes(64) + trailer
            receipt[field] = trailer.hex()
        self.files[self.dir / "ready"] = "\r\n".join(receipt).encode()

    def load(self, pid=PID, started=1):
        def lstat(path):
            if path in (FOLDER, self.dir, self.dir.parent):
                return SimpleNamespace(st_mode=stat.S_IFDIR)
            return SimpleNamespace(st_mode=stat.S_IFREG, st_size=len(self.files[path]), st_mtime=10)

        def open_file(path, mode):
            self.assertEqual(mode, "rb")
            return io.BytesIO(self.files[path])

        with patch.object(Path, "lstat", lstat), patch.object(Path, "exists", lambda p: p in self.files), \
                patch.object(Path, "open", open_file):
            return c.load_library(FOLDER, pid, started, CARDS, CARS)

    def test_session(self):
        self.assertEqual(self.load()[0], GEN)
        with self.assertRaises(c.Unavailable):
            self.load(pid=PID + 1)
        with self.assertRaises(c.Unavailable):
            self.load(started=20)
        self.files[FOLDER / "native-session.log"] = self.files[FOLDER / "native-session.log"].replace(b"Ready", b"Skip")
        with self.assertRaises(c.Unavailable):
            self.load()

    def test_receipt(self):
        self.files[self.dir / "story.smr"] += b"\xff"
        with self.assertRaises(c.Unavailable):
            self.load()

    def test_disabled_or_malformed(self):
        for name, value in [("native.txt", b"off"), ("native.txt", b"../other"), ("native.txt", b"1" * 128),
                            ("disabled", b""), ("active.txt", b"legacy")]:
            with self.subTest(name=name), patch.dict(self.files, {FOLDER / name: value}), self.assertRaises(c.Unavailable):
                self.load()


class ViewerTest(unittest.TestCase):
    def setUp(self):
        self.payload = dict(generation=GEN, vehicles=[dict(stock=dict(errors={}), cards=[
            dict(id=WORK["id"], issues=[])])])

    def test_idle_only_lists_export(self):
        with patch.object(c, "read_export", return_value=(GEN, [WORK], [])), \
                patch.object(c, "check", side_effect=c.Unavailable("No process")):
            works, report, error = view.inspect_installation(Path("Vodka"))
        self.assertEqual((works, report, error), ([WORK], None, "No process"))
        self.assertEqual(list(view.rows_for(works, report, True)), [(("Test", "cometretro", "На диске"), "idle")])

    def test_no_stale_success(self):
        with patch.object(c, "read_export", return_value=(GEN, [WORK], [])), \
                patch.object(c, "check", return_value=dict(self.payload, generation="e" * 32)) as probe:
            works, report, error = view.inspect_installation(Path("Vodka"))
        self.assertIsNone(probe.call_args.kwargs.get("required"))
        self.assertIsNone(report)
        self.assertTrue(error)

    def test_no_unverified_names(self):
        with patch.object(c, "read_export", side_effect=c.Unavailable("invalid receipt")), \
                patch.object(c, "check") as probe:
            self.assertEqual(view.inspect_installation(Path("Vodka")), ([], None, "invalid receipt"))
        probe.assert_not_called()

    def test_mark_only_confirmed_cards(self):
        def tag():
            return next(view.rows_for([WORK], self.payload, False))[1]
        vehicle = self.payload["vehicles"][0]
        self.assertEqual(tag(), "ok")
        vehicle["stock"]["errors"]["old"] = ["missing"]
        self.assertEqual(tag(), "issue")
        vehicle["stock"]["errors"].clear()
        vehicle["cards"][0]["issues"] = ["feature mismatch"]
        self.assertEqual(tag(), "issue")
        vehicle["cards"].clear()
        self.assertEqual(tag(), "issue")


class ReferenceTest(unittest.TestCase):
    def test_reference_matches_native_sources(self):
        native = Path(__file__).resolve().parents[2] / "Native"
        if not (native / "card.rs").exists():
            self.skipTest("portable copy without Native sources")
        src = (native / "card.rs").read_text("utf-8").split("const SUFFIXES:")[1]
        suffixes = re.findall(r"0x([a-f0-9]{8})", src.split("=")[1].split(";")[0])
        names = ["VINYLSTUDIO_" + s for s in suffixes]
        self.assertEqual([(a, b) for a, b, _ in CARDS],
                         [(c.game_key("VEHICLEMOD_" + n), c.game_key(n)) for n in names])
        vehicles = json.loads((native / "vehicles.json").read_text("utf-8"))
        self.assertEqual(len(vehicles), len(CARS))
        for vehicle in vehicles:
            spec, stock = CARS[vehicle["code"]]
            self.assertEqual({int(s["spec"], 16) for s in vehicle["slots"]}, {spec})
            self.assertEqual(stock, {int(s["mid"], 16): (int(s["item"], 16), s["mask"])
                                     for s in vehicle["slots"]})


if __name__ == "__main__":
    unittest.main()
