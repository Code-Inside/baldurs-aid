# BG2 Zauber erkennen

„Ah, das war der Zauber.“ – eine kleine Web-App, die für jeden Zauber aus
*Baldur's Gate II: Enhanced Edition* zeigt, wie er im Spiel aussieht: Wirken, Flug,
Einschlag, dazu Icon, Beschreibung, Gegenwehr und eine Community-Einstufung.

Inoffizielles Fan-Projekt. **Dieses Repository enthält keine Spieldaten.** Grafiken und
Texte werden lokal aus einer eigenen Installation des Spiels erzeugt und sind über
`.gitignore` ausgeschlossen.

## Voraussetzungen

- Eine installierte Kopie von Baldur's Gate II: Enhanced Edition
- Python 3.11 oder neuer

```powershell
python -m venv .venv
.\.venv\Scripts\pip install -r requirements.txt
```

Der Spielordner wird am Steam-Standardpfad gesucht. Liegt das Spiel woanders:

```powershell
$env:BG2EE_PATH = "D:\Spiele\Baldur's Gate II Enhanced Edition"
```

## Bauen

```powershell
.\.venv\Scripts\python build.py                        # alle Zauber (rund 10 Minuten)
.\.venv\Scripts\python build.py --klein                # kleine Auswahl zum Testen
.\.venv\Scripts\python build.py "Magisches Geschoss"   # nur einzelne Zauber neu bauen
```

Beim Einzelbau genügt der deutsche oder englische Name, auch ungefähr geschrieben, oder
das Kürzel (`SPWI112`). Der Build braucht kein Internet.

Ansehen:

```powershell
.\.venv\Scripts\python -m http.server 8377 --directory site
```

## Aufbau

| Pfad | Inhalt |
|---|---|
| `ie.py` | Leser für die Spielformate (KEY/BIFF, TLK, BAM) |
| `render.py` | Figur einfärben, Zauber und Effekte lesen |
| `build.py` | Szenen zusammensetzen, Bilder und `site/data.js` schreiben |
| `site/index.html` | Die Web-App (ohne Framework, DE/EN) |
| `fixes/<typ>/<grad>/<name>.json` | Korrekturen von Hand für einzelne Zauber |
| `data/ratings.json` | Tier-Einstufungen, fertig abgelegt |
| `tools/fetch_ratings.py` | Erzeugt `data/ratings.json` neu (nicht Teil des Builds) |

Erzeugt und nicht im Repository: `site/assets/spells/<typ>/<grad>/<name>/` (Bilder je
Zauber), `site/data.js`, `out/` (Kontrollbilder), `zauber-index.tsv` (Nachschlageliste).

## Einen Zauber korrigieren

Manche Effekte sind fest im Spiel eingebaut und stehen nicht in den Dateien. Dafür gibt
es je Zauber eine optionale Korrekturdatei, zum Beispiel `fixes/arcane/2/blur.json`:

```json
{ "blur": true, "note": "Nachbilder zeichnet die Engine selbst, hier nachgestellt" }
```

Mögliche Schlüssel: `effects` (Effekte am Ziel), `center` (Effekte in der Flächenmitte
bzw. am Zaubernden), `projectile`, `scene` (`self`, `single`, `area`, `summon`),
`mirror`, `blur`, `icons`, `note`. Danach den Zauber einzeln neu bauen.

## Quellen und Rechte

- Baldur's Gate, alle Spielgrafiken und -texte gehören Wizards of the Coast und Beamdog.
- Die Einstufungen stammen aus Davaeorns „Arcane Spell Guide“ und „Divine Spell Guide“
  auf YouTube und sind für das SCS-Mod auf hoher Schwierigkeit gedacht.
