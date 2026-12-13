"""Baut den Prototyp: Szenen (Sprite-Sheets) + Zauberdaten fuer die Web-App in site/.

Aufruf:  python build.py                        (alle regulaeren Zauber)
         python build.py --klein                (nur die handverlesene Liste SPELLS)
         python build.py "Magisches Geschoss"   (nur diese Zauber neu bauen: deutscher oder englischer Name, auch ungefaehr,
                                                 oder Kuerzel wie SPWI112; mehrere moeglich)

Ablage je Zauber (Typ / Grad / englischer Name):
  site/assets/spells/arcane/1/magic-missile/   sheet.webp, preview.webp, thumb.webp, icon.png   (erzeugt)
  fixes/arcane/1/magic-missile.json            Korrekturen von Hand (optional), Schluessel siehe load_fix()
  zauber-index.tsv                             Kuerzel, Namen, Ordner, Szene - zum Nachschlagen
"""
import difflib
import json
import math
import os
import re
import struct
import sys
import time
import traceback

from PIL import Image, ImageDraw, ImageOps

from ie import Bam, Game
from render import (CAST_FRAMES, CAST_GLOW, GLOW_HEIGHT, faded, figure, g, glow_frame, load_vvc,
                    read_spell, rr, spell_icon, state_icon, _colorize)

ROOT = os.path.dirname(os.path.abspath(__file__))
SITE = os.path.join(ROOT, "site")
ASSETS = os.path.join(SITE, "assets")

SPELLS = ["SPWI112", "SPWI212", "SPWI303", "SPWI304", "SPWI408", "SPWI513", "SPWI602", "SPWI611",
          "SPWI620", "SPWI701", "SPWI812", "SPWI909",
          # Priester: Kleriker und Druiden gemischt
          "SPPR101", "SPPR103", "SPPR107", "SPPR111", "SPPR303", "SPPR319", "SPPR503", "SPPR506",
          "SPPR517", "SPPR603", "SPPR605", "SPPR710",
          # fest eingebaute Flaecheneffekte, Skelette, Blitz
          "SPWI215", "SPPR105", "SPPR301", "SPPR302", "SPPR313"]
SPECIAL = {"SPWI909": "timestop"}
ENEMY_COLORS = (30, 60, 54, 12, 23, 30, 3)    # Gegnerfiguren: anders gefaerbte Magier
ENEMY2_COLORS = (27, 39, 58, 14, 23, 66, 0)
NO_TRAVEL = {"STNKCLDT", ""}                   # Platzhalter-Geschoss der Engine, im Spiel unsichtbar
FALLBACK_PROJECTILE = {72: "SPMAGMIS"}         # steht nicht in PROJECTL.IDS (fest eingebaut)
COLS = 10
CLERIC_COLORS = (30, 47, 84, 12, 23, 30, 3)    # Priester-Figur (Kleriker in Ruestung)
CASTER = {"model": "CHMW1", "colors": None}    # wird je Zauber gesetzt: Magier oder Kleriker
# Flaecheneffekte, die die Engine fest mit dem Explosionstyp des Geschosses verknuepft (FIREBALL.IDS)
HARD_AREA = {4: ("tiles", ["SPGREAAI", "SPGREACI"]), 5: ("tiles", ["WEBC"]), 9: ("tiles", ["SPENTAAI", "SPENTACI"]),
             12: ("pillars", ["SPHLYSMT", "SPHLYSM2", "SPHLYSM3"]), 13: ("pillars", ["SPUNHBLT", "SPUNHBL2", "SPUNHBL3"])}
HARD_AREA.update({3: ("rain", ["SPICESTM"]), 6: ("rain", ["SPMETSWM"])})   # Eissturm, Meteorschwarm / Feuersturm
CONE_BAM = {"CONECOLD": "SPCCOLDL", "BURNHAND": "SPFLAMES"}  # Kegel: Grafik fest in der Engine, hier von Hand zugeordnet
HIT_PROJECTILE = {84: "CALLLIGH"}              # Geschoss ohne Flug: Effekt schlaegt direkt am Ziel ein (Blitz)
LANGS = {"de": "de_DE", "en": "en_US"}       # Sprache der Web-App -> Sprachordner des Spiels

SCHOOLS = {9: "necromancy", 10: "alteration", 11: "enchantment", 12: "abjuration",
           13: "illusion", 14: "conjuration", 15: "invocation", 16: "divination"}
_games = {}


def tr(strref):
    """Text aus dem Spiel in allen Sprachen der Web-App."""
    out = {}
    for lang, folder in LANGS.items():
        if lang not in _games:
            _games[lang] = Game(lang=folder)
        out[lang] = _games[lang].string(strref)
    return out


# ---------------------------------------------------------------- Daten lesen

def projectile_ids():
    ids = {}
    for line in g.get("PROJECTL", "IDS").decode("latin1").splitlines():
        p = line.split()
        if len(p) == 2:
            try:
                ids[int(p[0], 0)] = p[1].upper()
            except ValueError:
                pass
    return ids


PROJ = projectile_ids()


def read_pro(number):
    """Geschoss-Nummer aus dem Zauber -> dict (oder None, wenn kein sichtbares Geschoss)."""
    if number in FALLBACK_PROJECTILE:
        return {"bam": FALLBACK_PROJECTILE[number], "area": False, "assumed": True}
    name = PROJ.get(number - 1)
    d = g.get(name, "PRO") if name else None
    if d is None:
        return None
    typ, = struct.unpack_from("<H", d, 8)
    p = {"name": name, "bam": rr(d[0x104:0x10C]), "area": typ == 3 and len(d) >= 0x300, "assumed": False}
    if p["area"]:
        p["expl"] = d[0x217]
        p["cone"], = struct.unpack_from("<H", d, 0x224)
        p["radius"], = struct.unpack_from("<H", d, 0x206)
        p["vvc"] = rr(d[0x21C:0x224])
        if p["vvc"] and not (g.has(p["vvc"], "BAM") or g.has(p["vvc"], "VVC")):   # z. B. SPCOMEX -> SPCOMEX1 / SPCOMEXP
            p["vvc"] = next((p["vvc"] + x for x in ("1", "P") if g.has(p["vvc"] + x, "VVC") or g.has(p["vvc"] + x, "BAM")), "")
        p["spread"] = rr(d[0x228:0x230])
        p["ring"] = rr(d[0x230:0x238])
    return p


