using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BaldursAid.Imaging;
using BaldursAid.InfinityEngine;
using BaldursAid.Scenes;
using BaldursAid.Spells;

namespace BaldursAid;

/// <summary>
/// Builds the web app content in site/: one scene (sprite sheet) per spell plus the spell data.
///
/// Output per spell (type / level / English name):
///   site/assets/spells/arcane/1/magic-missile/   sheet.webp, preview.webp, thumb.webp, icon.png   (generated)
///   fixes/arcane/1/magic-missile.json            manual corrections (optional), see SpellBook.LoadFix
///   spell-index.tsv                              resource names, names, folders, scenes - for looking things up
/// </summary>
internal sealed partial class SiteBuilder(string root)
{
    /// <summary>A small hand-picked selection for quick test builds (--small).</summary>
    private static readonly string[] SmallSelection =
    [
        "SPWI112", "SPWI212", "SPWI303", "SPWI304", "SPWI408", "SPWI513", "SPWI602", "SPWI611",
        "SPWI620", "SPWI701", "SPWI812", "SPWI909",
        // priest: clerics and druids mixed
        "SPPR101", "SPPR103", "SPPR107", "SPPR111", "SPPR303", "SPPR319", "SPPR503", "SPPR506",
        "SPPR517", "SPPR603", "SPPR605", "SPPR710",
        // hardcoded area effects, skeletons, lightning
        "SPWI215", "SPPR105", "SPPR301", "SPPR302", "SPPR313",
    ];

    private static readonly string[] HitTintEffects = ["SHAIR", "SHEARTH", "SHWATER"];
    private static readonly string[] HardcodedEffects = ["MINORGLB", "SPTURNI2", "SPMAGGLO"];

    /// <summary>Frames per row of a sprite sheet.</summary>
    private const int Columns = 10;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IndentSize = 1,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _site = Path.Combine(root, "site");
    private readonly string _assets = Path.Combine(root, "site", "assets");
    private readonly string _out = Path.Combine(root, "out");

