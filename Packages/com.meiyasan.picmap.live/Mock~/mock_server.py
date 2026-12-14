#!/usr/bin/env python3
"""Picmap Live mock: the producer AND a small Redis, in one process - nothing to install.

It fills every key of LIVE_PROMPT.md's Redis layout (version 1) at real rates with made-up detector data,
and serves them over RESP2 (the Redis protocol: XREAD BLOCK, XRANGE, XREVRANGE, XADD, HGETALL, GET, SET,
AUTH, PING) on one port, so the display is built and checked without weber and without a Redis of its own.
It also does what weber agreed in FROM_WEBER_2026-10-18.md and what is still planned there: cluster names
and renames, index:<stream> sorted sets, map_version, and (planned on weber) bands and refits. --plain leaves
out the planned ones.

    python3 mock_server.py                              # glitches_ssl / umap3, H1 and L1, port 6380
    python3 mock_server.py --ifos H1,L1,V1,K1 --rate 20 --password secret --proprietary
    python3 mock_server.py --refit-after 30 --auto-refit     # a refit every 30 new glitches

redis-cli works against it too (redis-cli -p 6380 XLEN triggers), when one is around.
"""
import argparse
import asyncio
import bisect
import collections
import json
import math
import os
import random
import struct
import sys
import time
import zlib

ROWS, COLS, F_LO, F_HI = 256, 128, 1.0, 8192.0
S_FLOOR, S_SAT = 3.0, 100000.0
VIEWS = ["0.5", "1", "2", "4"]
STREAM_LEN, TRIGGERS_LEN, PNG_TTL = 600, 100_000, 86400


# ---- pictures ------------------------------------------------------------------------------------------

def png(w, h, rgb):
    """A PNG of w x h RGB pixels (bytes, row-major, top row first)."""
    raw = b"".join(b"\x00" + bytes(rgb[y * w * 3:(y + 1) * w * 3]) for y in range(h))

    def chunk(kind, data):
        c = kind + data
        return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))