def spell_details(resref):
    sp = read_spell(resref)
    d = g.get(resref, "SPL")
    castgfx, = struct.unpack_from("<H", d, 0x22)
    sp["school"] = SCHOOLS.get(castgfx, "none")
    sp["name_ref"], = struct.unpack_from("<I", d, 8)
    sp["sectype"] = d[0x27]
    excl, = struct.unpack_from("<I", d, 0x1E)  # Ausschluss-Flags: Bit 30 = nicht fuer Kleriker, Bit 31 = nicht fuer Druiden
    sp["classes"] = [c for c, bit in (("cleric", 0x40000000), ("druid", 0x80000000)) if not excl & bit]
    sp["desc_ref"], = struct.unpack_from("<I", d, 0x50)
    oext, n, ofb = struct.unpack_from("<IHI", d, 0x64)
    b = oext + 0x28 * (n - 1)
    sp["target"] = d[b + 0x0C]
    sp["range"], = struct.unpack_from("<H", d, b + 0x0E)
    sp["cast_time"], = struct.unpack_from("<H", d, b + 0x12)
    nfb, ifb = struct.unpack_from("<HH", d, b + 0x1E)
    sp["summons"], sp["at_point"], sp["dispellable"] = [], [], False
    sp["center"], sp["blur"], sp["fixed"] = [], False, False
    tables, subs = [], []
    for i in range(nfb):
        f = ofb + 0x30 * (ifb + i)
        op, _tg, _pw, _p1, p2 = struct.unpack_from("<HBBII", d, f)
        res = rr(d[f + 0x14:f + 0x1C])
        sp["dispellable"] = sp["dispellable"] or bool(d[f + 0x0D] & 1)
        if op == 215 and p2 == 1:
            sp["at_point"].append(res)
        cre = None
        if op == 67:
            cre = res
        elif op == 177 and g.has(res, "EFF"):
            e = g.get(res, "EFF")
            eop, = struct.unpack_from("<I", e, 0x10)
            eres = rr(e[0x30:0x38])
            if eop == 67:
                cre = eres
            elif eop == 215 and eres not in sp["effects"] and (g.has(eres, "BAM") or g.has(eres, "VVC")):
                sp["effects"].append(eres)      # Effekt am Ziel, nur fuer bestimmte Kreaturen (z. B. Festhalten)
            elif eop == 127:
                tables.append((struct.unpack_from("<I", e, 0x20)[0], eres))
        elif op == 127:
            tables.append((p2, res))
        elif op in (146, 148, 326) and res != resref and g.has(res, "SPL") and res not in subs:
            subs.append(res)                    # der Zauber wirkt einen Unterzauber
        if cre and g.has(cre, "CRE") and cre not in [s["cre"] for s in sp["summons"]]:
            c = g.get(cre, "CRE")
            anim, = struct.unpack_from("<I", c, 0x28)
            sp["summons"].append({"cre": cre, "name_ref": struct.unpack_from("<I", c, 8)[0],
                                  "prefix": anim_prefix(anim), "colors": tuple(c[0x2C:0x33])})
    for p2, res in tables:                      # Monster/Tiere herbeirufen: Kreatur aus der Tabelle
        for cre in summon_table(p2, res):
            c = g.get(cre, "CRE")
            pre = anim_prefix(struct.unpack_from("<I", c, 0x28)[0])
            if pre and creature_frames(pre) and not sp["summons"]:
                sp["summons"].append({"cre": cre, "name_ref": struct.unpack_from("<I", c, 8)[0], "prefix": pre,
                                      "colors": tuple(c[0x2C:0x33])})
    if not sp["effects"] and not sp["summons"]:  # nichts Eigenes zu sehen: Unterzauber uebernehmen
        for sub in subs[:3]:
            s2 = read_spell(sub)
            sp["effects"] += [e for e in s2["effects"] if e not in sp["effects"]]
            sp["icons"] += [i for i in s2["icons"] if i not in sp["icons"]]
            sp["mirror"] = sp["mirror"] or s2["mirror"]
            if s2.get("projectile", 0) > 1 and sp.get("projectile", 0) <= 1:
                sp["projectile"] = s2["projectile"]
    fix = load_fix(sp)
    if fix:
        sp["fixed"] = True
        for k in ("effects", "center", "mirror", "blur", "icons"):
            if k in fix:
                sp[k] = fix[k]
        sp["fix_note"] = fix.get("note")
    sp["pro"] = read_pro(sp.get("projectile", 0))
    if fix.get("projectile"):
        sp["pro"] = {**(sp["pro"] or {"area": False}), "bam": fix["projectile"], "assumed": True}
    if sp.get("projectile") in HIT_PROJECTILE:
        sp["effects"].append(HIT_PROJECTILE[sp["projectile"]])
        sp["hit_assumed"] = True
    sp["glow_color"] = glow_color(sp["glow"]) if sp["glow"] else None
    sp["tint"] = tuple(int(sp["glow_color"][i:i + 2], 16) for i in (1, 3, 5)) if sp["glow_color"] else None
    if resref in SPECIAL:
        sp["scene"] = "special"
    elif sp["summons"]:
        sp["scene"] = "summon"
    elif sp["pro"] and sp["pro"]["area"]:
        sp["scene"] = "area"
    elif sp["target"] in (5, 7):
        sp["scene"] = "self"
    else:
        sp["scene"] = "single"
    sp["around_self"] = sp["scene"] == "area" and sp["target"] in (5, 7)
    if fix.get("scene") in BUILDERS:
        sp["scene"] = fix["scene"]
    return sp


def slugify(text):
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-")


_dirs = {}


def spell_dir(sp):
    """Ablage des Zaubers: Typ/Grad/englischer-name, z. B. arcane/1/magic-missile."""
    if sp["resref"] not in _dirs:
        rel = "%s/%d/%s" % ("arcane" if sp["resref"].startswith("SPWI") else "priest", sp["level"],
                            slugify(tr(sp["name_ref"])["en"]) or sp["resref"].lower())
        if rel in _dirs.values():
            rel += "-" + sp["resref"].lower()
        _dirs[sp["resref"]] = rel
    return _dirs[sp["resref"]]


def load_fix(sp):
    """Korrektur von Hand aus fixes/<Typ>/<Grad>/<name>.json. Alle Schluessel optional:
    effects [BAM/VVC am Ziel], center [BAM/VVC in der Flaechenmitte bzw. am Zaubernden], projectile "BAM",
    scene self|single|area|summon, mirror Anzahl Abbilder, blur true, icons [Statusnummern], note "Text"."""
    path = os.path.join(ROOT, "fixes", *spell_dir(sp).split("/")) + ".json"
    return json.load(open(path, encoding="utf-8")) if os.path.exists(path) else {}


def summon_table(p2, res):
    """Kreaturen einer Beschwoerungstabelle (Opcode 127): 2DA direkt genannt oder ueber SMTABLES."""
    name = res
    if not name:
        rows = [l.split() for l in g.get("SMTABLES", "2DA").decode("latin1").splitlines()[3:]]
        row = next((r for r in rows if len(r) > 1 and r[0].split("_")[0] == str(p2)), None)
        name = row[1].upper() if row else ""
        if not g.has(name, "2DA"):
            name = name.replace("MSUMMO", "MONSUM0").replace("ASUMMO", "ANISUM0")
    d = g.get(name, "2DA") if name else None
    if d is None:
        return []
    cres = [l.split()[1].upper() for l in d.decode("latin1").splitlines()[3:] if len(l.split()) > 1]
    return [c for c in cres if g.has(c, "CRE")]


def anim_prefix(anim_id):
    """Animations-ID der Kreatur -> BAM-Praefix aus der zugehoerigen INI."""
    key = ("%04X" % anim_id, 0x802)
    if key not in g.res:
        return None
    bif, idx = g.res[key]
    d, table = g._bif(bif)
    o, size = table[idx]
    ini = d[o:o + size].decode("latin1")
    m = re.search(r"resref=(\w+)", ini)
    FALSE_COLOR[m.group(1).upper() if m else None] = bool(re.search(r"false_color=1|\[monster_layered\]|\[character", ini))
    return m.group(1).upper() if m else None


FALSE_COLOR = {}   # Praefix -> Kreatur nutzt die Platzhalter-Palette und wird mit den Farben der CRE eingefaerbt


def counters():
    """Welche Zauber entfernen welche Schutzklasse (Opcode 221/230)? -> {sectype: [(maxlevel, name)]}"""
    out = {}
    for name in g.names("SPL"):
        if not re.match(r"SP(WI|PR)\d{3}$", name):
            continue
        d = g.get(name, "SPL")
        title, = struct.unpack_from("<I", d, 8)
        oext, n, ofb = struct.unpack_from("<IHI", d, 0x64)
        if not n or not g.string(title):
            continue
        b = oext + 0x28 * (n - 1)
        nfb, ifb = struct.unpack_from("<HH", d, b + 0x1E)
        for i in range(nfb):
            f = ofb + 0x30 * (ifb + i)
            op, _tg, _pw, p1, p2 = struct.unpack_from("<HBBII", d, f)
            if op in (221, 230):
                entry = (p1, title, name)
                if entry not in out.setdefault(p2, []):
                    out[p2].append(entry)
    return out


GENERIC_OPS = {12, 17, 67, 111, 127, 146, 147, 148, 177}  # Schaden, Heilung, Beschwoeren, Waffe erschaffen ...: sagt allein nichts
COSMETIC_OPS = {141, 174, 215, 139, 142, 328, 321, 206, 318, 324, 265, 240, 169, 296, 290, 291, 315, 7, 8, 9, 50, 51, 52,
                61, 66, 140, 184, 187, 282, 330, 335, 336, 327, 269, 271, 273, 23, 161}


def spell_features(name):
    """Was der Zauber spieltechnisch tut: Menge der Effekt-Opcodes (ohne Optik)."""
    d = g.get(name, "SPL")
    oext, n, ofb = struct.unpack_from("<IHI", d, 0x64)
    out = set()
    if not n:
        return out
    b = oext + 0x28 * (n - 1)
    nfb, ifb = struct.unpack_from("<HH", d, b + 0x1E)
    for i in range(nfb):
        f = ofb + 0x30 * (ifb + i)
        op, _tg, _pw, _p1, p2 = struct.unpack_from("<HBBII", d, f)
        res = rr(d[f + 0x14:f + 0x1C])
        if op == 177 and g.has(res, "EFF"):
            e = g.get(res, "EFF")
            op, = struct.unpack_from("<I", e, 0x10)
            p2, = struct.unpack_from("<I", e, 0x20)
        if op in COSMETIC_OPS:
            continue
        if 33 <= op <= 37:
            out.add(("saves", 0))
        else:
            out.add((op, p2 if op in (101, 267) else 0))
    return out