    /// <summary>
    /// Builds all regular spells, the small selection, or just the spells named in <paramref name="wanted"/>
    /// (German or English name, also approximate, or a resource name like SPWI112).
    /// </summary>
    public void Run(IReadOnlyList<string> wanted, bool small)
    {
        var game = new GameArchive();
        var sprites = new Sprites(game);
        var book = new SpellBook(game, sprites, root);
        var scenes = new SceneBuilder(game, sprites);
        var clock = Stopwatch.StartNew();

        var cache = Path.Combine(_out, "entries"); // one entry per spell, so that single spells can be rebuilt
        Directory.CreateDirectory(_assets);
        Directory.CreateDirectory(cache);

        var removers = book.Removers();
        var curated = ReadJson(Path.Combine(root, "curated.json"));
        var ratings = ReadJson(Path.Combine(root, "data", "ratings.json")); // static snapshot of the tier lists, checked in
        var sidebar = new Bam(game.Require("GUILSOP", "BAM")); // sidebar buttons of the game: 5 = mage book, 6 = priest scroll
        foreach (var (cycle, name) in ((int, string)[])[(5, "arcane"), (6, "priest")])
        {
            sidebar.Rgba(sidebar.Cycles[cycle][0]).Image.SavePng(Path.Combine(_assets, $"menu_{name}.png"));
            sidebar.Rgba(sidebar.Cycles[cycle][1]).Image.SavePng(Path.Combine(_assets, $"menu_{name}_on.png"));
        }
        var related = book.Related();
        var everything = book.AllSpells();
        var shelf = new RemedyShelf(game, everything, book.SparesAllies);
        var destroyers = book.Destroyers();
        var spells = wanted.Count > 0 ? book.Find(wanted, everything) : small ? [.. SmallSelection] : everything;

        var data = new List<JsonObject>();
        var errors = new List<string>();
        foreach (var resRef in spells)
        {
            var name = "?";
            try
            {
                var spell = book.Details(resRef);
                name = spell.Name;
                var scene = scenes.Build(spell);
                var entry = Export(book, sprites, spell, scene, removers, destroyers);
                // Dispel Magic does not touch summoned creatures: only what is on them
                entry["dispellable"] = spell.Scene == "summon" ? false : shelf.Dispellable(resRef);
                entry["hostile"] = shelf.Hostile(resRef);
                entry["related"] = new JsonArray(related.GetValueOrDefault(resRef, []).Select(r =>
                {
                    var item = book.Translate(r.NameRef).ToJson();
                    item["id"] = r.ResRef;
                    item["kind"] = r.Kind;
                    return (JsonNode)item;
                }).ToArray());
                entry["remedies"] = shelf.Against(resRef, spells: false);
                entry["counterSpells"] = shelf.Against(resRef, spells: true);
                entry["ratings"] = ratings[resRef] is { } rating ? new JsonArray(rating.DeepClone()) : new JsonArray();
                foreach (var (key, value) in curated[resRef]?.AsObject() ?? [])
                {
                    if (IsTruthy(value))
                    {
                        entry[key] = value!.DeepClone();
                    }
                }
                data.Add(entry);
                File.WriteAllText(Path.Combine(cache, resRef + ".json"), entry.ToJsonString(new JsonSerializerOptions { Encoder = Json.Encoder }), Utf8);
                var removedBy = entry["removedBy"]!.AsArray().Take(4).Select(r => r!["de"]!.GetValue<string>());
                Console.WriteLine($"{resRef} {spell.Name,-42} {spell.Scene,-8} {scene.Frames.Count,3} frames  effects=[{string.Join(", ", spell.Effects)}]"
                                  + $"  projectile={spell.Projectile?.Bam ?? "none"}  removed by=[{string.Join(", ", removedBy)}]");
            }
            catch (Exception ex)
            {
                var trace = new StackTrace(ex, fNeedFileInfo: true).GetFrames().Take(3)
                    .Select(f => $"{Path.GetFileName(f.GetFileName())}:{f.GetFileLineNumber()} {f.GetMethod()?.Name}");
                errors.Add($"{resRef}\t{name}\t{ex.GetType().Name}: {ex.Message}\t{string.Join(" <- ", trace)}");
                Console.WriteLine($"{resRef} ERROR {ex.GetType().Name}: {ex.Message}");
            }
        }
        File.WriteAllLines(Path.Combine(_out, "_errors.txt"), errors, Utf8);

        var built = data;
        if (wanted.Count > 0) // single build: take the other spells from the cache
        {
            data = everything.Select(r => Path.Combine(cache, r + ".json")).Where(File.Exists)
                .Select(path => JsonNode.Parse(File.ReadAllText(path))!.AsObject()).ToList();
        }
        File.WriteAllText(Path.Combine(_site, "data.js"),
            "window.SPELLS = " + new JsonArray(data.ToArray<JsonNode>()).ToJsonString(Json) + ";\n"
            + "window.REMEDIES = " + ExportRemedies(book, sprites, shelf, data).ToJsonString(Json) + ";\n", Utf8);
        File.WriteAllLines(Path.Combine(root, "spell-index.tsv"),
            data.Select(d => string.Join('\t', d["id"], d["name"]!["de"], d["name"]!["en"], d["dir"], d["scene"],
                    string.Join(',', d["notes"]!.AsArray())))
                .Prepend("ResRef\tGerman\tEnglish\tFolder\tScene\tNotes"), Utf8);
        if (wanted.Count > 0)
        {
            foreach (var entry in built)
            {
                Console.WriteLine($"  -> site/assets/spells/{entry["dir"]}/   fix file: fixes/{entry["dir"]}.json");
            }
            Console.WriteLine($"{built.Count} rebuilt, {data.Count} spells in total, {errors.Count} errors, {clock.Elapsed.TotalSeconds:0}s");
            return;
        }
        WriteContactSheets(data);
        Console.WriteLine($"{data.Count} spells, {errors.Count} errors, {clock.Elapsed.TotalSeconds:0}s");
    }

    /// <summary>Writes the images of one spell and returns its entry for site/data.js.</summary>
    private JsonObject Export(SpellBook book, Sprites sprites, Spell spell, Scene scene, Dictionary<uint, List<(uint MaxLevel, uint NameRef, string ResRef)>> removers,
        Dictionary<int, List<(uint NameRef, string ResRef)>> destroyers)
    {
        var directory = book.Directory(spell);
        var relative = "assets/spells/" + directory;
        var folder = Path.Combine([_site, .. relative.Split('/')]);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(_assets, "status"));

        var count = scene.Frames.Count;
        var sheet = new Raster(scene.Width * Columns, scene.Height * ((count + Columns - 1) / Columns));
        for (var i = 0; i < count; i++)
        {
            sheet.Copy(scene.Frames[i], i % Columns * scene.Width, i / Columns * scene.Height);
        }
        sheet.SaveLosslessWebp(Path.Combine(folder, "sheet.webp"));
        // A sheet of half the size for the list: a quarter of the memory; only the detail view loads the full sheet.
        sheet.Resized(sheet.Width / 2, sheet.Height / 2).SaveLosslessWebp(Path.Combine(folder, "preview.webp"));
        var lastPhase = scene.Phases[^1].Start; // thumbnail from the last phase (effect / impact / result)
        scene.Frames[Math.Min(count - 1, lastPhase + Math.Max(2, (count - lastPhase) / 3))].SaveLosslessWebp(Path.Combine(folder, "thumb.webp"));