def read_png(data):
    """An 8-bit RGB or RGBA PNG (not interlaced) as (width, height, RGB bytes, top row first)."""
    w = h = kind = 0
    idat = bytearray()
    at = 8
    while at < len(data):
        n = struct.unpack(">I", data[at:at + 4])[0]
        tag, body = data[at + 4:at + 8], data[at + 8:at + 8 + n]
        if tag == b"IHDR":
            w, h, depth, kind = struct.unpack(">IIBB", body[:10])
            if depth != 8 or kind not in (2, 6):
                raise ValueError("only 8-bit RGB / RGBA PNG")
        elif tag == b"IDAT":
            idat += body
        at += 12 + n
    bpp = 3 if kind == 2 else 4
    raw = zlib.decompress(bytes(idat))
    stride = w * bpp
    out = bytearray(h * stride)
    prev = bytearray(stride)
    for y in range(h):
        f = raw[y * (stride + 1)]
        line = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        for i in range(stride):
            a = line[i - bpp] if i >= bpp else 0
            b = prev[i]
            c = prev[i - bpp] if i >= bpp else 0
            if f == 1: line[i] = (line[i] + a) & 255
            elif f == 2: line[i] = (line[i] + b) & 255
            elif f == 3: line[i] = (line[i] + (a + b) // 2) & 255
            elif f == 4:
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        out[y * stride:(y + 1) * stride] = line
        prev = line
    if bpp == 4:
        out = bytearray(b for k in range(w * h) for b in out[k * 4:k * 4 + 3])
    return w, h, out


def row_of(f, rows=ROWS):
    """The row of frequency f on the log axis, row 0 = F_HI."""
    f = min(max(f, F_LO), F_HI)
    return (rows - 1) * math.log(F_HI / f) / math.log(F_HI / F_LO)


SHAPES = {"blip": 0, "line": 1, "arch": 2, "chirp": 1}      # the colour plane each one lives in: R, G, B


def chirp_f(g, t):
    """The frequency of an injected inspiral at time t: rising as (time to merger)^(-3/8), from f[0] at its start
    to f[1] at its end (the merger)."""
    t0, t1 = g["t"]
    u = min(1.0, max(0.0, (t - t0) / (t1 - t0)))
    k = 1.0 - (g["f"][0] / g["f"][1]) ** (8.0 / 3.0)
    return g["f"][0] * max(1e-6, 1.0 - u * k) ** (-3.0 / 8.0)


def shape_of(name):
    n = name.lower()
    if any(k in n for k in ("scatter", "low_freq", "low frequency", "arch", "wandering")):
        return "arch"
    if any(k in n for k in ("line", "whistle", "violin", "harmonic", "ripple", "power", "air_comp", "air comp")):
        return "line"
    return "blip"


def draw_glitch(pix, w, h, g, t_from, t_to, strength=1.0):
    """The glitch g drawn into an RGB picture covering t_from..t_to (s, GPS) and the whole band."""
    plane = SHAPES[g["shape"]]
    span = t_to - t_from

    def put(x, y, v, p=plane):
        if 0 <= x < w and 0 <= y < h:
            k = (y * w + x) * 3 + p
            pix[k] = max(pix[k], min(255, int(v * strength)))
    x_of = lambda t: int((t - t_from) / span * w)
    y_of = lambda f: int(row_of(f, h))
    if g["shape"] == "blip":
        x0 = x_of(g["gps"])
        half = max(1, int(g["dur"] / span * w / 2))
        for y in range(y_of(g["f"][1]), y_of(g["f"][0]) + 1):
            for x in range(x0 - half, x0 + half + 1):
                put(x, y, 230 - 60 * abs(x - x0) / (half + 1))
                put(x, y, 90, (plane + 1) % 3)
    elif g["shape"] == "line":
        y0 = y_of(math.sqrt(g["f"][0] * g["f"][1]))
        for x in range(x_of(g["t"][0]), x_of(g["t"][1]) + 1):
            for dy in (-1, 0, 1):
                put(x, y0 + dy, 210 - 70 * abs(dy))
    elif g["shape"] == "chirp":
        # an inspiral: one rising track, in all three planes (white), brighter toward the merger
        t0, t1 = g["t"]
        steps = max(16, 4 * (x_of(t1) - x_of(t0)))
        for s in range(steps + 1):
            u = s / steps
            x, y = x_of(t0 + u * (t1 - t0)), y_of(chirp_f(g, t0 + u * (t1 - t0)))
            for dy in (-1, 0, 1):
                for p in range(3):
                    put(x, y + dy, (120 + 120 * u) - 40 * abs(dy), p)
    else:
        t0, t1 = g["t"]
        steps = max(8, x_of(t1) - x_of(t0))
        for s in range(steps + 1):
            u = s / steps
            f = g["f"][0] * (g["f"][1] / g["f"][0]) ** math.sin(math.pi * u)
            x, y = x_of(t0 + u * (t1 - t0)), y_of(f)
            for dy in (-2, -1, 0, 1, 2):
                put(x, y + dy, 200 - 40 * abs(dy))


def spread(values, per, n):
    """`per` values a sample (3 planes, or 3 channels' (min, max) pairs taken as 3 groups) spread over n: each new
    one between the two old ones nearest its place, so the first and the last stay what they were."""
    if n == 3:
        return values
    group = per // 3
    out = type(values)() if isinstance(values, bytearray) else []
    places = [(2.0 * j / max(1, n - 1)) for j in range(n)]
    for i in range(0, len(values), per):
        for u in places:
            k = min(1, int(u))
            f = u - k
            for q in range(group):
                a, b = values[i + k * group + q], values[i + (k + 1) * group + q]
                v = a + (b - a) * f
                out.append(int(v) if isinstance(values, bytearray) else v)
    return out


def channel_names(n):
    if n == 3:
        return ["R β=3", "G β=30", "B β=300"], ["β=3", "β=30", "β=300"]
    qs = ["Q %g" % round(10 ** (2.5 * j / max(1, n - 1)), 2) for j in range(n)]
    return qs, qs


def noise_tile(w, h, seed):
    """Noise as the significance planes look on Gaussian noise: mostly below 20, now and then a speck."""
    rnd = random.Random(repr(seed))
    table = bytes(int(25 * (b / 255.0) ** 4) for b in range(256))
    return bytearray(rnd.randbytes(w * h * 3).translate(table))


def viridis():
    stops = [(68, 1, 84), (59, 82, 139), (33, 145, 140), (94, 201, 98), (253, 231, 37)]
    lut = []
    for i in range(256):
        u = i / 255 * 4
        k = min(3, int(u))
        f = u - k
        lut.append(bytes(int(stops[k][c] + (stops[k + 1][c] - stops[k][c]) * f) for c in range(3)))
    return lut


VIRIDIS = viridis()
QLEVEL = bytes(int(255 * min(1.0, max(0.0, (v - 8) / 170)) ** 0.6) for v in range(256))


def qscan(tile):
    """A made-up Q-transform of a second: the wavelet tile's strongest plane, in viridis (the C# server smooths it too)."""
    out = bytearray(COLS * ROWS * 3)
    for i in range(COLS * ROWS):
        out[3 * i:3 * i + 3] = VIRIDIS[QLEVEL[max(tile[3 * i], tile[3 * i + 1], tile[3 * i + 2])]]
    return png(COLS, ROWS, out)


# ---- the reference map -----------------------------------------------------------------------------------

class Reference:
    """The Picmap dataset the triggers are placed on: its map file, its cluster names, its item names."""

    def __init__(self, data, dataset, map_name, field):
        folder = os.path.join(data, dataset)
        self.dataset = json.load(open(os.path.join(folder, "dataset.json")))
        self.collection = dataset
        maps = {m["name"]: m for m in self.dataset["maps"]}
        if map_name not in maps:
            sys.exit("no map %r in %s (it has %s)" % (map_name, dataset, ", ".join(maps)))
        self.map = map_name
        raw = open(os.path.join(folder, maps[map_name]["file"]), "rb").read()
        v = struct.unpack("<%df" % (len(raw) // 4), raw)
        self.xyz = [(v[3 * i], v[3 * i + 1], v[3 * i + 2]) for i in range(len(v) // 3)]
        fields = {f["name"]: f for f in self.dataset["fields"]}
        if field not in fields or fields[field]["type"] != "category":
            sys.exit("no category field %r in %s (it has %s)" % (field, dataset, ", ".join(k for k, f in fields.items() if f["type"] == "category")))
        self.field = field
        self.classes = list(fields[field]["categories"])
        raw = open(os.path.join(folder, fields[field]["file"]), "rb").read()
        self.code = struct.unpack("<%di" % (len(raw) // 4), raw)
        # each glitch's cluster, as its number (the field holds them as text), and each cluster's name
        self.cluster = None
        self.cluster_names = {}
        if "cluster" in fields and fields["cluster"]["type"] == "category":
            raw = open(os.path.join(folder, fields["cluster"]["file"]), "rb").read()
            codes = struct.unpack("<%di" % (len(raw) // 4), raw)
            cats = fields["cluster"]["categories"]
            self.cluster = [int(cats[c]) if 0 <= c < len(cats) and cats[c].lstrip("-").isdigit() else -1 for c in codes]
            for i, cid in enumerate(self.cluster):
                if cid >= 0 and cid not in self.cluster_names:
                    nm = self.classes[self.code[i]] if self.code[i] >= 0 else ""
                    self.cluster_names[cid] = "" if nm in ("(unnamed)", "(none)") else nm
        if self.cluster is None:
            # no clusters in the collection: its classes stand for them, each under its own name
            self.cluster_names = {i: ("" if nm in ("(unnamed)", "(none)") else nm) for i, nm in enumerate(self.classes)}
        self.num = {}
        # (the band's ends under either of the names collections give them)
        for name, names in (("duration", ("duration",)), ("f_low", ("f_low", "f_lo")), ("f_high", ("f_high", "f_hi")), ("S", ("S",))):
            for known in names:
                if known in fields and fields[known]["type"] == "number":
                    raw = open(os.path.join(folder, fields[known]["file"]), "rb").read()
                    self.num[name] = struct.unpack("<%df" % (len(raw) // 4), raw)
                    break
        # each glitch's principal components (the collection's basis, n_pcs float32 each), under either name
        self.npcs = int(self.dataset.get("n_pcs") or 50)
        self.pcs = None
        for pcs_name in ("pcs.bytes", "features_pcs50.bytes"):
            pcs_file = os.path.join(folder, pcs_name)
            if os.path.exists(pcs_file):
                self.pcs = open(pcs_file, "rb").read()
                break
        ids_file = os.path.join(folder, "ids.json")
        self.ids = json.load(open(ids_file)) if os.path.exists(ids_file) else [str(i) for i in range(len(self.xyz))]
        self.index = {name: i for i, name in enumerate(self.ids)}
        self.of_class = collections.defaultdict(list)
        for i, c in enumerate(self.code):
            if c >= 0:
                self.of_class[c].append(i)
        self.lo = [min(p[k] for p in self.xyz) for k in range(3)]
        self.hi = [max(p[k] for p in self.xyz) for k in range(3)]

    def nearest(self, p, k=10):
        d = sorted(range(len(self.xyz)), key=lambda i: (self.xyz[i][0] - p[0]) ** 2 + (self.xyz[i][1] - p[1]) ** 2 + (self.xyz[i][2] - p[2]) ** 2)
        return [self.ids[i] for i in d[:k]]

    def pcs_of(self, i):
        """The components of reference glitch i ("" when the collection has none: never zeros, which would be a place)."""
        w = 4 * self.npcs
        return self.pcs[i * w:(i + 1) * w] if self.pcs else b""


# ---- a small Redis -------------------------------------------------------------------------------------

class MiniRedis:
    """Hashes, strings with expiry, streams; XREAD BLOCK waits on a condition. Ids are '<ms>-<seq>'."""

    def __init__(self, password=None):
        self.password = password
        self.kv, self.hashes, self.streams, self.zsets = {}, {}, {}, {}
        self.last_ms, self.last_seq = 0, 0
        self.cond = None                              # made inside the event loop
        self.monitors = set()                         # clients that asked MONITOR: each command is told to them, as Redis does

    def next_id(self):
        ms = int(time.time() * 1000)
        if ms <= self.last_ms:
            ms, self.last_seq = self.last_ms, self.last_seq + 1
        else:
            self.last_ms, self.last_seq = ms, 0
        return "%d-%d" % (ms, self.last_seq)

    @staticmethod
    def id_key(s):
        if s in ("-", "+"):
            return (-1, -1) if s == "-" else (1 << 62, 1 << 62)
        a, _, b = s.partition("-")
        return (int(a), int(b) if b else 0)

    async def xadd(self, stream, fields, maxlen=None):
        sid = self.next_id()
        l = self.streams.setdefault(stream, [])
        l.append((sid, fields))
        if maxlen and len(l) > maxlen + 100:
            del l[:len(l) - maxlen]
        async with self.cond:
            self.cond.notify_all()
        return sid

    def set(self, key, value, ex=None):
        self.kv[key] = (value, time.time() + ex if ex else None)

    def get(self, key):
        v = self.kv.get(key)
        if v is None:
            return None
        if v[1] and time.time() > v[1]:
            del self.kv[key]
            return None
        return v[0]

    def zadd(self, key, score, member):
        z = self.zsets.setdefault(key, [])
        bisect.insort(z, (float(score), member))

    def zrange_by_score(self, key, lo, hi):
        z = self.zsets.get(key, [])
        return [m for sc, m in z[bisect.bisect_left(z, (lo, "")):] if sc <= hi]

    def ztrim_below(self, key, lo):
        z = self.zsets.get(key, [])
        del z[:bisect.bisect_left(z, (lo, ""))]

    def xrange(self, stream, lo, hi, count=None, reverse=False):
        l = self.streams.get(stream, [])
        lo_open, hi_open = lo.startswith("("), hi.startswith("(")          # "(id": that id left out (Redis 6.2)
        a, b = self.id_key(lo.lstrip("(")), self.id_key(hi.lstrip("("))
        out = [e for e in l if (a < self.id_key(e[0]) if lo_open else a <= self.id_key(e[0])) and (self.id_key(e[0]) < b if hi_open else self.id_key(e[0]) <= b)]
        if reverse:
            out.reverse()
        return out[:count] if count else out

    def after(self, stream, last):
        l = self.streams.get(stream, [])
        k = self.id_key(last)
        return [e for e in l if self.id_key(e[0]) > k]

    # ---- RESP2 ----
    @staticmethod
    def enc(v):
        if v is None:
            return b"$-1\r\n"
        if isinstance(v, bool):
            return b":%d\r\n" % int(v)
        if isinstance(v, int):
            return b":%d\r\n" % v
        if isinstance(v, str):
            return b"+" + v.encode() + b"\r\n"
        if isinstance(v, (bytes, bytearray)):
            return b"$%d\r\n" % len(v) + bytes(v) + b"\r\n"
        if isinstance(v, Exception):
            return b"-ERR " + str(v).encode() + b"\r\n"
        if isinstance(v, (list, tuple)):
            return b"*%d\r\n" % len(v) + b"".join(MiniRedis.enc(x) for x in v)
        return MiniRedis.enc(str(v).encode())

    @staticmethod
    def entry(e):
        sid, fields = e
        flat = []
        for k, v in fields.items():
            flat += [k.encode() if isinstance(k, str) else k, v if isinstance(v, (bytes, bytearray)) else str(v).encode()]
        return [sid.encode(), flat]

    async def read_command(self, reader):
        line = await reader.readline()
        if not line:
            return None
        if line[:1] != b"*":                                  # an inline command (redis-cli's PING)
            return [p for p in line.strip().split(b" ") if p]
        n = int(line[1:].strip())
        args = []
        for _ in range(n):
            head = await reader.readline()
            size = int(head[1:].strip())
            args.append((await reader.readexactly(size + 2))[:-2])
        return args

    @staticmethod
    def quoted(arg):
        """An argument as Redis's MONITOR shows it: in quotes, \\ and \" escaped, the rest of the bytes outside
        printable ASCII as \\n, \\r, \\t or \\xHH."""
        out = []
        for c in arg:
            ch = chr(c)
            if ch in '"\\':
                out.append("\\" + ch)
            elif ch == "\n":
                out.append("\\n")
            elif ch == "\r":
                out.append("\\r")
            elif ch == "\t":
                out.append("\\t")
            elif 32 <= c < 127:
                out.append(ch)
            else:
                out.append("\\x%02x" % c)
        return '"' + "".join(out) + '"'

    def tell_monitors(self, writer, args):
        if not self.monitors:
            return
        peer = writer.get_extra_info("peername") or ("?", 0)
        shown = [args[0]] + ([b"(redacted)"] * (len(args) - 1) if args[0].upper() == b"AUTH" else args[1:])
        line = ("+%.6f [0 %s:%s] " % (time.time(), peer[0], peer[1]) + " ".join(self.quoted(x) for x in shown) + "\r\n").encode()
        for m in list(self.monitors):
            try:
                m.write(line)
            except Exception:
                self.monitors.discard(m)

    async def serve(self, reader, writer):
        authed = self.password is None
        try:
            while True:
                args = await self.read_command(reader)
                if args is None:
                    break
                cmd = args[0].decode().upper()
                a = [x.decode(errors="replace") for x in args[1:]]
                if writer not in self.monitors and cmd != "MONITOR":
                    self.tell_monitors(writer, args)
                if cmd == "AUTH":
                    ok = self.password is not None and a[-1] == self.password
                    authed = authed or ok
                    reply = "OK" if ok or self.password is None else Exception("WRONGPASS invalid password")
                elif not authed:
                    reply = Exception("NOAUTH Authentication required.")
                elif cmd == "PING":
                    reply = "PONG"
                elif cmd == "MONITOR":
                    self.monitors.add(writer)
                    reply = "OK"
                elif cmd in ("SELECT", "CLIENT", "HELLO", "QUIT"):
                    reply = "OK"
                elif cmd == "HGETALL":
                    reply = [x for k, v in self.hashes.get(a[0], {}).items() for x in (k.encode(), v if isinstance(v, (bytes, bytearray)) else str(v).encode())]
                elif cmd == "HSET":
                    h = self.hashes.setdefault(a[0], {})
                    for i in range(1, len(a) - 1, 2):
                        h[a[i]] = a[i + 1]
                    reply = (len(a) - 1) // 2
                elif cmd == "HGET":
                    v = self.hashes.get(a[0], {}).get(a[1])
                    reply = None if v is None else str(v).encode()
                elif cmd == "GET":
                    reply = self.get(a[0])
                elif cmd == "SET":
                    ex = None
                    for i in range(2, len(a) - 1):
                        if a[i].upper() == "EX":
                            ex = float(a[i + 1])
                    self.set(a[0], args[2], ex)
                    reply = "OK"
                elif cmd == "EXISTS":
                    reply = int(a[0] in self.kv or a[0] in self.streams or a[0] in self.hashes)
                elif cmd == "ZRANGEBYSCORE":
                    lo = float("-inf") if a[1] == "-inf" else float(a[1])
                    hi = float("inf") if a[2] in ("+inf", "inf") else float(a[2])
                    reply = [m.encode() for m in self.zrange_by_score(a[0], lo, hi)]
                elif cmd == "ZADD":
                    for i in range(1, len(a) - 1, 2):
                        self.zadd(a[0], float(a[i]), a[i + 1])
                    reply = (len(a) - 1) // 2
                elif cmd == "ZCARD":
                    reply = len(self.zsets.get(a[0], []))
                elif cmd == "XLEN":
                    reply = len(self.streams.get(a[0], []))
                elif cmd == "XADD":
                    i = 1
                    maxlen = None
                    while a[i].upper() in ("MAXLEN", "NOMKSTREAM", "~", "="):
                        if a[i].upper() == "MAXLEN":
                            i += 2 if a[i + 1] in ("~", "=") else 1
                            maxlen = int(a[i])
                        i += 1
                    i += 1                                     # the id (*)
                    fields = {args[j].decode(): args[j + 1] for j in range(i + 1, len(args) - 1, 2)}
                    reply = (await self.xadd(a[0], fields, maxlen)).encode()
                    asyncio.ensure_future(self.on_added(a[0], fields))
                elif cmd in ("XRANGE", "XREVRANGE"):
                    up = [x.upper() for x in a]
                    count = int(a[up.index("COUNT") + 1]) if "COUNT" in up else None
                    lo, hi = (a[1], a[2]) if cmd == "XRANGE" else (a[2], a[1])
                    reply = [self.entry(e) for e in self.xrange(a[0], lo, hi, count, reverse=cmd == "XREVRANGE")]
                elif cmd == "XREAD":
                    up = [x.upper() for x in a]
                    block = int(a[up.index("BLOCK") + 1]) if "BLOCK" in up else None
                    count = int(a[up.index("COUNT") + 1]) if "COUNT" in up else None
                    s = up.index("STREAMS") + 1
                    names, ids = a[s:s + (len(a) - s) // 2], a[s + (len(a) - s) // 2:]
                    ids = [(self.streams[n][-1][0] if self.streams.get(n) else "0-0") if i == "$" else i for n, i in zip(names, ids)]
                    deadline = time.time() + (block or 0) / 1000
                    while True:
                        got = [[n.encode(), [self.entry(e) for e in self.after(n, i)[:count]]] for n, i in zip(names, ids)]
                        got = [g for g in got if g[1]]
                        if got or block is None or time.time() >= deadline:
                            break
                        async with self.cond:
                            try:
                                await asyncio.wait_for(self.cond.wait(), max(0.01, deadline - time.time()))
                            except asyncio.TimeoutError:
                                pass
                    reply = got if got else None
                else:
                    reply = Exception("unknown command '%s'" % cmd)
                writer.write(self.enc(reply))
                await writer.drain()
        except (asyncio.IncompleteReadError, ConnectionError, OSError, ValueError, IndexError):
            pass
        finally:
            self.monitors.discard(writer)
            try:
                writer.close()
            except Exception:
                pass

    async def on_added(self, stream, fields):
        pass


# ---- the producer -------------------------------------------------------------------------------------

class Mock(MiniRedis):
    def __init__(self, args, ref):
        super().__init__(args.password)
        self.args, self.ref = args, ref
        self.ifos = args.ifos.split(",")
        self.gps0 = args.gps
        self.t_start = time.time()
        self.made = collections.Counter()
        self.phase = {ifo: random.uniform(0, 2 * math.pi) for ifo in self.ifos}
        self.map_version = 1
        self.added_since_fit = 0
        self.live_xyz = collections.OrderedDict()          # trigger id -> its place (re-placed at a refit)
        self.novel_ids = set()
        self.strips, self.strip_rows = {}, collections.defaultdict(list)
        index = os.path.join(args.strips, "index.json")
        if os.path.exists(index):
            # the strips are numbered by the rows of the collection they were cut from: when the triggers are placed
            # on another collection of the same glitches, each strip is found again by its glitch's name
            other = None
            if args.strips_ids and os.path.exists(args.strips_ids):
                names = json.load(open(args.strips_ids))
                if names != ref.ids:
                    plain = lambda n: n.replace("/", "_").replace(".png#", "_g")
                    other = [ref.index.get(n, ref.index.get(plain(n), -1)) for n in names]
            for row, path in json.load(open(index))["strips"].items():
                i = int(row)
                if other is not None:
                    i = other[i] if i < len(other) else -1
                    if i < 0:
                        continue
                self.strips[i] = os.path.join(args.strips, path)
                if ref.code[i] >= 0:
                    self.strip_rows[ref.code[i]].append(i)
        self.decoded = {}
        self.active = collections.defaultdict(list)          # glitches whose second still has to be sent
        # trains of blips (--blip-trains): each detector's coming blips' peaks; the reference's blip-like classes
        self.train_due = collections.defaultdict(list)
        self.train_end = collections.defaultdict(float)
        self.blip_classes = [k for k, name in enumerate(ref.classes) if name.replace(" ", "_") in ("Blip", "Repeating_Blips")
                             and (self.strip_rows.get(k) if self.strip_rows else ref.of_class[k])]
        if args.blip_trains > 0 and not self.blip_classes:
            print("no Blip or Repeating_Blips class in the reference: no trains of blips", flush=True)
        self.live_cluster = {}                             # trigger id -> its cluster (renumbered at a refit)
        # a kind of glitch the reference does not hold (--new-kind): a place of its own on the map, a look of its own.
        # A refit groups the live glitches no cluster holds (group_families): a group is a new family, a cluster with
        # no name, until a person names it (rename) or dismisses it (dismiss)
        self.families = {}                                 # family's cluster id -> its centre on the map
        self.dismissed = []                                # centres of the families dismissed: not proposed again
        self.next_family = 1000                            # (above every cluster of the reference)
        self.wave_ids = set()
        self.kind_spot = self.empty_spot() if args.new_kind > 0 else None
        if self.kind_spot:
            print("a new kind of glitch, %.0f %% of them, at %s on the map" % (100 * args.new_kind, ", ".join("%.2f" % v for v in self.kind_spot)), flush=True)
        self.refitting = False
        self.names_version = 1
        self.hashes["cluster_names"] = {str(k): v for k, v in ref.cluster_names.items()}
        self.hashes["live:meta"] = dict(version=1, mode="replay", proprietary=int(args.proprietary), ifos=json.dumps(self.ifos),
                                        refit_after=args.refit_after, added_since_fit=0, names_version=1,
                                        cwt=json.dumps(dict(rows=ROWS, cols_per_s=COLS, f_lo=F_LO, f_hi=F_HI, betas=[3, 30, 300], s_floor=S_FLOOR, s_sat=S_SAT)),
                                        reference=json.dumps(dict(collection=ref.collection, map=ref.map, map_version=1)),
                                        labels=1 if args.labels else 0)
        # a replay put on another run's clock (weber's --shift): its detectors announced, their coincidences not physical
        for part in (args.shift or "").split(","):
            if "=" in part:
                ifo, sec = part.split("=", 1)
                self.hashes["live:meta"]["shift:" + ifo.strip()] = float(sec)
        # preliminary, then final triggers (--stages): those sent as preliminary, waiting for their final pass
        self.pending = []
        self.coincs = {}                    # first trigger's id -> {ids, gps}: coincidences not final yet
        self.retracted = set()
        # what the streams are, for a display that knows none by name (Picmap's LiveManifest)
        log_axis = dict(label="frequency", units="Hz", scale="log", **{"from": 1, "to": 8192})
        man = {"_": json.dumps(dict(version=1, noun="glitch", nouns="glitches", group="detector", groups="detectors", about="made-up LIGO-like data: the Picmap mock")),
               "triggers": json.dumps(dict(kind="events", label="triggers"))}
        for ifo in self.ifos:
            man["strain:" + ifo] = json.dumps(dict(kind="series", group=ifo, label="strain (whitened)", units="σ", layout="minmax"))
            man["bands:" + ifo] = json.dumps(dict(kind="series", group=ifo, label="what each beta sees above the noise", units="σ", channels=channel_names(args.channels)[0], layout="minmax"))
            man["cwt:" + ifo] = json.dumps(dict(kind="tiles", group=ifo, label="CWT", channels=channel_names(args.channels)[1], axis=log_axis))
            man["qscan:" + ifo] = json.dumps(dict(kind="reference", group=ifo, label="Q-transform (made up)", format="png", axis=log_axis))
            man["state:" + ifo] = json.dumps(dict(kind="flags", group=ifo, label="state vector", bits=[dict(name="observing", good=True), dict(name="hardware injection", good=False), dict(name="locked", good=True)]))
            # a number over time and a spectrum: the detector's range and its noise spectrum (weber: planned)
            man["range:" + ifo] = json.dumps(dict(kind="scalar", group=ifo, label="range", units="Mpc"))
            man["psd:" + ifo] = json.dumps(dict(kind="spectrum", group=ifo, label="PSD", units="1/Hz",
                                                axis=dict(label="frequency", units="Hz", scale="log", **{"from": 10, "to": 4096})))
        self.hashes["picmap:manifest"] = man
        # each detector's made-up reach: how far it sees (Mpc), wandering slowly
        self.reach = {ifo: r for ifo, r in zip(self.ifos, [155.0, 165.0, 55.0, 10.0, 1.2, 80.0, 80.0, 80.0])}
        self.wander = {ifo: 0.0 for ifo in self.ifos}
        self.character = {}                 # each detector's own noise spectrum and its slow state (character_of)
        # the state vector's made-up history: an outage now and then, a hardware injection more rarely
        self.next_outage = {ifo: args.gps + random.uniform(20, 90) for ifo in self.ifos}
        self.next_injection = {ifo: args.gps + random.uniform(60, 240) for ifo in self.ifos}
        self.outage, self.injection = {}, {}

    def range_of(self, ifo, t0):
        """The detector's range this second (Mpc): its reach, wandering by a few percent, 0 while it is not
        observing."""
        self.wander[ifo] = 0.97 * self.wander[ifo] + random.gauss(0, 0.01)
        o = self.outage.get(ifo, (0, 0))
        if o[0] <= t0 + 0.5 < o[1]:
            return 0.0
        return self.reach[ifo] * (1.0 + self.wander[ifo])

    def character_of(self, ifo):
        """Each detector's own noise, fixed for the run (from its name, so the same every run): where its seismic
        wall stands and how steep, its thermal and shot noise, a few broad bumps, its mains (60 Hz in America and
        Japan, 50 Hz in Europe) and harmonics, its violin modes, its calibration lines; and its slow state."""
        c = self.character.get(ifo)
        if c is not None:
            return c
        r = random.Random("psd:" + ifo)
        mains = 50.0 if ifo[0] in "VG" else 60.0
        violin = {"H": 500.0, "L": 505.0, "V": 450.0, "K": 180.0, "G": 650.0}.get(ifo[0], r.uniform(300, 700))
        lines = [(mains * k, 0.3, r.uniform(3, 40) / k) for k in (1, 2, 3, 4) if r.random() < (1.0 if k < 3 else 0.6)]
        for k in (1, 2, 3):                                              # violin modes: a cluster of close lines, per harmonic
            for _ in range(r.randint(2, 4)):
                lines.append((violin * k * r.uniform(0.99, 1.01), 0.4 * k, r.uniform(5, 60) / k))
        for _ in range(r.randint(3, 6)):                                 # calibration lines and stray lines of its own
            lines.append((10 * (300 ** r.random()), 0.15, r.uniform(2, 30)))
        bumps = [(10 * (200 ** r.random()), r.uniform(0.08, 0.25), r.uniform(0.3, 2.5)) for _ in range(r.randint(2, 4))]
        c = dict(seis_f=r.uniform(14, 28), seis_p=r.uniform(6, 10), therm_f=r.uniform(35, 90), shot_f=r.uniform(250, 700),
                 lines=lines, bumps=bumps, micro=0.0, scatter=0.0, scatter_on=False, wiggle=[r.uniform(0, 6.3) for _ in range(3)])
        self.character[ifo] = c
        return c

    def spectrum_of(self, ifo, t0, glitches, n=256):
        """The detector's noise spectrum at t0 (the power, 1/Hz, as float64: 1e-46 is below a float32) on n points,
        log-spaced 10 Hz to 4096 Hz, as estimated from a few seconds of its data: its own shape (character_of); its
        state now - the microseism rising and falling, scattered light coming and going, the lines breathing; the
        glitches and waves of these seconds as excess power in their band; much higher while it is not locked;
        and the scatter of an estimate from 8 averages (no smooth curve)."""
        c = self.character_of(ifo)
        # the slow state: the microseism's level (log, about +-1), scattered light switching on and off
        c["micro"] = 0.98 * c["micro"] + random.gauss(0, 0.12)
        if random.random() < (0.02 if not c["scatter_on"] else 0.04):
            c["scatter_on"] = not c["scatter_on"]
        c["scatter"] += ((1.0 if c["scatter_on"] else 0.0) - c["scatter"]) * 0.15
        floor = 4e-24 * 160.0 / max(1.0, self.reach[ifo]) * (1.0 - self.wander[ifo])
        o = self.outage.get(ifo, (0, 0))
        unlocked = o[0] <= t0 + 0.5 < o[1]
        seis = math.exp(c["micro"])
        recent = [g for g in glitches if t0 - 2 <= g["gps"] <= t0 + 1]
        out = []
        for i in range(n):
            f = 10.0 * (4096.0 / 10.0) ** (i / (n - 1))
            lf = math.log(f)
            v2 = (seis * (c["seis_f"] / f) ** c["seis_p"]) ** 2 + ((c["therm_f"] / f) ** 2) ** 2 + 1.0 + (f / c["shot_f"]) ** 2
            for fb, wb, hb in c["bumps"]:
                v2 *= 1.0 + hb * math.exp(-0.5 * ((lf - math.log(fb)) / wb) ** 2)
            if c["scatter"] > 0.01:
                # scattered light: a hump from 10 to 30-60 Hz whose reach follows the ground's motion
                top = 25.0 + 20.0 * seis
                v2 *= 1.0 + 40.0 * c["scatter"] * seis * max(0.0, 1.0 - f / top) ** 2
            v = floor * math.sqrt(v2)
            for k, (line, width, height) in enumerate(c["lines"]):
                w = max(width, 0.012 * line)                         # at least about one bin wide
                breathe = 1.0 + 0.4 * math.sin(t0 / (20.0 + 7 * k) + c["wiggle"][k % 3])
                v *= 1.0 + height * breathe * math.exp(-0.5 * ((f - line) / w) ** 2)
            for g in recent:
                lo, hi = g["f"]
                if lo * 0.8 <= f <= hi * 1.25:
                    # a glitch or a wave in these seconds: excess power in its band, more as it is louder
                    v *= 1.0 + min(30.0, 0.15 * math.sqrt(g.get("S", 20.0))) * (0.6 if g.get("wave") else 1.0)
            if unlocked:
                v *= 30.0 * (1.0 + (40.0 / f) ** 2)
            out.append(v * v * random.gammavariate(8, 1 / 8.0))   # the power: the amplitude squared, as estimated
        return struct.pack("<%dd" % n, *out)

    def flags(self, ifo, t0):
        if t0 >= self.next_outage[ifo]:
            a = t0 + random.uniform(0, 1)
            self.outage[ifo] = (a, a + random.uniform(4, 8))
            self.next_outage[ifo] = t0 + random.uniform(60, 120)
        if t0 >= self.next_injection[ifo]:
            a = t0 + random.uniform(0, 1)
            self.injection[ifo] = (a, a + 2)
            self.next_injection[ifo] = t0 + random.uniform(180, 300)
        out = bytearray(16)
        for k in range(16):
            t = t0 + k / 16
            o = self.outage.get(ifo, (0, 0))
            j = self.injection.get(ifo, (0, 0))
            # an outage: not locked, then locked again for its last 3 s before it observes (getting ready)
            out[k] = (0 if o[0] <= t < o[1] else 1) | (2 if j[0] <= t < j[1] else 0) | (0 if o[0] <= t < o[1] - 3 else 4)
        return bytes(out)

    async def on_added(self, stream, fields):
        if stream == "requests" and fields.get("kind", b"view") == b"view":
            # a reference item's full view, answered after a moment as the producer would
            item, view = fields.get("item", b"").decode(), fields.get("view", b"4").decode()
            i = self.ref.index.get(item)
            if i is None or view not in VIEWS:
                return
            await asyncio.sleep(0.3)
            name = self.ref.classes[self.ref.code[i]] if self.ref.code[i] >= 0 else ""
            shape = shape_of(name)
            dur = {"blip": 0.04, "line": 0.8, "arch": 0.8}[shape]
            f = {"blip": [40, 1200], "line": [1060, 1100], "arch": [12, 50]}[shape]
            g = {"shape": shape, "gps": 0.0, "dur": dur, "t": [-dur / 2, dur / 2], "f": f}
            self.set("item:%s:view:%s" % (item, view), png(512, 512, self.view(g, float(view), 512, item)), ex=3600)
            print("view request answered:", item, view, flush=True)
        elif stream == "requests" and fields.get("kind") == b"rename":
            # a cluster named from the display: checked (it must exist), written, confirmed with a `names` event
            cid, name = fields.get("cluster", b"").decode(), fields.get("name", b"").decode().strip()
            if cid not in self.hashes["cluster_names"] or len(name) > 40 or not name.isprintable():
                print("rename refused:", cid, repr(name), flush=True)
                return
            await asyncio.sleep(0.3)
            self.hashes["cluster_names"][cid] = name
            self.names_version += 1
            self.hashes["live:meta"]["names_version"] = self.names_version
            await self.xadd("events", dict(kind="names", names_version=self.names_version, changed=json.dumps([int(cid)])), 10_000)
            print("cluster %s renamed %r (names v%d)" % (cid, name, self.names_version), flush=True)
        elif stream == "requests" and fields.get("kind") == b"dismiss":
            # a new family the person says is no class: its glitches back to no cluster, not proposed again
            cid = fields.get("cluster", b"").decode()
            fid = int(cid) if cid.isdigit() else None
            if fid not in self.families or self.hashes["cluster_names"].get(cid, ""):
                print("dismiss refused:", cid, "(not an unnamed new family)", flush=True)
                return
            await asyncio.sleep(0.3)
            self.dismissed.append(self.families.pop(fid))
            for tid, c in self.live_cluster.items():
                if c == fid:
                    self.live_cluster[tid] = -1
            self.hashes["cluster_names"].pop(cid, None)
            self.names_version += 1
            self.hashes["live:meta"]["names_version"] = self.names_version
            await self.xadd("events", dict(kind="dismissed", cluster=fid, names_version=self.names_version), 10_000)
            print("family %d dismissed" % fid, flush=True)
        elif stream == "requests" and fields.get("kind") == b"refit":
            print("refit asked: map version", fields.get("map_version", b"?").decode(), "with", fields.get("added", b"?").decode(), "new", flush=True)
            if self.args.plain:
                print("  (--plain: weber has not built refits yet; ignored)", flush=True)
                return
            await self.refit()
        elif stream == "labels":
            print("label:", fields.get("id", b"").decode(), "->", fields.get("label", b"").decode(), flush=True)

    async def refit(self):
        """Fits the map again: here, the whole map turned 10 degrees about its vertical axis and the new glitches
        taken in. Published as the producer should: map:<v>:reference, map:<v>:live, live:meta, then the event."""
        if self.refitting:
            return
        self.refitting = True
        # a refit takes a while: its stages and how far it is, as `refit` events (the display's progress bar)
        total = max(1.0, self.args.refit_seconds)
        # weber's planned stages (2026-10-19): gather and the UMAP's neighbour graph say no fraction (-1)
        stages = [("gather: %d new glitches" % self.added_since_fit, None, 0.05), ("map: UMAP 3-D", 0.05, 0.6),
                  ("cluster: UMAP 10-D + HDBSCAN", 0.6, 0.9), ("match: ids and names", 0.9, 0.95), ("publish", 0.95, 1.0)]
        for stage, a, b in stages:
            span = b - (a or 0.0)
            steps = max(1, int(round(span * total / 0.5)))
            for k in range(steps):
                p = -1 if a is None else a + (b - a) * k / steps
                await self.xadd("events", dict(kind="refit", stage=stage, progress="%.3f" % p,
                                               map_version=self.map_version + 1), 10_000)
                await asyncio.sleep(span * total / steps)
        c, sn = math.cos(math.radians(10)), math.sin(math.radians(10))
        turn = lambda p: (c * p[0] + sn * p[2], p[1], -sn * p[0] + c * p[2])
        self.ref.xyz = [turn(p) for p in self.ref.xyz]
        # the box the map's points fill, turned with them: things placed at random in it (an injection, a glitch
        # like nothing known) stay among the points, where with the first fit's box they stood off the map
        self.ref.lo = [min(p[k] for p in self.ref.xyz) for k in range(3)]
        self.ref.hi = [max(p[k] for p in self.ref.xyz) for k in range(3)]
        for tid in self.live_xyz:
            self.live_xyz[tid] = turn(self.live_xyz[tid])
        if self.kind_spot:
            self.kind_spot = list(turn(self.kind_spot))
        self.families = {fid: turn(p) for fid, p in self.families.items()}
        self.dismissed = [turn(p) for p in self.dismissed]
        # then every cluster numbered anew (HDBSCAN numbers them arbitrarily at each fit); cluster_map says which
        # old cluster each new one continues ("" for the new family), and the names follow the new numbers
        old_ids = sorted(set(c for c in (self.ref.cluster or []) if c >= 0))
        perm = list(range(len(old_ids)))
        random.shuffle(perm)
        renumber = {old: perm[k] for k, old in enumerate(old_ids)}
        old_names = self.hashes["cluster_names"]
        cluster_map, names = {}, {}
        for old, new in renumber.items():
            cluster_map[str(new)] = str(old)
            names[str(new)] = old_names.get(str(old), "")
        if self.ref.cluster:
            self.ref.cluster = [renumber[c] if c >= 0 else -1 for c in self.ref.cluster]
        if not self.ref.cluster:
            # a collection with no clusters (its classes stand for them): nothing is numbered anew, the names stay
            names = dict(old_names)
            cluster_map = {k: k for k in old_names}
        else:
            # (the families found live keep their numbers here; a real refit numbers them anew with the others)
            for tid in list(self.live_cluster):
                c = self.live_cluster[tid]
                self.live_cluster[tid] = renumber.get(c, c if c in self.families else -1)
        for fid in self.families:
            names[str(fid)] = old_names.get(str(fid), "")
            cluster_map[str(fid)] = str(fid)
        # the new families: groups of the live glitches no cluster holds, each a cluster with no name
        made = self.group_families()
        for fid, size in made:
            names[str(fid)] = ""
            cluster_map[str(fid)] = ""
        self.map_version += 1
        v = self.map_version
        self.set("map:%d:reference" % v, b"".join(struct.pack("<3f", *p) for p in self.ref.xyz), ex=86400)
        if self.ref.cluster:
            self.set("map:%d:clusters" % v, struct.pack("<%di" % len(self.ref.cluster), *self.ref.cluster), ex=86400)
        self.hashes["map:%d:cluster_map" % v] = cluster_map
        self.hashes["map:%d:live" % v] = {tid: struct.pack("<3f", *p) + struct.pack("<i", self.live_cluster.get(tid, -1)) for tid, p in self.live_xyz.items()}
        self.hashes["cluster_names"] = names
        meta = self.hashes["live:meta"]
        meta["reference"] = json.dumps(dict(collection=self.ref.collection, map=self.ref.map, map_version=v))
        self.added_since_fit = 0
        meta["added_since_fit"] = 0
        self.names_version += 1
        meta["names_version"] = self.names_version
        await self.xadd("events", dict(kind="names", names_version=self.names_version, changed=json.dumps(sorted(int(k) for k in names))), 10_000)
        await self.xadd("events", dict(kind="map", map_version=v), 10_000)
        print("map refitted: version", v, "(%d reference, %d live; new families: %s)" % (len(self.ref.xyz), len(self.live_xyz),
              ", ".join("%d (%d glitches)" % m for m in made) or "none"), flush=True)
        self.refitting = False

    def real_glitch(self, i, peak):
        """Reference glitch i as a glitch of the mock: its strip (as stored and decoded), its measured duration,
        band and significance, and per 1 s view column each plane's amplitude above the noise."""
        if i not in self.decoded:
            data = open(self.strips[i], "rb").read()
            self.decoded[i] = (data, read_png(data))
            if len(self.decoded) > 200:
                self.decoded.pop(next(iter(self.decoded)))
        data, (w, h, rgb) = self.decoded[i]
        num = self.ref.num
        dur = min(0.9, max(0.01, num["duration"][i])) if "duration" in num else 0.1
        f = [num["f_low"][i], num["f_high"][i]] if "f_low" in num else [20.0, 500.0]
        amp = [[0.0] * 128 for _ in range(3)]
        for x in range(128):
            for p in range(3):
                top = max(rgb[(y * 512 + 128 + x) * 3 + p] for y in range(128))
                amp[p][x] = max(0.0, top - 40) / 215.0 * 6.0 * Mock.fade(x)     # what each beta sees above the noise, in sigma
        return {"real": True, "row": i, "png": data, "rgb": rgb, "amp": amp, "gps": peak, "dur": dur,
                "t": [peak - dur / 2, peak + dur / 2], "f": f, "S": round(num["S"][i], 1) if "S" in num else 50.0}

    @staticmethod
    def fade(vx):
        """The window's edges faded out (a Tukey window over 15 % each side): no seam where it ends."""
        edge = 0.15 * 128
        d = min(vx + 0.5, 128 - vx - 0.5)
        return 1.0 if d >= edge else 0.5 - 0.5 * math.cos(math.pi * d / edge)

    @staticmethod
    def paste(tile, t0, g):
        """The glitch's 1 s view (centred on its peak) into the 1 s tile starting at t0, where they overlap."""
        rgb = g["rgb"]
        for x in range(COLS):
            vx = int(((t0 + (x + 0.5) / COLS) - (g["gps"] - 0.5)) * 128)
            if not 0 <= vx < 128:
                continue
            w = Mock.fade(vx)
            for r in range(ROWS):
                src = ((r * 128 // ROWS) * 512 + 128 + vx) * 3
                k = (r * COLS + x) * 3
                for p in range(3):
                    v = int(rgb[src + p] * w)
                    if v > tile[k + p]:
                        tile[k + p] = v

    def view(self, g, seconds, size, seed):
        pix = noise_tile(size, size, (seed, seconds))
        draw_glitch(pix, size, size, g, g["gps"] - seconds / 2, g["gps"] + seconds / 2)
        return pix

    # a trigger: a cluster, a reference glitch of it to stand next to, a shape drawn from its name
    def empty_spot(self):
        """A place inside the map's box (its middle 80 %) far from every reference glitch: the farthest of 300 tried."""
        pts = self.ref.xyz[::max(1, len(self.ref.xyz) // 3000)]
        lo, hi = self.ref.lo, self.ref.hi
        best, far = None, -1.0
        for _ in range(300):
            p = [lo[k] + (hi[k] - lo[k]) * random.uniform(0.1, 0.9) for k in range(3)]
            d = min((q[0] - p[0]) ** 2 + (q[1] - p[1]) ** 2 + (q[2] - p[2]) ** 2 for q in pts)
            if d > far:
                best, far = p, d
        return best

    def family_reach(self):
        """How near two glitches of one family are on the map: 5 % of the box's diagonal."""
        return 0.05 * math.dist(self.ref.lo, self.ref.hi)

    def family_at(self, xyz):
        """The family a glitch placed here joins (the producer's placement into the clusters of the last fit), or -1."""
        best, d = -1, self.family_reach()
        for fid, centre in self.families.items():
            if math.dist(xyz, centre) <= d:
                best, d = fid, math.dist(xyz, centre)
        return best

    def group_families(self):
        """New families among the live glitches no cluster holds (injections left out): a density grouping in the
        map's space, as HDBSCAN's (a glitch with at least 5 others within reach is a core; cores within reach of each
        other, and the glitches round them, are one group). A group of at least --family-min becomes a family: a new
        cluster with no name. One where a family was dismissed is not proposed again. Returns [(id, size)]."""
        eps = self.family_reach()
        free = [t for t, c in self.live_cluster.items() if c < 0 and t not in self.wave_ids and t in self.live_xyz]
        pts = {t: self.live_xyz[t] for t in free}
        near = {t: [u for u in free if math.dist(pts[t], pts[u]) <= eps] for t in free}
        seen, made = set(), []
        for t in free:
            if t in seen or len(near[t]) < 6:
                continue
            group, todo = set(), [t]
            while todo:
                u = todo.pop()
                if u in group:
                    continue
                group.add(u)
                if len(near[u]) >= 6:
                    todo.extend(near[u])
            seen |= group
            if len(group) < self.args.family_min:
                continue
            centre = tuple(sum(pts[u][k] for u in group) / len(group) for k in range(3))
            if any(math.dist(centre, d) <= eps for d in self.dismissed):
                continue
            fid = self.next_family
            self.next_family += 1
            self.families[fid] = centre
            for u in group:
                self.live_cluster[u] = fid
            made.append((fid, len(group)))
        return made

    def make_trigger(self, ifo, t0, twin=None, wave=False, blip_at=None, kind=False):
        rnd = random
        if kind and twin is None:
            # the new kind: an arch high in the band, like no class of the reference
            novel = True
            c, near = 0, None
            dur = rnd.uniform(0.2, 0.4)
            peak = t0 + rnd.uniform(dur / 2 + 0.02, 1 - dur / 2 - 0.02)
            g = {"shape": "arch", "gps": peak, "dur": dur, "t": [peak - dur / 2, peak + dur / 2],
                 "f": [rnd.uniform(600, 700), rnd.uniform(1100, 1300)], "S": round(rnd.uniform(15, 80), 1), "kind": True}
        elif blip_at is not None:
            # one blip of a train: a Blip or a Repeating Blips of the reference (they look the same, one at a time)
            novel = False
            c = rnd.choice(self.blip_classes)
            if self.strip_rows:
                near = rnd.choice(self.strip_rows[c])
                g = self.real_glitch(near, blip_at)
            else:
                dur = rnd.uniform(0.01, 0.08)
                g = {"shape": "blip", "gps": blip_at, "dur": dur, "t": [blip_at - dur / 2, blip_at + dur / 2],
                     "f": [rnd.uniform(30, 60), rnd.uniform(300, 2000)], "S": round(rnd.uniform(20, 3000), 1)}
                near = rnd.choice(self.ref.of_class[c])
        elif wave and twin is None:
            # an injected gravitational wave: a binary's inspiral, ending (the merger) late in this second
            dur = rnd.uniform(0.35, 0.8)
            peak = t0 + rnd.uniform(dur + 0.05, 0.97)
            g = {"shape": "chirp", "gps": peak, "dur": dur, "t": [peak - dur, peak], "f": [rnd.uniform(25, 40), rnd.uniform(250, 500)],
                 "S": round(rnd.uniform(12, 60), 1), "amp0": rnd.uniform(0.8, 1.6), "wave": True}
            c, near, novel = 0, None, False
        elif twin is not None:
            g = dict(twin["glitch"])
            shift = rnd.uniform(-0.01, 0.01)               # within the light's travel time between two sites
            g["gps"] += shift
            g["t"] = [g["t"][0] + shift, g["t"][1] + shift] if g.get("wave") else [g["gps"] - g["dur"] / 2, g["gps"] + g["dur"] / 2]
            if g.get("wave"):
                g["amp0"] *= rnd.uniform(0.6, 1.1)         # each detector sees it at its own strength
            c, near, novel = twin["c"], twin["near"], twin["novel"]
        elif self.strip_rows:
            # a real glitch: one of the fetched reference glitches, its peak late in this second so its 1 s view
            # spans this second and the next
            novel = rnd.random() < 0.05
            c = rnd.choice(list(self.strip_rows))
            near = rnd.choice(self.strip_rows[c])
            g = self.real_glitch(near, t0 + rnd.uniform(0.5, 0.98))
            if novel:
                near = None
        else:
            novel = rnd.random() < 0.05
            c = rnd.randrange(len(self.ref.classes))
            while not self.ref.of_class[c]:
                c = rnd.randrange(len(self.ref.classes))
            name = self.ref.classes[c]
            shape = shape_of(name)
            dur = {"blip": rnd.uniform(0.01, 0.08), "line": rnd.uniform(0.4, 0.9), "arch": rnd.uniform(0.5, 0.9)}[shape]
            peak = t0 + rnd.uniform(dur / 2 + 0.02, 1 - dur / 2 - 0.02)
            if shape == "blip":
                f = [rnd.uniform(30, 60), rnd.uniform(300, 2000)]
            elif shape == "line":
                f0 = rnd.choice([60, 120, 500, 1080, 1400]) * rnd.uniform(0.98, 1.02)
                f = [f0 * 0.98, f0 * 1.02]
            else:
                f = [rnd.uniform(10, 20), rnd.uniform(35, 70)]
            S = round(rnd.uniform(8, 300) if shape != "blip" else rnd.uniform(20, 3000), 1)
            g = {"shape": shape, "gps": peak, "dur": dur, "t": [peak - dur / 2, peak + dur / 2], "f": f, "S": S}
            near = None if novel else rnd.choice(self.ref.of_class[c])
        name = self.ref.classes[c]
        wave = bool(g.get("wave"))
        if twin is not None and (novel or wave):
            # the same thing seen by another detector: placed beside the first, not somewhere else on the map
            xyz = [twin["xyz"][k] + rnd.gauss(0, 0.015) for k in range(3)]
        elif g.get("kind"):
            spread = 0.012 * math.dist(self.ref.lo, self.ref.hi)
            xyz = [self.kind_spot[k] + rnd.gauss(0, spread) for k in range(3)]
        elif novel or wave:
            xyz = [rnd.uniform(self.ref.lo[k], self.ref.hi[k]) for k in range(3)]
        else:
            xyz = [self.ref.xyz[near][k] + rnd.gauss(0, 0.015) for k in range(3)]
        conf = rnd.uniform(0.3, 0.55) if novel else rnd.uniform(0.6, 1.0)
        if wave:
            conf = rnd.uniform(0.85, 0.99)
        tid = "%s-%.4f" % (ifo, g["gps"])
        cluster = -1 if novel or wave else (self.ref.cluster[near] if self.ref.cluster else c)
        if novel:
            self.novel_ids.add(tid)
            cluster = self.family_at(xyz)             # far from the reference, but perhaps in a family found live
        if wave:
            self.wave_ids.add(tid)
        entry = dict(id=tid, ifo=ifo, gps=round(g["gps"], 4), t0=round(g["t"][0], 4), t1=round(g["t"][1], 4),
                     f_lo=round(g["f"][0], 2), f_hi=round(g["f"][1], 2), S=g["S"], conf=round(conf, 3), others=0,
                     cluster=cluster, name="Software Injection" if wave else "" if novel else self.hashes["cluster_names"].get(str(cluster), name),
                     novelty=round(rnd.uniform(2.5, 6.0) if novel else rnd.uniform(0.4, 1.4), 3),
                     xyz=struct.pack("<3f", *xyz), pcs=self.ref.pcs_of(near if near is not None else g.get("row", 0)), map_version=self.map_version,
                     neighbors=json.dumps(self.ref.nearest(xyz, 10)), coinc=json.dumps([]),
                     strip_url="glitch:%s:strip" % tid, views_url="glitch:%s:view:{view}" % tid)
        if near is not None and not novel and not wave and 0 <= self.ref.code[near] < len(self.ref.classes):
            # its true class: the label its source reference glitch has in the field read (the class it was copied
            # from); none for a wave or a novel glitch, which come from no reference glitch
            entry["truth_name"] = self.ref.classes[self.ref.code[near]]
        if wave:
            entry["kind"] = "software injection"       # what it is, when it is not the usual thing (a glitch)
        return entry, dict(glitch=g, c=c, near=near, novel=novel, xyz=xyz)

    def second(self, ifo, t0, glitches):
        rnd = random
        n = 1000
        strain, bands = bytearray(), bytearray()
        slow = self.phase[ifo]
        for k in range(n):
            t = t0 + k * 0.001
            a = rnd.gauss(0, 0.35)
            lo, hi = a - 1.9 - abs(rnd.gauss(0, 0.3)), a + 1.9 + abs(rnd.gauss(0, 0.3))
            rb = [0.0, 0.0, 0.0, 0.0, 0.0, 0.0]                  # each beta's part above the noise: nothing, between glitches
            for g in glitches:
                if g.get("real"):
                    vx = int((t - (g["gps"] - 0.5)) * 128)
                    if 0 <= vx < 128:
                        a = [g["amp"][p][vx] for p in range(3)]
                        for p in range(3):
                            w = a[p] * math.sin(2 * math.pi * (40 + 60 * p) * t + p)
                            rb[2 * p], rb[2 * p + 1] = min(-a[p], w), max(a[p], w)
                        e = 1.3 * math.sqrt(a[0] ** 2 + a[1] ** 2 + a[2] ** 2)
                        lo, hi = lo - e, hi + e
                    continue
                if g["shape"] == "blip":
                    e = 9 * math.exp(-((t - g["gps"]) / max(g["dur"] / 2, 0.003)) ** 2)
                    lo, hi = lo - e, hi + e
                    rb[0], rb[1] = rb[0] - e, rb[1] + e
                elif g["shape"] == "chirp":
                    if g["t"][0] <= t <= g["t"][1]:
                        # the amplitude grows as the frequency to the 2/3, the wave itself at that frequency
                        f = chirp_f(g, t)
                        e = g["amp0"] * (f / g["f"][0]) ** (2.0 / 3.0)
                        w = e * math.sin(2 * math.pi * f * (t - g["t"][0]))
                        lo, hi = lo + min(0.0, w) - 0.2 * e, hi + max(0.0, w) + 0.2 * e
                        for p in range(3):
                            rb[2 * p], rb[2 * p + 1] = rb[2 * p] - 0.6 * e, rb[2 * p + 1] + 0.6 * e
                elif g["t"][0] <= t <= g["t"][1]:
                    u = (t - g["t"][0]) / (g["t"][1] - g["t"][0])
                    e = 2.5 * math.sin(math.pi * u)
                    lo, hi = lo - e, hi + e
                    if g["shape"] == "line":
                        rb[2], rb[3] = rb[2] - e, rb[3] + e
                    else:
                        w = e * math.sin(2 * math.pi * 3 * t)
                        rb[4], rb[5] = rb[4] + min(0, w) - 0.5 * e, rb[5] + max(0, w) + 0.5 * e
            strain += struct.pack("<2f", lo, hi)
            bands += struct.pack("<6f", *rb)
        tile = noise_tile(COLS, ROWS, (ifo, t0))
        for g in glitches:
            if g.get("real"):
                self.paste(tile, t0, g)
            else:
                draw_glitch(tile, COLS, ROWS, g, t0, t0 + 1)
        return bytes(strain), bytes(bands), bytes(tile)

    async def final(self, entry, info):
        """A trigger as final: sent (again, under its id), placed, counted towards the next refit."""
        tid = entry["id"]
        if self.args.stages > 0:
            entry = dict(entry, stage="final")
        await self.xadd("triggers", entry, TRIGGERS_LEN)
        self.live_xyz[tid] = tuple(info["xyz"])
        self.live_cluster[tid] = int(entry["cluster"])
        while len(self.live_xyz) > 5000:
            self.live_xyz.popitem(last=False)
        self.added_since_fit += 1
        self.hashes["live:meta"]["added_since_fit"] = self.added_since_fit
        if self.args.auto_refit and self.added_since_fit >= self.args.refit_after:
            asyncio.ensure_future(self.refit())
        if self.args.stages == 0:
            coinc = json.loads(entry["coinc"])
            if coinc:
                await self.xadd("events", dict(kind="coinc", ids=json.dumps([tid] + coinc)), 10_000)

    async def coinc_of(self, entry, stage):
        """A coincidence (--stages): under the id of its first trigger, its triggers so far (those not retracted),
        its stage; sent again as it grows, shrinks or becomes final."""
        coinc = json.loads(entry["coinc"])
        if not coinc:
            return
        first = coinc[0]
        for key, had in self.coincs.items():          # (a wave goes on from detector to detector: one coincidence)
            if first in had["ids"]:
                first = key
                break
        c = self.coincs.setdefault(first, dict(ids=[first], gps=entry["gps"]))
        if entry["id"] not in c["ids"]:
            c["ids"].append(entry["id"])
        await self.send_coinc(first, stage)

    async def send_coinc(self, first, stage):
        c = self.coincs[first]
        ids = [i for i in c["ids"] if i not in self.retracted]
        await self.xadd("events", dict(kind="coinc", id="coinc-" + first, ids=json.dumps(ids), stage=stage, gps=round(c["gps"], 4)), 10_000)

    async def final_pass(self, final_to):
        """Every preliminary trigger whose future data are now there: final, or (one in twenty) retracted; then the
        coincidences all of whose triggers are past final_to are final too."""
        due = [p for p in self.pending if p[0] <= final_to]
        self.pending = [p for p in self.pending if p[0] > final_to]
        touched = set()
        for gps, entry, info in due:
            tid = entry["id"]
            if random.random() < 0.05:
                self.retracted.add(tid)
                await self.xadd("triggers", dict(id=tid, ifo=entry["ifo"], gps=entry["gps"], stage="retracted"), TRIGGERS_LEN)
            else:
                await self.final(entry, info)
            for key, had in self.coincs.items():
                if tid in had["ids"]:
                    touched.add(key)
        for first in touched:
            c = self.coincs.get(first)
            if c is None:
                continue
            waiting = any(p[1]["id"] in c["ids"] for p in self.pending)
            await self.send_coinc(first, "preliminary" if waiting else "final")
            if not waiting:
                del self.coincs[first]

    def alone(self, ifo, t0):
        """No other detector's glitch in this second or the one before."""
        return all(t0 - t >= 2 for other, t in self.last_glitch.items() if other != ifo)

    async def run(self):
        tick = 0
        self.last_glitch = {}
        self.next_wave = self.gps0 + 10
        last_map = time.time()
        while True:
            t0 = round(self.gps0 + tick, 3)
            twin = None
            for ifo in self.ifos:
                glitches, entries = [], []
                if twin is not None:
                    entry, info = self.make_trigger(ifo, t0, twin)        # the same glitch seen by a second detector
                    entry["coinc"] = json.dumps([twin["id"]])
                    glitches.append(info["glitch"])
                    entries.append((entry, info))
                    # (a wave goes on to every detector after this one; a glitch is seen by two at most)
                    twin = dict(info, id=entry["id"]) if info["glitch"].get("wave") else None
                elif self.args.wave_every > 0 and ifo == self.ifos[0] and t0 >= self.next_wave:
                    self.next_wave = t0 + random.uniform(0.6, 1.4) * self.args.wave_every
                    entry, info = self.make_trigger(ifo, t0, wave=True)
                    glitches.append(info["glitch"])
                    entries.append((entry, info))
                    twin = dict(info, id=entry["id"])
                elif random.random() < self.args.rate / 60.0 and (self.args.glitch_coinc > 0 or self.alone(ifo, t0)):
                    self.last_glitch[ifo] = t0
                    entry, info = self.make_trigger(ifo, t0, kind=self.kind_spot is not None and random.random() < self.args.new_kind)
                    glitches.append(info["glitch"])
                    entries.append((entry, info))
                    # a glitch belongs to one detector: only a wave (an injection) is seen by several at the same
                    # time with the same shape. --glitch-coinc gives the chance one is copied to the next detector
                    # (0 by default; an accidental coincidence, for testing the display). Otherwise none comes within
                    # 2 s of another detector's glitch (its 1 s view spans two seconds): no coincidence by chance
                    if random.random() < self.args.glitch_coinc:
                        twin = dict(info, id=entry["id"])
                # a train of blips: the blips due in this second, then perhaps a new train, in this detector alone
                for peak in [p for p in self.train_due[ifo] if p < t0 + 1]:
                    entry, info = self.make_trigger(ifo, t0, blip_at=peak)
                    glitches.append(info["glitch"])
                    entries.append((entry, info))
                self.train_due[ifo] = [p for p in self.train_due[ifo] if p >= t0 + 1]
                # (a new train at least 5 s after the last one's end: closer, the two would read as one)
                if (not self.train_due[ifo] and self.blip_classes and t0 >= self.train_end[ifo] + 5
                        and random.random() < self.args.blip_trains / 60.0):
                    every = random.uniform(0.25, 1.2)                # the train's own spacing, each gap within 10 % of it
                    at = t0 + 1 + random.uniform(0.05, 0.95)
                    for _ in range(random.randint(3, 7)):
                        self.train_due[ifo].append(round(at, 4))
                        at += every * random.uniform(0.9, 1.1)
                    self.train_end[ifo] = self.train_due[ifo][-1]
                self.active[ifo] = [g for g in self.active[ifo] if g["gps"] + 0.5 > t0] + glitches
                strain, bands, tile = self.second(ifo, t0, [g for g in self.active[ifo] if g["gps"] - 0.5 < t0 + 1])
                kinds = [("strain", dict(t0=t0, dt=0.001, n=1000, minmax=strain))]
                if not self.args.plain:
                    kinds.append(("bands", dict(t0=t0, dt=0.001, n=1000, minmax=bands)))
                kinds.append(("qscan", dict(t0=t0, t1=t0 + 1, png=qscan(tile))))
                n = self.args.channels
                if n != 3:
                    # as many channels as asked: the three made here spread over them
                    tile = bytes(spread(bytearray(tile), 3, n))
                    wide = spread(list(struct.unpack("<%df" % (len(bands) // 4), bands)), 6, n)
                    kinds[-2] = ("bands", dict(t0=t0, dt=0.001, n=1000, minmax=struct.pack("<%df" % len(wide), *wide))) if not self.args.plain else kinds[-2]
                kinds.append(("cwt", dict(t0=t0, t1=t0 + 1, rows=ROWS, cols=COLS, rgb=tile)))
                kinds.append(("state", dict(t0=t0, dt=1 / 16, n=16, bits=self.flags(ifo, t0))))
                kinds.append(("range", dict(t0=t0, dt=1, n=1, values=struct.pack("<f", self.range_of(ifo, t0)))))
                kinds.append(("psd", dict(t0=t0, n=256, bytes=8, values=self.spectrum_of(ifo, t0, self.active[ifo]))))
                for kind, fields in kinds:
                    sid = await self.xadd(kind + ":" + ifo, fields, STREAM_LEN)
                    self.zadd("index:%s:%s" % (kind, ifo), t0, sid)
                    self.ztrim_below("index:%s:%s" % (kind, ifo), t0 - STREAM_LEN)
                for entry, info in entries:
                    tid = entry["id"]
                    g = info["glitch"]
                    if g.get("real"):
                        # the glitch's own strip as stored; its four views enlarged to 512 (weber renders them at 512)
                        self.set("glitch:%s:strip" % tid, g["png"], PNG_TTL)
                        for k, v in enumerate(VIEWS):
                            big = bytearray(512 * 512 * 3)
                            for y in range(512):
                                row = g["rgb"][((y // 4) * 512 + k * 128) * 3:((y // 4) * 512 + k * 128 + 128) * 3]
                                big[y * 512 * 3:(y + 1) * 512 * 3] = bytes(b for x in range(128) for b in row[x * 3:x * 3 + 3] * 4)
                            self.set("glitch:%s:view:%s" % (tid, v), png(512, 512, big), PNG_TTL)
                    else:
                        small = [self.view(g, float(v), 128, tid) for v in VIEWS]
                        strip = bytearray(512 * 128 * 3)
                        for k, pix in enumerate(small):
                            for y in range(128):
                                strip[(y * 512 + k * 128) * 3:(y * 512 + k * 128 + 128) * 3] = pix[y * 128 * 3:(y + 1) * 128 * 3]
                        self.set("glitch:%s:strip" % tid, png(512, 128, strip), PNG_TTL)
                        for v in VIEWS:
                            self.set("glitch:%s:view:%s" % (tid, v), png(512, 512, self.view(g, float(v), 512, tid)), PNG_TTL)
                    self.made[ifo] += 1
                    if self.args.stages > 0:
                        # found on a little future data: sent at once as preliminary (the student's class, no place on
                        # the map), then again under the same id once its future data are there (final_pass)
                        prelim = {k: v for k, v in entry.items() if k not in ("xyz", "pcs", "neighbors", "map_version")}
                        prelim["stage"] = "preliminary"
                        prelim["conf"] = round(entry["conf"] * random.uniform(0.7, 1.0), 3)
                        await self.xadd("triggers", prelim, TRIGGERS_LEN)
                        self.pending.append((entry["gps"], entry, info))
                        await self.coinc_of(entry, "preliminary")
                    else:
                        await self.final(entry, info)
                stats = dict(kind="stats", ifo=ifo, gps=t0 + 1, seconds=round(random.uniform(0.6, 0.75), 3), triggers=self.made[ifo],
                             lag=round(2 + random.uniform(0.5, 1.0), 2))
                if self.args.stages > 0:
                    # its triggers are final up to here; the whole delay is the wait for the future data and the work
                    stats["final_to"] = round(t0 + 1 - self.args.stages, 3)
                    stats["latency"] = round(stats["lag"] + self.args.stages, 2)
                await self.xadd("events", stats, 10_000)
            if self.args.stages > 0:
                await self.final_pass(t0 + 1 - self.args.stages)
            if self.args.map_every and time.time() - last_map > self.args.map_every:
                last_map = time.time()
                asyncio.ensure_future(self.refit())
            tick += 1
            if self.args.seconds and tick >= self.args.seconds:
                print("%d s produced: holding still" % tick, flush=True)
                return
            # the machine slept, or this fell behind: the seconds missed are not made up at full speed (hours of them
            # flooded the display after a night closed); the clock goes on from now
            behind = time.time() - (self.t_start + tick)
            if behind > 5.0:
                print("%.0f s behind (the machine slept?): going on from now" % behind, flush=True)
                self.t_start += behind
            await asyncio.sleep(max(0.0, self.t_start + tick - time.time()))


async def main():
    here = os.path.dirname(os.path.abspath(__file__))
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--data", default=os.path.normpath(os.path.join(here, "../../../Assets/StreamingAssets/Picmap")), help="the Picmap data folder")
    ap.add_argument("--dataset", default="glitches_ssl", help="the reference collection")
    ap.add_argument("--map", default="umap3", help="the reference map the triggers are placed on")
    ap.add_argument("--field", default="cluster_name", help="the category field the cluster names come from")
    ap.add_argument("--ifos", default="H1,L1", help="detectors, e.g. H1,L1,V1,K1")
    ap.add_argument("--rate", type=float, default=6.0, help="triggers per minute per detector")
    ap.add_argument("--gps", type=float, default=1437300084.0, help="GPS time of the first second")
    ap.add_argument("--port", type=int, default=6380)
    ap.add_argument("--bind", default="127.0.0.1", help="the address listened on: 0.0.0.0 inside a container shared by DevShare (or reached from another machine)")
    ap.add_argument("--password", default=None, help="require AUTH with this password (weber does)")
    ap.add_argument("--proprietary", action="store_true", help="say the data are proprietary (the display shows a banner)")
    ap.add_argument("--map-every", type=float, default=0, help="seconds between fake refits of the map (0: never)")
    ap.add_argument("--plain", action="store_true", help="only what weber has built: no bands, no refits")
    ap.add_argument("--strips", default=os.path.normpath(os.path.join(here, "../../../MockData/strips_128")),
                    help="real glitch strips (fetch_strips.py); without them glitches are drawn stand-ins")
    ap.add_argument("--strips-ids", default=os.path.normpath(os.path.join(here, "../../../Assets/StreamingAssets/Picmap/glitches_ssl/ids.json")),
                    help="ids.json of the collection the strips were cut from (their rows are its rows)")
    ap.add_argument("--labels", action="store_true", help="say labels are taken (live:meta labels = 1; weber has 0)")
    ap.add_argument("--refit-after", type=int, default=1024, help="new glitches after which a refit is due (live:meta refit_after)")
    ap.add_argument("--refit-seconds", type=float, default=12.0, help="how long a refit takes (its progress is sent as `refit` events)")
    ap.add_argument("--wave-every", type=float, default=60, help="seconds between injected gravitational waves, on average, seen by every detector (0: none)")
    ap.add_argument("--channels", type=int, default=3, help="channels of the bands and planes of the wavelet tiles (3: the three betas; 6: six Q planes...)")
    ap.add_argument("--seed", type=int, default=None, help="the same glitches at the same times every run (for comparing screenshots)")
    ap.add_argument("--seconds", type=int, default=0, help="stop producing after this many seconds of data (0: never)")
    ap.add_argument("--glitch-coinc", type=float, default=0.0, help="chance that a glitch is copied to the next detector at the same time "
                    "(0: never, as in nature - a glitch is one detector's; only injected waves are seen by several)")
    ap.add_argument("--stages", type=float, default=0, help="seconds of future data before a trigger is final: each is sent "
                    "first as preliminary, then final (or, one in twenty, retracted); coincidences grow, then are final (0: each sent once, final)")
    ap.add_argument("--shift", default="", help="detectors put on another run's clock, e.g. K1=-3600,G1=-3600 (live:meta shift:<IFO>)")
    ap.add_argument("--blip-trains", type=float, default=0, help="trains of blips a minute per detector: 3 to 7 blips (Blip or Repeating_Blips "
                    "of the reference), one every 0.25 to 1.2 s, each sent as a trigger of its own (0: none)")
    ap.add_argument("--new-kind", type=float, default=0, help="share of glitches of a kind the reference does not hold, all in one "
                    "place of the map: a refit finds them as a new family to name or dismiss (0: none)")
    ap.add_argument("--family-min", type=int, default=8, help="glitches a group needs to be proposed as a new family at a refit")
    ap.add_argument("--auto-refit", action="store_true", help="refit by itself when that many have come (else only when asked)")
    args = ap.parse_args()
    if args.seed is not None:
        random.seed(args.seed)
    ref = Reference(args.data, args.dataset, args.map, args.field)
    mock = Mock(args, ref)
    mock.cond = asyncio.Condition()
    server = await asyncio.start_server(mock.serve, args.bind, args.port, limit=1 << 22)
    print("Picmap Live mock Redis on %s:%d  (%s, map %s, %d names, %s%s; %s)" % (args.bind, args.port, args.dataset, args.map, len(ref.classes), args.ifos, ", password" if args.password else "",
          "%d real glitch strips" % len(mock.strips) if mock.strips else "drawn stand-in glitches: run fetch_strips.py for real ones"), flush=True)
    async with server:
        await asyncio.gather(server.serve_forever(), mock.run())


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass
