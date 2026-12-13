"""Rendert Zauber aus BG2:EE als animiertes WebP + GIF: Magier wirkt den Zauber, danach der Effekt an der Figur.

Aufruf:  python render.py [SPWI408 SPWI611 ...]
"""
import os
import re
import struct
import sys

from PIL import Image

from ie import Bam, Game

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")
SIZE = (220, 220)          # Leinwand in Spielpixeln
ORIGIN = (110, 165)        # Fusspunkt der Figur
SCALE = 2
BG = (24, 26, 32, 255)     # Hintergrund fuer GIF (kann keine Teiltransparenz)
CAST_FRAMES = 30           # Laenge der Wirk-Phase
GLOW_HEIGHT = 38           # Zauberglanz sitzt auf Hoehe der Haende
# Farbverlaeufe der Figur (wie Edwin): Metall, Nebenfarbe, Hauptfarbe, Haut, Leder, Ruestung, Haar
FIGURE_COLORS = (25, 81, 126, 12, 98, 113, 2)

# SPL-Header "casting graphics" -> Zauberglanz der Schule
CAST_GLOW = {9: "CGNECROM", 10: "CGALTERA", 11: "CGENCHAN", 12: "CGABJURA",
             13: "CGILLUSI", 14: "CGCONJUR", 15: "CGINVOCA", 16: "CGDIVINA"}
# Effekte, die die Engine fest mit einem Opcode verknuepft (stehen nicht als Dateiname im Zauber)
HARDCODED = {155: "MINORGLB",   # Kugel der Unverwundbarkeit
             200: "SPTURNI2",   # Zauber zurueckwerfen
             201: "SPMAGGLO",   # Zauberabwehr
             259: "SPMAGGLO"}   # Zauberfalle
# Opcode 141 "Lichteffekt": Treffer-Animation Luft/Erde/Wasser
HIT_BAMS = ("SHAIR", "SHEARTH", "SHWATER")

g = Game()


def rr(b):
    return b.split(b"\0")[0].decode("latin1").upper()


# ---------------------------------------------------------------- Figur

def _gradient(index):
    bmp = g.get("MPALETTE", "BMP")
    off, = struct.unpack_from("<I", bmp, 10)
    w, h = struct.unpack_from("<ii", bmp, 18)
    row = (w * 3 + 3) & ~3
    o = off + (h - 1 - index) * row  # BMP ist von unten nach oben gespeichert
    return [(bmp[o + 3 * i], bmp[o + 3 * i + 1], bmp[o + 3 * i + 2], 255) for i in range(12)]


def _colorize(bam, colors=None):
    """Ersetzt die Platzhalter-Palette der Figur.

    4..87: sieben 12er-Verlaeufe. 88..255: 8er-Bloecke, jeder eine Mischung zweier Verlaeufe;
    welche zwei, wird aus den Platzhalterfarben selbst abgeleitet.
    """
    place = list(bam.palette)
    real = [_gradient(c) for c in (colors or FIGURE_COLORS)]
    base = [place[4 + s * 12:16 + s * 12] for s in range(7)]
    for s in range(7):
        bam.palette[4 + s * 12:16 + s * 12] = real[s]
    for blk in range(88, 256, 8):
        best = None
        for a in range(7):
            for b in range(a, 7):
                err = 0
                for j in range(8):
                    if blk + j > 255:
                        break
                    for ch in range(3):
                        mix = (base[a][1 + j][ch] + base[b][1 + j][ch]) / 2
                        err += abs(place[blk + j][ch] - mix)
                if best is None or err < best[0]:
                    best = (err, a, b)
        _, a, b = best
        for j in range(8):
            if blk + j > 255:
                break
            ca, cb = real[a][1 + j], real[b][1 + j]
            bam.palette[blk + j] = tuple((ca[ch] + cb[ch]) // 2 for ch in range(3)) + (255,)
    bam.palette[1] = (0, 0, 0, 110)  # Schatten halbtransparent


_fig_cache = {}


def figure(name, cycle, colors=None):
    key = (name, cycle, colors)
    if key not in _fig_cache:
        bam = Bam(g.get(name, "BAM"))
        _colorize(bam, colors)
        _fig_cache[key] = [bam.rgba(fi) for fi in bam.cycles[cycle]]
    return _fig_cache[key]


# ---------------------------------------------------------------- Zauber lesen

def read_spell(resref):
    d = g.get(resref, "SPL")
    name = g.string(struct.unpack_from("<I", d, 8)[0])
    castgfx, = struct.unpack_from("<H", d, 0x22)
    level, = struct.unpack_from("<I", d, 0x34)
    oext, next_, ofb = struct.unpack_from("<IHI", d, 0x64)
    info = {"resref": resref, "name": name, "level": level, "glow": CAST_GLOW.get(castgfx),
            "book_icon": rr(d[0x3A:0x42]), "effects": [], "icons": [], "mirror": False, "notes": []}
    if not next_:
        return info
    b = oext + 0x28 * (next_ - 1)  # hoechste Stufe
    nfb, ifb = struct.unpack_from("<HH", d, b + 0x1E)
    info["projectile"], = struct.unpack_from("<H", d, b + 0x26)
    for i in range(nfb):
        f = ofb + 0x30 * (ifb + i)
        op, _tg, _pw, _p1, p2 = struct.unpack_from("<HBBII", d, f)
        res = rr(d[f + 0x14:f + 0x1C])
        eff = None
        if op == 215 and res and (g.has(res, "VVC") or g.has(res, "BAM")):
            eff = res
        elif op in HARDCODED:
            eff = HARDCODED[op]
        elif op == 141:
            eff = HIT_BAMS[p2 % 3]
        elif op == 119:
            info["mirror"] = True
        elif op == 142 and p2 not in info["icons"]:
            info["icons"].append(p2)
        if eff and eff not in info["effects"]:
            info["effects"].append(eff)
    return info


def load_vvc(name):
    """Effekt mit Darstellungsoptionen. Faellt auf ein nacktes BAM zurueck."""
    d = g.get(name, "VVC")
    if d is None:
        return {"name": name, "bam": Bam(g.get(name, "BAM")), "blended": True, "translucent": False,
                "x": 0, "y": 1, "z": 0, "loop": name in HARDCODED.values()}
    disp, = struct.unpack_from("<H", d, 0x18)
    seq, = struct.unpack_from("<I", d, 0x20)
    x, y = struct.unpack_from("<ii", d, 0x28)
    z, = struct.unpack_from("<i", d, 0x4C)
    return {"name": name, "bam": Bam(g.get(rr(d[8:16]), "BAM")),
            "blended": bool(disp & 0x08), "translucent": bool(disp & 0x02),
            "x": x, "y": y, "z": z, "loop": bool(seq & 1) or name in HARDCODED.values()}


# ---------------------------------------------------------------- Zeichnen

def paste(canvas, img, cx, cy, at):
    layer = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    layer.paste(img, (at[0] - cx, at[1] - cy))
    return Image.alpha_composite(canvas, layer)


def faded(img, factor):
    img = img.copy()
    img.putalpha(img.getchannel("A").point(lambda a: int(a * factor)))
    return img


def glow_frame(bam, t):
    """Zauberglanz: Zyklus 0 = Aufbau, 1 = Schleife, 2 = Ausklang."""
    start, loop, end = bam.cycles[0], bam.cycles[1], bam.cycles[2]
    if t < len(start):
        return start[t]
    if t >= CAST_FRAMES - len(end):
        return end[t - (CAST_FRAMES - len(end))]
    return loop[(t - len(start)) % len(loop)]


def render_spell(resref):
    sp = read_spell(resref)
    vv = [load_vvc(e) for e in sp["effects"]]
    glow = Bam(g.get(sp["glow"], "BAM")) if sp["glow"] else None
    cast = figure("CHMW1CA", 0)
    stand = figure("CHMW1G1", 9)
    eff_len = max([30] + [len(v["bam"].cycles[0]) for v in vv])
    frames = []
    for t in range(CAST_FRAMES + eff_len):
        casting = t < CAST_FRAMES
        e = t - CAST_FRAMES
        canvas = Image.new("RGBA", SIZE, (0, 0, 0, 0))
        img, cx, cy = cast[min(t, len(cast) - 1)] if casting else stand[(e // 2) % len(stand)]
        layers = [(0, img, cx, cy, ORIGIN)]
        if not casting and sp["mirror"]:
            for dx, dy in ((-26, -6), (24, -4), (-10, 10), (14, 8)):
                layers.append((dy, faded(img, 0.55), cx, cy, (ORIGIN[0] + dx, ORIGIN[1] + dy)))
        if casting and glow:
            gi, gx, gy = glow.rgba(glow_frame(glow, t), blended=True)
            layers.append((1, gi, gx, gy, (ORIGIN[0], ORIGIN[1] - GLOW_HEIGHT)))
        if not casting:
            for v in vv:
                cyc = v["bam"].cycles[0]
                if e >= len(cyc) and not v["loop"]:
                    continue
                vi, vx, vy = v["bam"].rgba(cyc[e % len(cyc)], blended=v["blended"])
                if v["translucent"]:
                    vi = faded(vi, 0.5)
                layers.append((v["y"], vi, vx, vy, (ORIGIN[0] + v["x"], ORIGIN[1] + v["y"] - v["z"])))
        for _y, li, lx, ly, at in sorted(layers, key=lambda l: l[0]):
            canvas = paste(canvas, li, lx, ly, at)
        frames.append(canvas.resize((SIZE[0] * SCALE, SIZE[1] * SCALE), Image.NEAREST))

    slug = re.sub(r"[^a-z0-9]+", "_", sp["name"].lower().replace("ä", "ae").replace("ö", "oe")
                  .replace("ü", "ue").replace("ß", "ss")).strip("_")
    base = os.path.join(OUT, f"{resref.lower()}_{slug}")
    os.makedirs(OUT, exist_ok=True)
    ms = 1000 // 15
    frames[0].save(base + ".webp", save_all=True, append_images=frames[1:], duration=ms, loop=0, lossless=True)
    solid = [Image.alpha_composite(Image.new("RGBA", f.size, BG), f).convert("RGB") for f in frames]
    solid[0].save(base + ".gif", save_all=True, append_images=solid[1:], duration=ms, loop=0)
    icons = [state_icon(i) for i in sp["icons"]]
    for i, ic in zip(sp["icons"], icons):
        ic.save(f"{base}_status{i}.png")
    book = spell_icon(sp["book_icon"])
    if book:
        book.save(base + "_icon.png")
    return sp, solid, icons, book


_statdesc = None


def state_icon(index):
    """Status-Icon am Portrait (Opcode 142). Eigenes BAM laut STATDESC.2DA, sonst STATES.BAM ab Zyklus 65."""
    global _statdesc
    if _statdesc is None:
        _statdesc = {}
        for line in g.get("STATDESC", "2DA").decode("latin1").splitlines()[3:]:
            p = line.split()
            if len(p) >= 3:
                _statdesc[int(p[0])] = p[2]
    own = _statdesc.get(index, "****")
    if own != "****" and g.has(own, "BAM"):
        bam = Bam(g.get(own, "BAM"))
        img = bam.rgba(bam.cycles[0][0])[0]
    else:
        bam = Bam(g.get("STATES", "BAM"))
        img = bam.rgba(bam.cycles[index + 65][0])[0]
    return img.resize((img.width * 3, img.height * 3), Image.NEAREST)


def spell_icon(name):
    d = g.get(name, "BAM")
    if d is None:
        return None
    bam = Bam(d)
    return bam.rgba(bam.cycles[0][0])[0]


if __name__ == "__main__":
    spells = sys.argv[1:] or ["SPWI408", "SPWI611", "SPWI701", "SPWI602", "SPWI212", "SPWI902"]
    cell = (SIZE[0] * SCALE, SIZE[1] * SCALE)
    sheet = Image.new("RGB", (cell[0] * len(spells), cell[1] * 3 + 50), BG[:3])
    for i, s in enumerate(spells):
        sp, fr, icons, book = render_spell(s)
        e = len(fr) - CAST_FRAMES
        for row, t in enumerate((CAST_FRAMES // 2, CAST_FRAMES + e // 4, CAST_FRAMES + e * 3 // 4)):
            sheet.paste(fr[t], (i * cell[0], row * cell[1]))
        x = i * cell[0] + 8
        for ic in ([book] if book else []) + icons:
            sheet.paste(ic, (x, cell[1] * 3 + 6), ic)
            x += ic.width + 8
        print(s, sp["name"], "| Glanz:", sp["glow"], "| Effekte:", sp["effects"],
              "| Spiegelbilder" if sp["mirror"] else "", "| Status-Icons:", sp["icons"], "|", len(fr), "Frames")
    sheet.save(os.path.join(OUT, "_vorschau.png"))