def related():
    """Querverweise arkan <-> Priester: gleicher Name ("twin") oder sehr aehnliche Wirkung ("similar")."""
    spells = {}
    for name in g.names("SPL"):
        if not re.match(r"SP(WI|PR)\d{3}$", name) or int(name[5:]) >= 50:
            continue
        d = g.get(name, "SPL")
        ref, = struct.unpack_from("<I", d, 8)
        level, = struct.unpack_from("<I", d, 0x34)
        if g.string(ref) and int(name[4]) == level:
            spells[name] = (ref, g.string(ref), level, spell_features(name))
    out = {}
    for a, (_ra, na, la, fa) in spells.items():
        found = []
        for b, (rb, nb, lb, fb) in spells.items():
            if a[:4] == b[:4]:
                continue
            if na == nb:
                found.append((0, 0, b, rb, "twin"))
                continue
            if not fa or not fb or fa <= GENERIC_OPS_SET or fb <= GENERIC_OPS_SET:
                continue
            inter = len(fa & fb)
            jac = inter / len(fa | fb)
            if jac == 1 or (jac >= 0.75 and inter >= 3):
                found.append((1, abs(la - lb), b, rb, "similar"))
        found.sort()
        if any(f[4] == "twin" for f in found):
            found = [f for f in found if f[4] == "twin"]
        out[a] = [(b, rb, kind) for _o, _d, b, rb, kind in found[:2]]
    return out


GENERIC_OPS_SET = {(op, 0) for op in GENERIC_OPS}


# ---------------------------------------------------------------- Bausteine

def mirrored(frame):
    img, cx, cy = frame
    return ImageOps.mirror(img), img.width - cx, cy


def actor_frames(kind, direction, colors=None):
    """direction 0=S, 4=W, 8=N; negative Werte = gespiegelt (Blick nach Osten)."""
    mir = direction < 0
    d = abs(direction)
    model, colors = (CASTER["model"], CASTER["colors"]) if colors is None else ("CHMW1", colors)
    fr = figure(model + "CA", d, colors) if kind == "cast" else figure(model + "G1", 9 + d, colors)
    return [mirrored(f) for f in fr] if mir else fr


def creature_frames(prefix, direction=0, colors=None):
    """Stehende Kreatur (aufgeteilte BAMs: G1, G11..G15; manche mit Zusatzziffer 1)."""
    for suffix in ("G1", "G11", "G12", "G13", "G14", "G15", "1G1"):
        d = g.get(prefix + suffix, "BAM")
        if d is None:
            continue
        bam = Bam(d)
        if colors and FALSE_COLOR.get(prefix):
            _colorize(bam, colors)
        bam.palette[1] = (0, 0, 0, 110)  # Schatten halbtransparent
        if len(bam.cycles) > 9 + direction:
            cyc = bam.cycles[9 + direction]
            if cyc and bam.frames[cyc[0]][0] > 1:
                return [bam.rgba(fi) for fi in cyc]
    d = g.get(prefix + "SD", "BAM")  # Icewind-Dale-Format (z. B. Skelette): SD = stehen
    if d is not None:
        bam = Bam(d)
        bam.palette[1] = (0, 0, 0, 110)
        return [bam.rgba(fi) for fi in bam.cycles[0]]
    return []


HIT_HEIGHT = {"SHAIR": 0, "SHEARTH": 58, "SHWATER": 58}  # Luft steigt vom Boden auf, die anderen fallen


def tinted(img, color):
    """Graustufen-Effekt in der Farbe der Zauberschule einfaerben (Helligkeit bleibt)."""
    top = max(color) or 1
    r, g_, b, a = img.split()
    lum = ImageOps.grayscale(img.convert("RGB"))
    ch = [lum.point(lambda v, c=c: min(255, int(v * (0.35 + 0.65 * c / top)))) for c in color]
    return Image.merge("RGBA", (*ch, a))


def effect_frames(name, tint=None):
    """Effekt als Liste (img, cx, cy) + Flags. Nacktes BAM mit wenigen Zyklen: alle hintereinander."""
    v = load_vvc(name)
    if name in HIT_HEIGHT:
        v["z"] = HIT_HEIGHT[name]
    bam = v["bam"]
    idx = bam.cycles[0]
    if g.get(name, "VVC") is None and 1 < len(bam.cycles) <= 4:
        idx = [fi for c in bam.cycles if len(c) > 1 for fi in c]
    frames = []
    for fi in idx:
        img, cx, cy = bam.rgba(fi, blended=v["blended"])
        if v["translucent"]:
            img = faded(img, 0.5)
        if tint and name in HIT_HEIGHT:
            img = tinted(img, tint)
        frames.append((img, cx, cy))
    v["frames"] = frames
    return v


def gray(frame):
    img, cx, cy = frame
    a = img.getchannel("A")
    out = ImageOps.grayscale(img.convert("RGB")).convert("RGBA")
    out.putalpha(a)
    return out, cx, cy


class Scene:
    def __init__(self, w, h):
        self.w, self.h = w, h
        self.frames = []
        self.phases = []

    def phase(self, label):
        self.phases.append({"label": label, "start": len(self.frames)})

    def add(self, layers, overlay=None):
        canvas = Image.new("RGBA", (self.w, self.h), (0, 0, 0, 0))
        if overlay is not None:
            canvas = Image.alpha_composite(canvas, overlay)
        for _y, frame, at in sorted(layers, key=lambda l: l[0]):
            img, cx, cy = frame
            layer = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
            layer.paste(img, (int(at[0] - cx), int(at[1] - cy)))
            canvas = Image.alpha_composite(canvas, layer)
        self.frames.append(canvas)


def cast_phase(sc, sp, caster, direction, others):
    """Wirk-Phase: Figur zaubert, Zauberglanz der Schule. others(t) liefert weitere Ebenen."""
    glow = Bam(g.get(sp["glow"], "BAM")) if sp["glow"] else None
    cast = actor_frames("cast", direction)
    sc.phase("cast")
    for t in range(CAST_FRAMES):
        layers = [(caster[1], cast[min(t, len(cast) - 1)], caster)] + others(t)
        if glow:
            layers.append((caster[1] + 1, glow.rgba(glow_frame(glow, t), blended=True),
                           (caster[0], caster[1] - GLOW_HEIGHT)))
        sc.add(layers)


