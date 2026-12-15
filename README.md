# Baldur's Aid

"Ah, so that was the spell." A small web app that shows what every spell of
*Baldur's Gate II: Enhanced Edition* looks like in the game: casting, flight and impact,
plus icon, description, counters, helpful spells, potions and scrolls and a community rating.

Unofficial fan project. **This repository contains no game data.** Graphics and texts are
generated locally from your own installation of the game and are excluded via `.gitignore`.

## Requirements

- An installed copy of Baldur's Gate II: Enhanced Edition
- .NET SDK 10 or newer

The game folder is looked up at the Steam default path. If the game is somewhere else:

```powershell
$env:BG2EE_PATH = "D:\Games\Baldur's Gate II Enhanced Edition"
```

## Build

```powershell
dotnet run -c Release --project src/BaldursAid -- build                    # all spells (about 1.5 minutes)
dotnet run -c Release --project src/BaldursAid -- build --small            # a small selection for testing
dotnet run -c Release --project src/BaldursAid -- build "Magic Missile"    # rebuild single spells only
```

A single build accepts the German or English name, also approximately spelled, or the
resource name (`SPWI112`). The build needs no internet.

View the result on http://localhost:8377:

```powershell
dotnet run -c Release --project src/BaldursAid -- serve
```

## Deploy

The result is a static site. Because the generated files are not part of the repository, it
is built locally and then pushed to GitHub Pages:

```powershell
.\deploy.ps1
```

This overwrites the branch `gh-pages` with a single commit that contains `site/`. Set it up
once under *Settings > Pages > Deploy from a branch*. Note that this puts the generated game
graphics and texts into that branch; to keep them out of this repository, pass the URL of
another repository: `.\deploy.ps1 -Remote https://github.com/<user>/<repo>.git`.

The custom domain is kept in `site/CNAME`. GitHub reads it from the published branch: without
that file, every deploy would remove the domain from the Pages settings.

## Layout

| Path | Content |
|---|---|
| `src/BaldursAid/InfinityEngine/` | Readers for the game formats (KEY/BIFF, TLK, BAM) |
| `src/BaldursAid/Imaging/` | RGBA image with compositing; PNG and WebP files |
| `src/BaldursAid/Spells/` | Reads spells and effects, colours figures, finds the spells, potions and scrolls that help against a spell |
| `src/BaldursAid/Scenes/` | Assembles the scene of a spell frame by frame |
| `src/BaldursAid/SiteBuilder.cs` | Writes the images and `site/data.js` |
| `site/index.html`, `site/logo.svg` | The web app (no framework, EN/DE) and its logo |
| `site/favicon.ico`, `site/apple-touch-icon.png` | The logo as bitmaps, for Safari and iOS, which do not use SVG icons |
| `site/CNAME` | Custom domain of the GitHub Pages site |
| `deploy.ps1` | Publishes `site/` to GitHub Pages |
| `fixes/<type>/<level>/<name>.json` | Manual corrections for single spells |
| `data/ratings.json` | Tier ratings with a link to the video they come from |

Generated and not part of the repository: `site/assets/spells/<type>/<level>/<name>/`
(images per spell), `site/assets/items/` (potion and scroll icons), `site/data.js`, `out/` (contact sheets for checking, error list),
`spell-index.tsv` (lookup list).

## Correcting a spell

Some effects are hardcoded in the game and do not appear in its files. For these there is
an optional fix file per spell, for example `fixes/arcane/2/blur.json`:

```json
{ "blur": true, "note": "Opcode 65: the engine draws the after-images itself, re-created here" }
```

Possible keys: `effects` (effects on the target), `center` (effects in the centre of the
area or on the caster), `projectile`, `scene` (`self`, `single`, `area`, `summon`),
`mirror`, `blur`, `icons`, `note`. Rebuild the spell afterwards.

## Sources and rights

- Unofficial, non-commercial fan project, not affiliated with or endorsed by Beamdog or
  Wizards of the Coast.
- Baldur's Gate II: Enhanced Edition © Beamdog. Baldur's Gate, Dungeons & Dragons, Forgotten
  Realms and their logos are trademarks of Wizards of the Coast LLC. All game graphics, icons
  and texts shown by the web app are taken from the game and are the property of Beamdog and
  Wizards of the Coast.
- The code in this repository is released under the [MIT License](LICENSE). The license
  covers the code only: not the game graphics, icons and texts that the build generates, and
  not the ratings in `data/ratings.json`.
- The ratings come from Davaeorn's "Arcane Spell Guide" and "Divine Spell Guide" on
  YouTube and are meant for the SCS mod on high difficulty. `data/ratings.json` is a
  one-time snapshot of the tier lists in the video descriptions; each entry links its video.