        var statusIcons = new JsonArray();
        foreach (var icon in spell.Icons)
        {
            sprites.StatusIcon(icon).SavePng(Path.Combine(_assets, "status", $"{icon}.png"));
            statusIcons.Add($"assets/status/{icon}.png");
        }
        var bookIcon = sprites.SpellIcon((spell.BookIcon.Length > 0 ? spell.BookIcon[..^1] : "") + "B") ?? sprites.SpellIcon(spell.BookIcon);
        bookIcon?.SavePng(Path.Combine(folder, "icon.png"));

        var projectile = spell.Projectile;
        var hardcodedEffect = spell.Effects.Any(HardcodedEffects.Contains);
        var visibleProjectile = projectile is not null && !SpellBook.NoTravel.Contains(projectile.Bam);
        var hardcodedArea = projectile is not null
                            && ((projectile.Explosion is { } explosion && SpellBook.HardcodedAreas.ContainsKey(explosion))
                                || (projectile.Cone != 0 && SpellBook.ConeBams.ContainsKey(projectile.Name ?? "")));
        var noEffect = spell.Scene is "self" or "single"
                       && !(spell.Effects.Count > 0 || spell.Center.Count > 0 || spell.Mirror != 0 || spell.Blur || visibleProjectile);
        var notes = new (bool Applies, string Note)[]
        {
            (spell.Effects.Any(HitTintEffects.Contains), "hitTint"),
            (hardcodedEffect, "hardcoded"),
            (spell.Mirror != 0, "mirror"),
            (projectile is { Assumed: true } || spell.HitAssumed, "projectile"),
            (hardcodedArea, "hardArea"),
            (spell.Fixed, "handFix"),
            (noEffect, "noEffect"),
            (spell.Scene == "area", "area"),
            (spell.Scene == "special", "handmade"),
        }.Where(n => n.Applies).Select(n => (JsonNode)n.Note).ToArray();

        var removedBy = new JsonArray();
        var seen = new HashSet<string>();
        var candidates = removers.GetValueOrDefault((uint)spell.SecondaryType, [])
            .Where(r => r.MaxLevel >= spell.Level && r.ResRef != spell.ResRef)
            .Select(r => (r.NameRef, r.ResRef))
            // a summoned creature is removed by the spells that destroy creatures of its gender (Death Spell: summoned)
            .Concat(spell.Summons.TakeLast(1).SelectMany(s => destroyers.GetValueOrDefault(s.Gender, [])))
            .Distinct().OrderBy(r => r.ResRef, StringComparer.Ordinal);
        foreach (var (nameRef, resRef) in candidates)
        {
            var name = book.Translate(nameRef);
            if (seen.Add(name.De))
            {
                var item = name.ToJson();
                item["id"] = resRef; // the resource name, so that the web app can link to the spell
                removedBy.Add(item);
            }
        }

