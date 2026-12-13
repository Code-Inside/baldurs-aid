"""Minimaler Leser fuer Infinity-Engine-Dateien (BG2:EE): KEY/BIFF, TLK, BAM V1/BAMC."""
import os
import struct
import zlib

# Spielordner: Umgebungsvariable BG2EE_PATH, sonst der Steam-Standardpfad
GAME = os.environ.get("BG2EE_PATH", r"C:\Program Files (x86)\Steam\steamapps\common\Baldur's Gate II Enhanced Edition")

TYPES = {
    0x001: "BMP", 0x004: "WAV", 0x3E8: "BAM", 0x3E9: "WED", 0x3EA: "CHU", 0x3EB: "TIS",
    0x3EC: "MOS", 0x3ED: "ITM", 0x3EE: "SPL", 0x3EF: "BCS", 0x3F0: "IDS", 0x3F1: "CRE",
    0x3F2: "ARE", 0x3F3: "DLG", 0x3F4: "2DA", 0x3F5: "GAM", 0x3F6: "STO", 0x3F7: "WMP",
    0x3F8: "EFF", 0x3FB: "VVC", 0x3FC: "VEF", 0x3FD: "PRO", 0x404: "PVRZ",
}
EXT = {v: k for k, v in TYPES.items()}


class Game:
    def __init__(self, root=GAME, lang="de_DE"):
        self.root = root
        self.lang = lang
        self.res = {}  # (NAME, type) -> (bif index, file index)
        self.bifs = []
        self._bifcache = {}
        self._tlk = None
        with open(os.path.join(root, "chitin.key"), "rb") as f:
            d = f.read()
        nbif, nres, obif, ores = struct.unpack_from("<IIII", d, 8)
        for i in range(nbif):
            _len, onam, lnam, _loc = struct.unpack_from("<IIHH", d, obif + 12 * i)
            self.bifs.append(d[onam:onam + lnam].rstrip(b"\0").decode("latin1").replace("\\", "/"))
        for i in range(nres):
            name, typ, loc = struct.unpack_from("<8sHI", d, ores + 14 * i)
            name = name.rstrip(b"\0").decode("latin1").upper()
            self.res[(name, typ)] = (loc >> 20, loc & 0x3FFF)

    def names(self, ext):
        t = EXT[ext]
        return sorted(n for (n, ty) in self.res if ty == t)

    def has(self, name, ext):
        return (name.upper(), EXT[ext]) in self.res or os.path.exists(
            os.path.join(self.root, "override", f"{name}.{ext}"))

    def _bif(self, idx):
        if idx not in self._bifcache:
            with open(os.path.join(self.root, self.bifs[idx]), "rb") as f:
                d = f.read()
            assert d[:8] == b"BIFFV1  ", d[:8]
            nfiles, _ntis, off = struct.unpack_from("<III", d, 8)
            table = {}
            for i in range(nfiles):
                loc, o, size, _typ, _u = struct.unpack_from("<IIIHH", d, off + 16 * i)
                table[loc & 0x3FFF] = (o, size)
            self._bifcache[idx] = (d, table)
        return self._bifcache[idx]

    def get(self, name, ext):
        ov = os.path.join(self.root, "override", f"{name}.{ext}")
        if os.path.exists(ov):
            with open(ov, "rb") as f:
                return f.read()
        key = (name.upper(), EXT[ext])
        if key not in self.res:
            return None
        bif, idx = self.res[key]
        d, table = self._bif(bif)
        o, size = table[idx]
        return d[o:o + size]

    def string(self, strref):
        if self._tlk is None:
            with open(os.path.join(self.root, "lang", self.lang, "dialog.tlk"), "rb") as f:
                self._tlk = f.read()
        d = self._tlk
        count, base = struct.unpack_from("<II", d, 10)
        if strref < 0 or strref >= count:
            return ""
        o, ln = struct.unpack_from("<II", d, 18 + 26 * strref + 18)
        return d[base + o:base + o + ln].decode("utf-8", "replace")


class Bam:
    """BAM V1 (auch BAMC). frames: Liste (w, h, cx, cy, pixelbytes); cycles: Listen von Frame-Indizes."""

    def __init__(self, data):
        if data[:8] == b"BAMCV1  ":
            data = zlib.decompress(data[12:])
        if data[:8] != b"BAM V1  ":
            raise ValueError("kein BAM V1: %r" % data[:8])
        nfr, ncy, rle_col, ofr, opal, olut = struct.unpack_from("<HBBIII", data, 8)
        self.palette = [struct.unpack_from("<BBBB", data, opal + 4 * i) for i in range(256)]  # BGRA
        self.transparent = 0
        for i, (b, g, r, _a) in enumerate(self.palette):
            if (r, g, b) == (0, 255, 0):
                self.transparent = i
                break
        self.frames = []
        for i in range(nfr):
            w, h, cx, cy, off = struct.unpack_from("<HHhhI", data, ofr + 12 * i)
            raw = off & 0x80000000
            off &= 0x7FFFFFFF
            n = w * h
            if raw:
                px = data[off:off + n]
            else:
                out = bytearray()
                p = off
                while len(out) < n and p < len(data):
                    c = data[p]
                    p += 1
                    if c == rle_col and p < len(data):
                        out += bytes([c]) * (data[p] + 1)
                        p += 1
                    else:
                        out.append(c)
                px = bytes(out[:n])
            px = px + bytes([self.transparent]) * (n - len(px))
            self.frames.append((w, h, cx, cy, px))
        ocy = ofr + 12 * nfr
        self.cycles = []
        for i in range(ncy):
            cnt, start = struct.unpack_from("<HH", data, ocy + 4 * i)
            idx = [struct.unpack_from("<H", data, olut + 2 * (start + k))[0] for k in range(cnt)]
            self.cycles.append([x for x in idx if x != 0xFFFF])

    def rgba(self, frame_index, blended=False):
        """Frame als PIL-Bild. blended=True: Helligkeit wird Alpha (additive Zaubereffekte)."""
        from PIL import Image
        w, h, cx, cy, px = self.frames[frame_index]
        if w == 0 or h == 0:
            return Image.new("RGBA", (1, 1), (0, 0, 0, 0)), 0, 0
        lut = []
        for i, (b, g, r, a) in enumerate(self.palette):
            if i == self.transparent:
                lut.append((0, 0, 0, 0))
            elif blended:
                lut.append((r, g, b, max(r, g, b)))
            else:
                lut.append((r, g, b, a if a else 255))
        buf = bytearray(w * h * 4)
        for i, p in enumerate(px):
            buf[4 * i:4 * i + 4] = bytes(lut[p])
        return Image.frombytes("RGBA", (w, h), bytes(buf)), cx, cy