def fx_layers(effects, e, at):
    """Ebenen fuer eine Effektliste zum Zeitpunkt e (Frames seit Effektbeginn)."""
    out = []
    for v in effects:
        fr = v["frames"]
        if not fr or (e >= len(fr) and not v["loop"]):
            continue
        out.append((at[1] + v["y"], fr[e % len(fr)], (at[0] + v["x"], at[1] + v["y"] - v["z"])))
    return out


def travel_phase(sc, pro, start, end, base, steps=12):
    bam = Bam(g.get(pro["bam"], "BAM"))
    cyc = bam.cycles[4 if len(bam.cycles) >= 5 else 0]  # 0=Sueden ... 4=Westen; gespiegelt = Osten
    sc.phase("travel")
    for t in range(steps):
        k = (t + 1) / steps
        pos = (start[0] + (end[0] - start[0]) * k, start[1] + (end[1] - start[1]) * k)
        fr = mirrored(bam.rgba(cyc[t % len(cyc)], blended=True))
        sc.add(base(t) + [(999, fr, pos)])


# ---------------------------------------------------------------- Szenen

def scene_self(sp):
    sc = Scene(220, 220)
    me = (110, 165)
    stand = actor_frames("stand", 0)
    effects = [effect_frames(e, sp["tint"]) for e in sp["effects"] + sp["center"]]
    for v in effects[len(sp["effects"]):]:
        v["loop"] = True                       # von Hand zugeordnete Dauereffekte laufen weiter
    cast_phase(sc, sp, me, 0, lambda t: [])
    sc.phase("effect")
    n = max([36] + [len(v["frames"]) for v in effects])
    for e in range(n):
        fig = stand[(e // 2) % len(stand)]
        layers = [(me[1], fig, me)] + fx_layers(effects, e, me)
        if sp["mirror"]:
            count = 4 if sp["mirror"] is True else int(sp["mirror"])
            for dx, dy in ((-26, -6), (24, -4), (-10, 10), (14, 8))[:count]:
                layers.append((me[1] + dy, (faded(fig[0], 0.55), fig[1], fig[2]), (me[0] + dx, me[1] + dy)))
        if sp["blur"]:                         # Verschwimmen: flackernde Nachbilder dicht an der Figur
            for k, dx in enumerate((-7, 7, -13)):
                if (e + k) % 3:
                    layers.append((me[1] - 1, (faded(fig[0], 0.35), fig[1], fig[2]), (me[0] + dx, me[1])))
        sc.add(layers)
    return sc


def scene_single(sp):
    sc = Scene(440, 220)
    me, foe = (100, 165), (340, 165)
    stand = actor_frames("stand", -4)
    enemy = actor_frames("stand", 4, ENEMY_COLORS)
    effects = [effect_frames(e, sp["tint"]) for e in sp["effects"]]
    foe_layer = lambda t: [(foe[1], enemy[(t // 2) % len(enemy)], foe)]
    cast_phase(sc, sp, me, -4, foe_layer)
    base = lambda t: [(me[1], stand[(t // 2) % len(stand)], me)] + foe_layer(t)
    if sp["pro"] and sp["pro"]["bam"] not in NO_TRAVEL:
        travel_phase(sc, sp["pro"], (me[0] + 18, me[1] - 36), (foe[0], foe[1] - 32), base)
    sc.phase("hit")
    for e in range(max([30] + [len(v["frames"]) for v in effects])):
        sc.add(base(e) + fx_layers(effects, e, foe))
    return sc


def scene_area(sp):
    sc = Scene(460, 260)
    pro = sp["pro"]
    me, centre = (70, 200), (320, 160)
    foes = [((270, 150), ENEMY_COLORS, 4), ((350, 135), ENEMY2_COLORS, 3), ((335, 195), ENEMY_COLORS, 5)]
    stand = actor_frames("stand", -4)
    enemies = [(pos, actor_frames("stand", d, col)) for pos, col, d in foes]
    foe_layers = lambda t: [(pos[1], fr[(t // 2) % len(fr)], pos) for pos, fr in enemies]
    cone = g.get(CONE_BAM.get(pro.get("name"), ""), "BAM") if pro.get("cone") else None
    if sp["around_self"]:                      # Flaeche um den Zaubernden selbst (z. B. Sonnenfeuer)
        me = (centre[0] - 12, centre[1] + 8)
        stand = actor_frames("stand", 0)
    cast_phase(sc, sp, me, 0 if sp["around_self"] else -4, foe_layers)
    base = lambda t: [(me[1], stand[(t // 2) % len(stand)], me)] + foe_layers(t)
    if pro["bam"] not in NO_TRAVEL and not sp["around_self"]:
        travel_phase(sc, pro, (me[0] + 18, me[1] - 36), (centre[0], centre[1] - 20), base)
    rx = min(pro["radius"] * 0.42, 120)
    ry = rx * 0.72
    area = Image.new("RGBA", (sc.w, sc.h), (0, 0, 0, 0))
    if not cone:
        ImageDraw.Draw(area).ellipse([centre[0] - rx, centre[1] - ry, centre[0] + rx, centre[1] + ry],
                                     outline=(255, 255, 255, 70))
    central = [effect_frames(n) for n in [pro["vvc"], pro["spread"]] + sp["center"]
               if n and (g.has(n, "BAM") or g.has(n, "VVC"))]
    ring = effect_frames(pro["ring"]) if pro["ring"] and g.has(pro["ring"], "BAM") else None
    hits = [effect_frames(e, sp["tint"]) for e in sp["effects"]]
    hard = HARD_AREA.get(pro.get("expl"), (None, []))
    hbams = [Bam(g.get(n_, "BAM")) for n_ in hard[1] if g.has(n_, "BAM")]
    spots = [(centre[0] + math.cos(a) * rx * r, centre[1] + math.sin(a) * ry * r)
             for a, r in ((0.3, .75), (1.2, .5), (2.1, .8), (3.0, .45), (3.9, .8), (4.8, .55), (5.6, .8), (0.9, .15), (2.6, .2), (4.4, .1))]
    sc.phase("impact")
    n = max([44 if (hbams or cone) else 30] + [len(v["frames"]) for v in central + hits] + ([len(ring["frames"]) + 6] if ring else []))
    for e in range(min(n, 50)):
        layers = base(e) + fx_layers(central, e, centre)
        for pos, _fr in enemies:
            layers += fx_layers(hits, e, pos)
        if ring and e < len(ring["frames"]) + 6:
            grow = min(1.0, (e + 1) / 6)
            for i in range(12):
                a = 2 * math.pi * i / 12
                p = (centre[0] + math.cos(a) * rx * grow, centre[1] + math.sin(a) * ry * grow)
                layers.append((p[1], ring["frames"][min(e, len(ring["frames"]) - 1)], p))
        if hbams and hard[0] == "tiles":      # Bodenkacheln: erst Aufbau, dann Schleife
            first, loop = hbams[0].cycles[0], hbams[-1].cycles[0]
            for i, p in enumerate(spots):
                t = e - i % 3
                if t < 0:
                    continue
                glow = hard[1][0] != "WEBC"  # Ranken und Schmiere haben schwarzen Hintergrund (additiv), das Netz nicht
                fr = (hbams[0].rgba(first[t], blended=glow) if (len(hbams) > 1 and t < len(first))
                      else hbams[-1].rgba(loop[t % len(loop)], blended=glow))
                layers.append((p[1] - 40, fr, p))
        if hbams and hard[0] == "rain":       # Brocken fallen nacheinander an wechselnden Stellen
            for i, p in enumerate(spots):
                cyc = hbams[0].cycles[i % len(hbams[0].cycles)]
                t = e - i * 4
                if t >= 0 and t % (len(cyc) + 8) < len(cyc):
                    layers.append((p[1] + 1, hbams[0].rgba(cyc[t % (len(cyc) + 8)], blended=True), p))
        if cone:                              # Kegel: Grafik mehrfach entlang der Linie zum Ziel
            cb = Bam(cone)
            cyc = cb.cycles[4 if len(cb.cycles) >= 5 else 0]
            for i, k in enumerate((0.2, 0.45, 0.7, 0.95)):
                t = e - i * 2
                if 0 <= t < len(cyc) * 2:
                    p = (me[0] + (centre[0] - me[0]) * k, me[1] - 20 + (centre[1] - me[1]) * k + 20)
                    fr = cb.rgba(cyc[t % len(cyc)], blended=True)
                    layers.append((p[1] + 2, mirrored(fr) if len(cb.cycles) >= 5 else fr, p))
        if hbams and hard[0] == "pillars":    # Saeulen: einmalig, versetzt, auf den Zielen und daneben
            for i, p in enumerate([pos for pos, _fr in enemies] + spots[:3]):
                bam = hbams[i % len(hbams)]
                t = e - i * 3
                if 0 <= t < len(bam.cycles[0]):
                    layers.append((p[1] + 1, bam.rgba(bam.cycles[0][t], blended=True), p))
        sc.add(layers, overlay=area)
    return sc


def scene_summon(sp):
    sc = Scene(440, 240)
    me, spot = (100, 180), (320, 175)
    stand = actor_frames("stand", -4)
    portal = [effect_frames(n) for n in sp["at_point"] if g.has(n, "BAM") or g.has(n, "VVC")]
    summon = sp["summons"][-1]
    creature = creature_frames(summon["prefix"], colors=summon.get("colors")) if summon["prefix"] else []
    cast_phase(sc, sp, me, -4, lambda t: [])
    base = lambda t: [(me[1], stand[(t // 2) % len(stand)], me)]
    sc.phase("summon")
    n = max([20] + [len(v["frames"]) for v in portal])
    for e in range(n):
        layers = base(e) + fx_layers(portal, e, spot)
        if creature and e > n // 2:
            img, cx, cy = creature[(e // 2) % len(creature)]
            layers.append((spot[1] - 1, (faded(img, (e - n // 2) / (n - n // 2)), cx, cy), spot))
        sc.add(layers)
    sc.phase("result")
    for e in range(30):
        layers = base(e)
        if creature:
            layers.append((spot[1], creature[(e // 2) % len(creature)], spot))
        sc.add(layers)
    return sc


def scene_timestop(sp):
    """Von Hand nachgestellt: Druckwelle, danach stehen alle ausser dem Zaubernden grau still."""
    sc = Scene(440, 240)
    me = (130, 180)
    foes = [((300, 160), ENEMY_COLORS, 4), ((350, 200), ENEMY2_COLORS, 5)]
    stand = actor_frames("stand", -4)
    walk = [actor_frames("stand", d, col) for _p, col, d in foes]
    foe_layers = lambda t: [(p[1], fr[(t // 2) % len(fr)], p) for (p, _c, _d), fr in zip(foes, walk)]
    cast_phase(sc, sp, me, -4, foe_layers)
    frozen_at = CAST_FRAMES + 6
    frozen = [(p[1], gray(fr[(frozen_at // 2) % len(fr)]), p) for (p, _c, _d), fr in zip(foes, walk)]
    sc.phase("timestop")
    for e in range(16):
        wave = Image.new("RGBA", (sc.w, sc.h), (0, 0, 0, 0))
        r = 12 + e * 26
        dr = ImageDraw.Draw(wave)
        for k, alpha in ((0, 150), (6, 90), (12, 40)):
            dr.ellipse([me[0] - r + k, me[1] - 30 - (r - k) * 0.7, me[0] + r - k, me[1] - 30 + (r - k) * 0.7],
                       outline=(190, 215, 255, max(0, alpha - e * 6)), width=3)
        others = frozen if e >= 6 else foe_layers(CAST_FRAMES + e)
        sc.add([(me[1], stand[(e // 2) % len(stand)], me)] + others, overlay=wave)
    sc.phase("after")
    for e in range(36):
        sc.add([(me[1], stand[(e // 2) % len(stand)], me)] + frozen)
    return sc


BUILDERS = {"self": scene_self, "single": scene_single, "area": scene_area, "summon": scene_summon}


# ---------------------------------------------------------------- Export

def glow_color(name):
    bam = Bam(g.get(name, "BAM"))
    img = bam.rgba(bam.cycles[1][len(bam.cycles[1]) // 2])[0].convert("RGB")
    raw = img.tobytes()
    px = sorted((tuple(raw[i:i + 3]) for i in range(0, len(raw), 3)), key=lambda p: -max(p))[:60]
    r, gr, b = (sum(p[i] for p in px) // len(px) for i in range(3))
    return "#%02x%02x%02x" % (r, gr, b)


def export(sp, sc, removers):
    rel = "assets/spells/" + spell_dir(sp)
    folder = os.path.join(SITE, *rel.split("/"))
    os.makedirs(folder, exist_ok=True)
    os.makedirs(os.path.join(ASSETS, "status"), exist_ok=True)
    n = len(sc.frames)
    rows = (n + COLS - 1) // COLS
    sheet = Image.new("RGBA", (sc.w * COLS, sc.h * rows), (0, 0, 0, 0))
    for i, f in enumerate(sc.frames):
        sheet.paste(f, ((i % COLS) * sc.w, (i // COLS) * sc.h))
    sheet.save(os.path.join(folder, "sheet.webp"), lossless=True)
    # halb so grosses Blatt fuer die Liste: ein Viertel des Speichers, das volle Blatt laedt erst die Detailansicht
    sheet.resize((sheet.width // 2, sheet.height // 2), Image.NEAREST).save(os.path.join(folder, "preview.webp"), lossless=True)
    last = sc.phases[-1]["start"]  # Vorschaubild aus der letzten Phase (Effekt / Einschlag / Ergebnis)
    thumb_frame = min(n - 1, last + max(2, (n - last) // 3))
    sc.frames[thumb_frame].save(os.path.join(folder, "thumb.webp"), lossless=True)
    icons = []
    for i in sp["icons"]:
        state_icon(i).save(os.path.join(ASSETS, "status", f"{i}.png"))
        icons.append(f"assets/status/{i}.png")
    book = spell_icon(sp["book_icon"][:-1] + "B") or spell_icon(sp["book_icon"])
    if book:
        book.save(os.path.join(folder, "icon.png"))
    notes = []
    if any(e in ("SHAIR", "SHEARTH", "SHWATER") for e in sp["effects"]):
        notes.append("hitTint")
    if any(e in ("MINORGLB", "SPTURNI2", "SPMAGGLO") for e in sp["effects"]):
        notes.append("hardcoded")
    if sp["mirror"]:
        notes.append("mirror")
    if (sp["pro"] and sp["pro"].get("assumed")) or sp.get("hit_assumed"):
        notes.append("projectile")
    if sp["pro"] and (sp["pro"].get("expl") in HARD_AREA or (sp["pro"].get("cone") and sp["pro"].get("name") in CONE_BAM)):
        notes.append("hardArea")
    if sp["fixed"]:
        notes.append("handFix")
    visible_pro = sp["pro"] and sp["pro"]["bam"] not in NO_TRAVEL
    if sp["scene"] in ("self", "single") and not (sp["effects"] or sp["center"] or sp["mirror"] or sp["blur"] or visible_pro):
        notes.append("noEffect")
    if sp["scene"] == "area":
        notes.append("area")
    if sp["scene"] == "special":
        notes.append("handmade")
    rem = sorted({(strref, res) for maxlvl, strref, res in removers.get(sp["sectype"], [])
                  if maxlvl >= sp["level"] and res != sp["resref"]}, key=lambda x: x[1])
    removed, seen = [], set()
    for strref, res in rem:
        t = tr(strref)
        if t["de"] not in seen:
            seen.add(t["de"])
            removed.append({**t, "id": res})  # id: Zauberkuerzel, damit die Web-App verlinken kann
    return {
        "id": sp["resref"], "name": tr(sp["name_ref"]), "type": "arcane" if sp["resref"].startswith("SPWI") else "priest",
        "level": sp["level"], "classes": sp["classes"] if sp["resref"].startswith("SPPR") else [], "school": sp["school"], "glowColor": sp["glow_color"],
        "scene": sp["scene"],
        "castTime": sp["cast_time"], "range": sp["range"],
        "protectionClass": sp["sectype"],
        "persistent": bool(sp["icons"] or sp["mirror"] or any(e in ("MINORGLB", "SPTURNI2", "SPMAGGLO")
                                                                for e in sp["effects"])),
        "dispellable": sp["dispellable"],
        "removedBy": removed,
        "summons": [tr(s["name_ref"]) for s in sp["summons"]][-1:],
        "description": tr(sp["desc_ref"]),
        "dir": spell_dir(sp),
        "sheet": f"{rel}/sheet.webp", "preview": f"{rel}/preview.webp", "thumb": f"{rel}/thumb.webp",
        "icon": f"{rel}/icon.png" if book else None, "statusIcons": icons,
        "w": sc.w, "h": sc.h, "frames": n, "cols": COLS, "phases": sc.phases, "notes": notes,
    }


def all_spells():
    """Alle regulaeren Zauber mit Name, passendem Grad und Beschreibung."""
    out = []
    for name in sorted(g.names("SPL")):
        if not re.match(r"SP(WI|PR)\d{3}$", name) or int(name[5:]) >= 50:
            continue
        d = g.get(name, "SPL")
        ref, = struct.unpack_from("<I", d, 8)
        level, = struct.unpack_from("<I", d, 0x34)
        desc, = struct.unpack_from("<I", d, 0x50)
        if g.string(ref) and int(name[4]) == level and g.string(desc):
            out.append(name)
    return out


def find_spells(wanted, everything):
    """Zauber per Kuerzel oder (ungefaehrem) deutschem/englischem Namen finden."""
    names = {}
    for r in everything:
        ref, = struct.unpack_from("<I", g.get(r, "SPL"), 8)
        for n in tr(ref).values():
            names.setdefault(n.casefold(), []).append(r)
    out = []
    for w in wanted:
        k = w.casefold()
        hit = [w.upper()] if w.upper() in everything else names.get(k) or [r for n, rs in names.items() if k in n for r in rs]
        if not hit:
            close = difflib.get_close_matches(k, list(names), n=1, cutoff=0.6)
            hit = names[close[0]] if close else []
        if not hit:
            print(f"Nicht gefunden: {w}")
        out += [r for r in dict.fromkeys(hit) if r not in out]
    return out


def main():
    os.makedirs(ASSETS, exist_ok=True)
    removers = counters()
    curated_path = os.path.join(ROOT, "curated.json")
    curated = json.load(open(curated_path, encoding="utf-8")) if os.path.exists(curated_path) else {}
    rpath = os.path.join(ROOT, "data", "ratings.json")   # fertiges Artefakt im Repository, siehe tools/fetch_ratings.py
    ratings = json.load(open(rpath, encoding="utf-8")) if os.path.exists(rpath) else {}
    gui = Bam(g.get("GUILSOP", "BAM"))  # Seitenleisten-Knoepfe des Spiels: 5 = Magierbuch, 6 = Priesterrolle
    for cyc, name in ((5, "arcane"), (6, "priest")):
        for k, state in enumerate(("", "_on")):
            gui.rgba(gui.cycles[cyc][k])[0].save(os.path.join(ASSETS, f"menu_{name}{state}.png"))
    rel = related()
    data = []
    errors = []
    t0 = time.time()
    os.makedirs(os.path.join(ROOT, "out"), exist_ok=True)
    everything = all_spells()
    wanted = [a for a in sys.argv[1:] if not a.startswith("--")]
    spells = find_spells(wanted, everything) if wanted else SPELLS if "--klein" in sys.argv else everything
    cache = os.path.join(ROOT, "out", "entries")   # ein Eintrag je Zauber, damit einzelne neu gebaut werden koennen
    os.makedirs(cache, exist_ok=True)

    def one(resref):
        sp = spell_details(resref)
        one.name = sp["name"]
        CASTER.update({"model": "CHMC4", "colors": CLERIC_COLORS} if resref.startswith("SPPR") else {"model": "CHMW1", "colors": None})
        sc = scene_timestop(sp) if SPECIAL.get(resref) == "timestop" else BUILDERS[sp["scene"]](sp)
        entry = export(sp, sc, removers)
        entry["related"] = [{**tr(ref), "id": rid, "kind": kind} for rid, ref, kind in rel.get(resref, [])]
        entry["ratings"] = [ratings[resref]] if resref in ratings else []
        entry.update({k: v for k, v in curated.get(resref, {}).items() if v})
        data.append(entry)
        json.dump(entry, open(os.path.join(cache, resref + ".json"), "w", encoding="utf-8"), ensure_ascii=False)
        print(f"{resref} {sp['name']:<42} {sp['scene']:<8} {len(sc.frames):>3} Frames  Effekte={sp['effects']}"
              f"  Geschoss={sp['pro'] and sp['pro']['bam']}  entfernt durch={[r['de'] for r in entry['removedBy']][:4]}", flush=True)

    for resref in spells:
        one.name = "?"
        try:
            one(resref)
        except Exception as ex:
            tb = traceback.extract_tb(ex.__traceback__)[-3:]
            short = " <- ".join(f"{os.path.basename(f.filename)}:{f.lineno} {f.name}" for f in reversed(tb))
            errors.append(f"{resref}\t{one.name}\t{type(ex).__name__}: {ex}\t{short}")
            print(f"{resref} FEHLER {type(ex).__name__}: {ex}", flush=True)
    with open(os.path.join(ROOT, "out", "_fehler.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(errors) + ("\n" if errors else ""))
    built = data
    if wanted:                                  # Einzelbau: uebrige Zauber aus dem Zwischenspeicher uebernehmen
        data = [json.load(open(os.path.join(cache, r + ".json"), encoding="utf-8"))
                for r in everything if os.path.exists(os.path.join(cache, r + ".json"))]
    with open(os.path.join(SITE, "data.js"), "w", encoding="utf-8") as f:
        f.write("window.SPELLS = " + json.dumps(data, ensure_ascii=False, indent=1) + ";\n")
    with open(os.path.join(ROOT, "zauber-index.tsv"), "w", encoding="utf-8") as f:
        f.write("Kuerzel\tDeutsch\tEnglisch\tOrdner\tSzene\tHinweise\n")
        for d in data:
            f.write("\t".join([d["id"], d["name"]["de"], d["name"]["en"], d["dir"], d["scene"], ",".join(d["notes"])]) + "\n")
    if wanted:
        for d in built:
            print(f"  -> site/assets/spells/{d['dir']}/   Korrekturdatei: fixes/{d['dir']}.json")
        print(f"{len(built)} neu gebaut, {len(data)} Zauber gesamt, {len(errors)} Fehler, {time.time() - t0:.0f}s")
        return
    # Kontaktboegen zur Kontrolle, in Bloecken von 40 Zaubern
    for old in os.listdir(os.path.join(ROOT, "out")):
        if re.match(r"_szenen(_\d+)?\.png$", old):
            os.remove(os.path.join(ROOT, "out", old))
    for b in range(0, len(data), 40):
        thumbs = [Image.open(os.path.join(SITE, d["thumb"])) for d in data[b:b + 40]]
        sheet = Image.new("RGB", (460 * 4, 260 * ((len(thumbs) + 3) // 4)), (24, 26, 32))
        for i, t in enumerate(thumbs):
            sheet.paste(t, ((i % 4) * 460, (i // 4) * 260), t)
        sheet.save(os.path.join(ROOT, "out", "_szenen_%02d.png" % (b // 40 + 1)))
    print(f"{len(data)} Zauber, {len(errors)} Fehler, {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