        return new JsonObject
        {
            ["id"] = spell.ResRef,
            ["name"] = book.Translate(spell.NameRef).ToJson(),
            ["type"] = spell.IsArcane ? "arcane" : "priest",
            ["level"] = spell.Level,
            ["classes"] = new JsonArray(spell.ResRef.StartsWith("SPPR", StringComparison.Ordinal) ? spell.Classes.Select(c => (JsonNode)c).ToArray() : []),
            ["school"] = spell.School,
            ["glowColor"] = spell.GlowColor,
            ["scene"] = spell.Scene,
            ["castTime"] = spell.CastTime,
            ["range"] = spell.Range,
            ["protectionClass"] = spell.SecondaryType,
            ["persistent"] = spell.Icons.Count > 0 || spell.Mirror != 0 || hardcodedEffect,
            ["removedBy"] = removedBy,
            ["summons"] = new JsonArray(spell.Summons.TakeLast(1).Select(s => (JsonNode)book.Translate(s.NameRef).ToJson()).ToArray()),
            ["description"] = book.Translate(spell.DescriptionRef).ToJson(),
            ["dir"] = directory,
            ["sheet"] = $"{relative}/sheet.webp",
            ["preview"] = $"{relative}/preview.webp",
            ["thumb"] = $"{relative}/thumb.webp",
            ["icon"] = bookIcon is null ? null : $"{relative}/icon.png",
            ["statusIcons"] = statusIcons,
            ["w"] = scene.Width,
            ["h"] = scene.Height,
            ["frames"] = count,
            ["cols"] = Columns,
            ["phases"] = new JsonArray(scene.Phases.Select(p => (JsonNode)new JsonObject { ["label"] = p.Label, ["start"] = p.Start }).ToArray()),
            ["notes"] = new JsonArray(notes),
        };
    }

    /// <summary>
    /// Writes the icons of the potions and scrolls the spells refer to and returns their names and descriptions by resource name.
    /// </summary>
    private JsonObject ExportRemedies(SpellBook book, Sprites sprites, RemedyShelf shelf, List<JsonObject> data)
    {
        var used = data.SelectMany(d => d["remedies"]?.AsArray() ?? []).Select(r => r!["id"]!.GetValue<string>()).ToHashSet();
        var folder = Path.Combine(_assets, "items");
        Directory.CreateDirectory(folder);
        var remedies = new JsonObject();
        foreach (var remedy in shelf.Remedies.Where(r => used.Contains(r.ResRef)))
        {
            var file = remedy.ResRef.ToLowerInvariant() + ".png";
            var icon = sprites.SpellIcon(remedy.Icon);
            icon?.SavePng(Path.Combine(folder, file));
            var description = book.Translate(remedy.DescriptionRef);
            remedies[remedy.ResRef] = new JsonObject
            {
                ["casts"] = CastSpell(book, remedy, data),
                ["kind"] = remedy.Kind,
                ["name"] = book.Translate(remedy.NameRef).ToJson(),
                ["description"] = new Translated(WithoutTokens(description.De), WithoutTokens(description.En)).ToJson(),
                ["icon"] = icon is null ? null : $"assets/items/{file}",
            };
        }
        return remedies;
    }

    /// <summary>
    /// The spell of the web app that a scroll casts: the spell itself, or the book spell of the same name when the scroll
    /// casts a copy of its own. Null if the scroll casts nothing or no such spell is in the web app.
    /// </summary>
    private static string? CastSpell(SpellBook book, Remedy remedy, List<JsonObject> data)
    {
        if (remedy.Casts is not { } cast)
        {
            return null;
        }
        if (data.Any(d => d["id"]!.GetValue<string>() == cast))
        {
            return cast;
        }
        var name = book.ReadSpell(cast).Name;
        return data.FirstOrDefault(d => name != "" && d["name"]!["de"]!.GetValue<string>() == name)?["id"]!.GetValue<string>();
    }

    /// <summary>Item texts address the reader through tokens the game fills in, such as &lt;PRO_HESHE&gt;.</summary>
    private static string WithoutTokens(string text) => text
        .Replace("<PRO_HESHE>", "they").Replace("<PRO_HISHER>", "their").Replace("<PRO_HIMHER>", "them");

    /// <summary>Contact sheets of all thumbnails for checking the result, in blocks of 40 spells.</summary>
    private void WriteContactSheets(List<JsonObject> data)
    {
        foreach (var old in Directory.GetFiles(_out).Where(f => ContactSheetName().IsMatch(Path.GetFileName(f))))
        {
            File.Delete(old);
        }
        for (var block = 0; block < data.Count; block += 40)
        {
            var thumbs = data.Skip(block).Take(40).Select(d => RasterFile.Load(Path.Combine(_site, d["thumb"]!.GetValue<string>()))).ToList();
            var sheet = Raster.Filled(460 * 4, 260 * ((thumbs.Count + 3) / 4), 24, 26, 32);
            for (var i = 0; i < thumbs.Count; i++)
            {
                sheet.Blend(thumbs[i], i % 4 * 460, i / 4 * 260);
            }
            sheet.SavePng(Path.Combine(_out, $"_scenes_{block / 40 + 1:00}.png"));
        }
    }

    private static JsonObject ReadJson(string path) => File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];

    /// <summary>Empty values in curated.json do not override the generated entry.</summary>
    private static bool IsTruthy(JsonNode? node) => node switch
    {
        null => false,
        JsonArray array => array.Count > 0,
        JsonObject obj => obj.Count > 0,
        _ => node.GetValueKind() switch
        {
            JsonValueKind.False => false,
            JsonValueKind.String => node.GetValue<string>() != "",
            JsonValueKind.Number => node.GetValue<double>() != 0,
            _ => true,
        },
    };

    [GeneratedRegex(@"^_scenes(_\d+)?\.png$")]
    private static partial Regex ContactSheetName();
}
