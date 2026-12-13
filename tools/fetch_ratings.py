"""Holt die Tier-Listen aus den Videobeschreibungen von Davaeorns Playlists ("Arcane Spell Guide",
"Divine Spell Guide") und ordnet sie ueber die englischen Zaubernamen den Zauberkuerzeln zu -> data/ratings.json

Gehoert NICHT zum Build: data/ratings.json liegt fertig im Repository, build.py liest nur diese Datei und braucht
kein Internet. Dieses Skript ist nur dazu da, die Datei neu zu erzeugen, falls sich die Tier-Listen aendern.

Aufruf:  python tools/fetch_ratings.py
"""
import json
import os
import re
import struct
import sys
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))  # ie.py liegt im Projektordner

from ie import Game

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PLAYLISTS = [  # Videos in Reihenfolge der Zaubergrade (1, 2, 3 ...)
    {"prefix": "SPWI", "source": "Davaeorn – Arcane Spell Guide",
     "videos": ["jxUBLrWzK30", "nfYJDMwvM1s", "8fq9cl4UOjU", "9CTBDXn3LEA", "mRLqZGjJGqc",
                "XoiFvfLspYk", "_C4yhD6EdUQ", "rv1F0H52eGA", "Bhj_E2HeUI8"]},
    {"prefix": "SPPR", "source": "Davaeorn – Divine Spell Guide",
     "videos": ["rGcJv43Ga7A", "rb49jQYeI1s", "hLzI4HMsqLU", "kJiBb5EwqBk", "SMGlbE7-K2M",
                "l9D7cYKL8B8", "T06apRCWTmA"]},
]
ALIASES = {"Lower Resist": "Lower Resistance", "Protection from Magical Energy": "Protection From Magic Energy",
           "Disintegration": "Disintegrate", "Khelbans Warding Whip": "Khelben's Warding Whip",
           "Summon Djinn": "Summon Djinni", "Mordekainen's Sword": "Mordenkainen's Sword",
           "Call Lighting": "Call Lightning", "Dispell Magic": "Dispel Magic", "Insect Plagues": "Insect Plague",
           "Fire Strike": "Flame Strike", "Champion Strength": "Champion's Strength",
           "Animal summoning": "Animal Summoning II"}


def description(video):
    req = urllib.request.Request("https://www.youtube.com/watch?v=" + video,
                                 headers={"User-Agent": "Mozilla/5.0", "Cookie": "SOCS=CAI",
                                          "Accept-Language": "en"})
    html = urllib.request.urlopen(req, timeout=30).read().decode("utf-8", "replace")
    m = re.search(r'"shortDescription":"((?:[^"\\]|\\.)*)"', html)
    return json.loads('"' + m.group(1) + '"') if m else ""


def norm(s):
    return re.sub(r"[^a-z0-9]", "", s.lower())


def seconds(stamp):
    n = 0
    for part in stamp.split(":"):
        n = n * 60 + int(part)
    return n


def main():
    en = Game(lang="en_US")
    out, unmatched, raw = {}, [], {}
    for pl in PLAYLISTS:
        by_level = {}
        for name in en.names("SPL"):
            if re.match(pl["prefix"] + r"\d{3}$", name):
                d = en.get(name, "SPL")
                title = en.string(struct.unpack_from("<I", d, 8)[0])
                level, = struct.unpack_from("<I", d, 0x34)
                if title and int(name[4]) == level:  # nur echte Zauberbuch-Eintraege (SPWI3xx = Grad 3)
                    by_level.setdefault(level, {}).setdefault(norm(title), name)
        for level, video in enumerate(pl["videos"], start=1):
            text = description(video)
            raw[video] = text
            tier = None
            for line in text.splitlines():
                line = line.strip()
                line = line.lstrip("- ").strip()
                m = re.match(r"(S|A|B|C|D|F|X|RP|Crap|Special)\s+\w?ier\b", line, re.I)  # auch "B Bier", "C tier"
                if m:
                    tier = {"SPECIAL": "Spezial", "CRAP": "X"}.get(m.group(1).upper(), m.group(1).upper())
                    continue
                if not tier or not line or re.search(r"comment|thanks|if you|wild magic|twitch|http", line, re.I):
                    continue
                m = re.match(r"(.+?)\s*(\d+:\d\d(?::\d\d)?)?$", line)
                title, stamp = m.group(1).strip(), m.group(2)
                note = ""
                pm = re.match(r"(.+?)\s*\((.+)\)$", title)  # Zusatz in Klammern = Anmerkung des Autors
                if pm:
                    title, note = pm.group(1).strip(), pm.group(2)
                title = ALIASES.get(title, title)
                res = by_level.get(level, {}).get(norm(title))
                if not res:  # gleicher Name in anderem Grad?
                    res = next((t[norm(title)] for t in by_level.values() if norm(title) in t), None)
                if not res:
                    unmatched.append((pl["prefix"], level, tier, title))
                    continue
                url = f"https://www.youtube.com/watch?v={video}" + (f"&t={seconds(stamp)}s" if stamp else "")
                if res in out and out[res]["source"] == pl["source"]:  # zweimal gelistet: erste Einstufung zaehlt
                    out[res]["note"] = (out[res].get("note", "") + f" / {tier}: {note}").strip(" /")
                    continue
                out[res] = {"source": pl["source"], "tier": tier, "url": url}
                if note:
                    out[res]["note"] = note
    json.dump(out, open(os.path.join(ROOT, "data", "ratings.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    json.dump(raw, open(os.path.join(ROOT, "out", "ratings_source.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print(len(out), "Zauber zugeordnet;", len(unmatched), "ohne Treffer:")
    for u in unmatched:
        print("  ", u)


if __name__ == "__main__":
    main()
