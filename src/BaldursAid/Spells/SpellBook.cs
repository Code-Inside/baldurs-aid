using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BaldursAid.InfinityEngine;

namespace BaldursAid.Spells;

/// <summary>One effect of a spell ability (feature block of the SPL file).</summary>
internal readonly record struct SpellEffect(int Opcode, uint Parameter1, uint Parameter2, string Resource);

/// <summary>Reads spells from the game data and works out what each one looks like and how spells relate.</summary>
internal sealed partial class SpellBook(GameArchive game, Sprites sprites, string root)
{
    /// <summary>Scene types a fix file may choose.</summary>
    public static readonly string[] SceneTypes = ["self", "single", "area", "summon"];

    /// <summary>Spells with a scene built by hand.</summary>
    public static readonly Dictionary<string, string> Special = new() { ["SPWI909"] = "timestop" };

    /// <summary>Area effects the engine ties to the explosion type of the projectile (FIREBALL.IDS).</summary>
    public static readonly Dictionary<int, (string Kind, string[] Bams)> HardcodedAreas = new()
    {
        [3] = ("rain", ["SPICESTM"]), // Ice Storm
        [4] = ("tiles", ["SPGREAAI", "SPGREACI"]),
        [5] = ("tiles", ["WEBC"]),
        [6] = ("rain", ["SPMETSWM"]), // Meteor Swarm / Fire Storm
        [9] = ("tiles", ["SPENTAAI", "SPENTACI"]),
        [12] = ("pillars", ["SPHLYSMT", "SPHLYSM2", "SPHLYSM3"]),
        [13] = ("pillars", ["SPUNHBLT", "SPUNHBL2", "SPUNHBL3"]),
    };

    /// <summary>Cones: the graphic is hardcoded in the engine and assigned by hand here.</summary>
    public static readonly Dictionary<string, string> ConeBams = new() { ["CONECOLD"] = "SPCCOLDL", ["BURNHAND"] = "SPFLAMES" };

    /// <summary>Placeholder projectiles of the engine that are invisible in the game.</summary>
    public static readonly HashSet<string> NoTravel = ["STNKCLDT", ""];

    /// <summary>Language of the web app -> language folder of the game.</summary>
    private static readonly (string German, string English) Languages = ("de_DE", "en_US");

    private static readonly Dictionary<int, string> Schools = new()
    {
        [9] = "necromancy", [10] = "alteration", [11] = "enchantment", [12] = "abjuration",
        [13] = "illusion", [14] = "conjuration", [15] = "invocation", [16] = "divination",
    };

    /// <summary>SPL header "casting graphics" -> casting glow of the school.</summary>
    private static readonly Dictionary<int, string> CastGlow = new()
    {
        [9] = "CGNECROM", [10] = "CGALTERA", [11] = "CGENCHAN", [12] = "CGABJURA",
        [13] = "CGILLUSI", [14] = "CGCONJUR", [15] = "CGINVOCA", [16] = "CGDIVINA",
    };

    /// <summary>Projectiles missing from PROJECTL.IDS because they are hardcoded.</summary>
    private static readonly Dictionary<int, string> FallbackProjectiles = new() { [72] = "SPMAGMIS" };

    /// <summary>Projectiles without flight: the effect strikes at the target directly (lightning).</summary>
    private static readonly Dictionary<int, string> HitProjectiles = new() { [84] = "CALLLIGH" };

    /// <summary>Damage, healing, summoning, create weapon ...: on their own these say nothing about a spell.</summary>
    private static readonly int[] GenericOpcodes = [12, 17, 67, 111, 127, 146, 147, 148, 177];

    /// <summary>Opcodes that only change how something looks.</summary>
    public static readonly HashSet<int> CosmeticOpcodes =
    [
        141, 174, 215, 139, 142, 328, 321, 206, 318, 324, 265, 240, 169, 296, 290, 291, 315, 7, 8, 9, 50, 51, 52,
        61, 66, 140, 184, 187, 282, 330, 335, 336, 327, 269, 271, 273, 23, 161,
    ];

    private readonly Dictionary<string, string> _directories = [];
    private Dictionary<int, string>? _projectileNames;

    /// <summary>A game text in all languages of the web app.</summary>
    public Translated Translate(uint reference) =>
        new(game.String(reference, Languages.German), game.String(reference, Languages.English));

    // ---------------------------------------------------------------- reading spells

    /// <summary>The parts of a spell that can be read from the SPL file alone.</summary>
    public Spell ReadSpell(string resRef)
    {
        var data = game.Require(resRef, "SPL");
        var spell = new Spell
        {
            ResRef = resRef,
            Name = game.String(data.U32(8)),
            Level = (int)data.U32(0x34),
            Glow = CastGlow.GetValueOrDefault(data.U16(0x22)),
            BookIcon = data.ResRef(0x3A),
        };
        if (LastAbility(data) is not { } ability)
        {
            return spell;
        }
        spell.ProjectileNumber = data.U16(ability + 0x26);
        foreach (var effect in Effects(data))
        {
            string? visual = null;
            if (effect.Opcode == 215 && effect.Resource != "" && game.HasGraphic(effect.Resource))
            {
                visual = effect.Resource;
            }
            else if (Sprites.Hardcoded.TryGetValue(effect.Opcode, out var hardcoded))
            {
                visual = hardcoded;
            }
            else if (effect.Opcode == 141)
            {
                visual = Sprites.HitBams[effect.Parameter2 % 3];
            }
            else if (effect.Opcode == 119)
            {
                spell.Mirror = 4;
            }
            else if (effect.Opcode == 142 && !spell.Icons.Contains((int)effect.Parameter2))
            {
                spell.Icons.Add((int)effect.Parameter2);
            }
            if (visual is not null && !spell.Effects.Contains(visual))
            {
                spell.Effects.Add(visual);
            }
        }
        return spell;
    }

    /// <summary>The complete spell: summons, sub-spells, fix file, projectile and the scene type.</summary>
    public Spell Details(string resRef)
    {
        var spell = ReadSpell(resRef);
        var data = game.Require(resRef, "SPL");
        var ability = LastAbility(data) ?? throw new InvalidDataException($"{resRef} has no ability");
        spell.School = Schools.GetValueOrDefault(data.U16(0x22), "none");
        spell.NameRef = data.U32(8);
        spell.SecondaryType = data[0x27];
        var exclusion = data.U32(0x1E); // exclusion flags: bit 30 = not for clerics, bit 31 = not for druids
        spell.Classes = new[] { ("cleric", 0x40000000u), ("druid", 0x80000000u) }
            .Where(c => (exclusion & c.Item2) == 0).Select(c => c.Item1).ToList();
        spell.DescriptionRef = data.U32(0x50);
        spell.Target = data[ability + 0x0C];
        spell.Range = data.U16(ability + 0x0E);
        spell.CastTime = data.U16(ability + 0x12);

        var tables = new List<(uint Row, string Table)>();
        var subSpells = new List<string>();
        foreach (var effect in Effects(data))
        {
            var resource = effect.Resource;
            if (effect is { Opcode: 215, Parameter2: 1 })
            {
                spell.AtPoint.Add(resource);
            }
            string? creature = null;
            if (effect.Opcode == 67)
            {
                creature = resource;
            }
            else if (effect.Opcode == 177 && game.Has(resource, "EFF"))
            {
                var eff = game.Require(resource, "EFF");
                var opcode = eff.U32(0x10);
                var effResource = eff.ResRef(0x30);
                if (opcode == 67)
                {
                    creature = effResource;
                }
                else if (opcode == 215 && !spell.Effects.Contains(effResource) && game.HasGraphic(effResource))
                {
                    spell.Effects.Add(effResource); // effect on the target for certain creatures only (Hold, for example)
                }
                else if (opcode == 127)
                {
                    tables.Add((eff.U32(0x20), effResource));
                }
            }
            else if (effect.Opcode == 127)
            {
                tables.Add((effect.Parameter2, resource));
            }
            else if (effect.Opcode is 146 or 148 or 326 && resource != resRef && game.Has(resource, "SPL") && !subSpells.Contains(resource))
            {
                subSpells.Add(resource); // the spell casts a sub-spell
            }
            if (!string.IsNullOrEmpty(creature) && game.Has(creature, "CRE") && spell.Summons.All(s => s.Creature != creature))
            {
                spell.Summons.Add(ReadSummon(creature));
            }
        }
        foreach (var (row, table) in tables) // summon monsters / animals: the creature comes from a table
        {
            foreach (var creature in SummonTable(row, table))
            {
                var summon = ReadSummon(creature);
                if (summon.AnimationPrefix is { } prefix && sprites.Creature(prefix).Count > 0 && spell.Summons.Count == 0)
                {
                    spell.Summons.Add(summon);
                }
            }
        }
        if (spell.Effects.Count == 0 && spell.Summons.Count == 0) // nothing to see of its own: take over the sub-spells
        {
            foreach (var sub in subSpells.Take(3).Select(ReadSpell))
            {
                spell.Effects.AddRange(sub.Effects.Except(spell.Effects).ToList());
                spell.Icons.AddRange(sub.Icons.Except(spell.Icons).ToList());
                spell.Mirror = spell.Mirror != 0 ? spell.Mirror : sub.Mirror;
                if (sub.ProjectileNumber > 1 && spell.ProjectileNumber <= 1)
                {
                    spell.ProjectileNumber = sub.ProjectileNumber;
                }
            }
        }

        var fix = LoadFix(spell);
        ApplyFix(spell, fix);
        spell.Projectile = ReadProjectile(spell.ProjectileNumber);
        if (fix?["projectile"]?.GetValue<string>() is { Length: > 0 } projectileBam)
        {
            spell.Projectile ??= new Projectile();
            spell.Projectile.Bam = projectileBam;
            spell.Projectile.Assumed = true;
        }
        if (HitProjectiles.TryGetValue(spell.ProjectileNumber, out var hit))
        {
            spell.Effects.Add(hit);
            spell.HitAssumed = true;
        }
        if (spell.Glow is not null)
        {
            spell.GlowColor = sprites.GlowColor(spell.Glow);
            spell.Tint = (Convert.ToInt32(spell.GlowColor[1..3], 16), Convert.ToInt32(spell.GlowColor[3..5], 16), Convert.ToInt32(spell.GlowColor[5..7], 16));
        }

        var onSelf = spell.Target is 5 or 7;
        spell.Scene = Special.ContainsKey(resRef) ? "special"
            : spell.Summons.Count > 0 ? "summon"
            : spell.Projectile is { Area: true } ? "area"
            : onSelf ? "self"
            : "single";
        spell.AroundSelf = spell.Scene == "area" && onSelf;
        if (fix?["scene"]?.GetValue<string>() is { } scene && SceneTypes.Contains(scene))
        {
            spell.Scene = scene;
        }
        return spell;
    }

    /// <summary>Offset of the highest-level ability header, or null if the spell has none.</summary>
    private static int? LastAbility(byte[] spl)
    {
        int count = spl.U16(0x68);
        return count == 0 ? null : (int)spl.U32(0x64) + 0x28 * (count - 1);
    }

    /// <summary>The effects of the highest-level ability.</summary>
    private static IEnumerable<SpellEffect> Effects(byte[] spl)
    {
        if (LastAbility(spl) is not { } ability)
        {
            yield break;
        }
        int table = (int)spl.U32(0x6A), count = spl.U16(ability + 0x1E), first = spl.U16(ability + 0x20);
        for (var i = 0; i < count; i++)
        {
            var o = table + 0x30 * (first + i);
            yield return new SpellEffect(spl.U16(o), spl.U32(o + 4), spl.U32(o + 8), spl.ResRef(o + 0x14));
        }
    }

    private Summon ReadSummon(string creature)
    {
        var cre = game.Require(creature, "CRE");
        return new Summon(creature, cre.U32(8), sprites.AnimationPrefix(cre.U32(0x28)), cre[0x2C..0x33].Select(b => (int)b).ToArray(), cre[0x275]);
    }

    /// <summary>Creatures of a summoning table (opcode 127): the 2DA is named directly or found via SMTABLES.</summary>
    private List<string> SummonTable(uint row, string table)
    {
        var name = table;
        if (name == "")
        {
            var match = Bytes.Lines(game.Text("SMTABLES", "2DA") ?? "").Skip(3).Select(Bytes.Words)
                .FirstOrDefault(words => words.Length > 1 && words[0].Split('_')[0] == row.ToString());
            name = match?[1].ToUpperInvariant() ?? "";
            if (!game.Has(name, "2DA"))
            {
                name = name.Replace("MSUMMO", "MONSUM0").Replace("ASUMMO", "ANISUM0");
            }
        }
        if (name == "" || game.Text(name, "2DA") is not { } text)
        {
            return [];
        }
        return Bytes.Lines(text).Skip(3).Select(Bytes.Words).Where(words => words.Length > 1)
            .Select(words => words[1].ToUpperInvariant()).Where(creature => game.Has(creature, "CRE")).ToList();
    }

    /// <summary>Projectile number of a spell -> projectile, or null if there is no visible one.</summary>
    private Projectile? ReadProjectile(int number)
    {
        if (FallbackProjectiles.TryGetValue(number, out var fallback))
        {
            return new Projectile { Bam = fallback, Assumed = true };
        }
        _projectileNames ??= ReadProjectileNames();
        if (!_projectileNames.TryGetValue(number - 1, out var name) || name == "" || game.Get(name, "PRO") is not { } pro)
        {
            return null;
        }
        var bam = pro.ResRef(0x104);
        if (pro.U16(8) != 3 || pro.Length < 0x300)
        {
            return new Projectile { Name = name, Bam = bam };
        }
        var vvc = pro.ResRef(0x21C);
        if (vvc != "" && !game.HasGraphic(vvc)) // SPCOMEX, for example, exists as SPCOMEX1 / SPCOMEXP only
        {
            vvc = new[] { vvc + "1", vvc + "P" }.FirstOrDefault(game.HasGraphic, "");
        }
        return new Projectile
        {
            Name = name, Bam = bam, Area = true,
            Explosion = pro[0x217], Cone = pro.U16(0x224), Radius = pro.U16(0x206),
            Vvc = vvc, Spread = pro.ResRef(0x228), Ring = pro.ResRef(0x230),
        };
    }

    private Dictionary<int, string> ReadProjectileNames()
    {
        var names = new Dictionary<int, string>();
        foreach (var line in Bytes.Lines(game.Text("PROJECTL", "IDS") ?? ""))
        {
            if (Bytes.Words(line) is [var number, var name])
            {
                var isHex = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
                if (isHex ? int.TryParse(number.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var id)
                          : int.TryParse(number, System.Globalization.NumberStyles.AllowLeadingSign, null, out id))
                {
                    names[id] = name.ToUpperInvariant();
                }
            }
        }
        return names;
    }

    // ---------------------------------------------------------------- folders and fix files

    /// <summary>Folder of the spell: type/level/english-name, for example arcane/1/magic-missile.</summary>
    public string Directory(Spell spell)
    {
        if (!_directories.TryGetValue(spell.ResRef, out var directory))
        {
            var slug = NonSlugCharacters().Replace(Translate(spell.NameRef).En.ToLowerInvariant(), "-").Trim('-');
            directory = $"{(spell.IsArcane ? "arcane" : "priest")}/{spell.Level}/{(slug == "" ? spell.ResRef.ToLowerInvariant() : slug)}";
            if (_directories.ContainsValue(directory))
            {
                directory += "-" + spell.ResRef.ToLowerInvariant();
            }
            _directories[spell.ResRef] = directory;
        }
        return directory;
    }

    /// <summary>
    /// Manual correction from fixes/&lt;type&gt;/&lt;level&gt;/&lt;name&gt;.json. All keys are optional:
    /// effects [BAM/VVC on the target], center [BAM/VVC in the centre of the area or on the caster],
    /// projectile "BAM", scene self|single|area|summon, mirror (number of images), blur true,
    /// icons [status icon numbers], note "text".
    /// </summary>
    private JsonObject? LoadFix(Spell spell)
    {
        var path = Path.Combine([root, "fixes", .. Directory(spell).Split('/')]) + ".json";
        return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : null;
    }

    private static void ApplyFix(Spell spell, JsonObject? fix)
    {
        if (fix is null || fix.Count == 0)
        {
            return;
        }
        spell.Fixed = true;
        if (fix["effects"] is JsonArray effects)
        {
            spell.Effects = effects.Select(e => e!.GetValue<string>()).ToList();
        }
        if (fix["center"] is JsonArray center)
        {
            spell.Center = center.Select(e => e!.GetValue<string>()).ToList();
        }
        if (fix["mirror"] is JsonValue mirror)
        {
            spell.Mirror = mirror.TryGetValue<bool>(out var all) ? (all ? 4 : 0) : mirror.GetValue<int>();
        }
        if (fix["blur"] is JsonValue blur)
        {
            spell.Blur = blur.GetValue<bool>();
        }
        if (fix["icons"] is JsonArray icons)
        {
            spell.Icons = icons.Select(e => e!.GetValue<int>()).ToList();
        }
    }

    // ---------------------------------------------------------------- relations between spells

    /// <summary>All regular spells that have a name, a matching level and a description.</summary>
    public List<string> AllSpells() => RegularSpells()
        .Where(s => s.IsBookSpell && game.String(s.Data.U32(0x50)) != "")
        .Select(s => s.ResRef).ToList();

    /// <summary>
    /// Which spells remove which protection class (opcodes 221 / 230)?
    /// Secondary type -> spells with the highest spell level they remove.
    /// </summary>
    public Dictionary<uint, List<(uint MaxLevel, uint NameRef, string ResRef)>> Removers()
    {
        var removers = new Dictionary<uint, List<(uint, uint, string)>>();
        foreach (var name in game.Names("SPL").Where(n => RegularSpellName().IsMatch(n)))
        {
            var data = game.Require(name, "SPL");
            var title = data.U32(8);
            if (game.String(title) == "")
            {
                continue;
            }
            foreach (var effect in Effects(data).Where(e => e.Opcode is 221 or 230))
            {
                if (!removers.TryGetValue(effect.Parameter2, out var list))
                {
                    removers[effect.Parameter2] = list = [];
                }
                var entry = (effect.Parameter1, title, name);
                if (!list.Contains(entry))
                {
                    list.Add(entry);
                }
            }
        }
        return removers;
    }

    /// <summary>
    /// Which spells destroy creatures of a gender (GENDER.IDS: 6 = summoned, 7 = illusionary)? Death Spell, for example,
    /// removes summoned creatures with an effect for that gender only (opcode 177 with IDS file 7, killing or removing).
    /// Gender -> spells.
    /// </summary>
    public Dictionary<int, List<(uint NameRef, string ResRef)>> Destroyers()
    {
        const uint genderIds = 7;
        var destroyers = new Dictionary<int, List<(uint, string)>>();
        foreach (var name in game.Names("SPL").Where(n => RegularSpellName().IsMatch(n)))
        {
            var data = game.Require(name, "SPL");
            if (game.String(data.U32(8)) == "")
            {
                continue;
            }
            foreach (var effect in Effects(data).Where(e => e.Opcode == 177 && e.Parameter2 == genderIds))
            {
                if (game.Get(effect.Resource, "EFF") is { } eff && eff.U32(0x10) is 13 or 168) // kill / remove creature
                {
                    var list = destroyers.TryGetValue((int)effect.Parameter1, out var l) ? l : destroyers[(int)effect.Parameter1] = [];
                    if (!list.Contains((data.U32(8), name)))
                    {
                        list.Add((data.U32(8), name));
                    }
                }
            }
        }
        return destroyers;
    }

    /// <summary>Whether the projectile of a spell leaves the caster's allies alone (area flag "not affect allies").</summary>
    public bool SparesAllies(string resRef)
    {
        var data = game.Require(resRef, "SPL");
        if (LastAbility(data) is not { } ability)
        {
            return false;
        }
        _projectileNames ??= ReadProjectileNames();
        return _projectileNames.TryGetValue(data.U16(ability + 0x26) - 1, out var name) && game.Get(name, "PRO") is { Length: >= 0x204 } pro
               && pro.U16(8) == 3 && (pro.U32(0x200) & 0x40) != 0;
    }

    /// <summary>
    /// Cross references arcane &lt;-&gt; priest: same name ("twin") or a very similar set of effects ("similar").
    /// </summary>
    public Dictionary<string, List<(string ResRef, uint NameRef, string Kind)>> Related()
    {
        var generic = GenericOpcodes.Select(op => (op, 0u)).ToHashSet();
        var spells = RegularSpells().Where(s => s.IsBookSpell)
            .Select(s => (s.ResRef, NameRef: s.Data.U32(8), Name: game.String(s.Data.U32(8)), Level: (int)s.Data.U32(0x34), Features: Features(s.Data)))
            .ToList();
        var related = new Dictionary<string, List<(string, uint, string)>>();
        foreach (var a in spells)
        {
            var found = new List<(int Order, int LevelDistance, string ResRef, uint NameRef, string Kind)>();
            foreach (var b in spells.Where(b => a.ResRef[..4] != b.ResRef[..4]))
            {
                if (a.Name == b.Name)
                {
                    found.Add((0, 0, b.ResRef, b.NameRef, "twin"));
                    continue;
                }
                if (a.Features.Count == 0 || b.Features.Count == 0 || a.Features.IsSubsetOf(generic) || b.Features.IsSubsetOf(generic))
                {
                    continue;
                }
                var shared = a.Features.Count(b.Features.Contains);
                var all = a.Features.Count + b.Features.Count - shared;
                if (shared == all || (shared >= 0.75 * all && shared >= 3)) // Jaccard index 1, or at least 0.75
                {
                    found.Add((1, Math.Abs(a.Level - b.Level), b.ResRef, b.NameRef, "similar"));
                }
            }
            var sorted = found.OrderBy(f => f.Order).ThenBy(f => f.LevelDistance).ThenBy(f => f.ResRef, StringComparer.Ordinal).ToList();
            if (sorted.Any(f => f.Kind == "twin"))
            {
                sorted = sorted.Where(f => f.Kind == "twin").ToList();
            }
            related[a.ResRef] = sorted.Take(2).Select(f => (f.ResRef, f.NameRef, f.Kind)).ToList();
        }
        return related;
    }

    /// <summary>SPWIxxx / SPPRxxx below number 50 within their level; a book spell also has a name and the level of its number.</summary>
    private IEnumerable<(string ResRef, byte[] Data, bool IsBookSpell)> RegularSpells()
    {
        foreach (var name in game.Names("SPL").Where(n => RegularSpellName().IsMatch(n) && int.Parse(n[5..]) < 50))
        {
            var data = game.Require(name, "SPL");
            yield return (name, data, game.String(data.U32(8)) != "" && name[4] - '0' == (int)data.U32(0x34));
        }
    }

    /// <summary>What the spell does in game terms: the set of its effect opcodes, visuals left out.</summary>
    private HashSet<(int Opcode, uint Parameter)> Features(byte[] spl)
    {
        const int savingThrows = -1;
        var features = new HashSet<(int, uint)>();
        foreach (var effect in Effects(spl))
        {
            int opcode = effect.Opcode;
            var parameter = effect.Parameter2;
            if (opcode == 177 && game.Has(effect.Resource, "EFF"))
            {
                var eff = game.Require(effect.Resource, "EFF");
                opcode = (int)eff.U32(0x10);
                parameter = eff.U32(0x20);
            }
            if (CosmeticOpcodes.Contains(opcode))
            {
                continue;
            }
            features.Add(opcode is >= 33 and <= 37 ? (savingThrows, 0) : (opcode, opcode is 101 or 267 ? parameter : 0));
        }
        return features;
    }

    // ---------------------------------------------------------------- finding spells by name

    /// <summary>Finds spells by resource name or by their (approximate) German or English name.</summary>
    public List<string> Find(IEnumerable<string> wanted, List<string> everything)
    {
        var names = new List<(string Name, string ResRef)>();
        foreach (var resRef in everything)
        {
            var name = Translate(game.Require(resRef, "SPL").U32(8));
            names.Add((name.De.ToLowerInvariant(), resRef));
            names.Add((name.En.ToLowerInvariant(), resRef));
        }
        var result = new List<string>();
        foreach (var query in wanted)
        {
            var key = query.ToLowerInvariant();
            var hits = everything.Contains(query.ToUpperInvariant()) ? [query.ToUpperInvariant()] : Matching(n => n == key);
            if (hits.Count == 0)
            {
                hits = Matching(n => n.Contains(key));
            }
            if (hits.Count == 0)
            {
                var closest = names.Select(n => n.Name).MaxBy(n => Similarity(key, n)) ?? "";
                hits = Similarity(key, closest) >= 0.6 ? Matching(n => n == closest) : [];
            }
            if (hits.Count == 0)
            {
                Console.WriteLine($"Not found: {query}");
            }
            result.AddRange(hits.Distinct().Except(result).ToList());
        }
        return result;

        List<string> Matching(Func<string, bool> predicate) => names.Where(n => predicate(n.Name)).Select(n => n.ResRef).ToList();
    }

    /// <summary>Ratcliff/Obershelp similarity of two strings, 0..1 (what Python's difflib calls "ratio").</summary>
    private static double Similarity(string a, string b)
    {
        return a.Length + b.Length == 0 ? 1 : 2.0 * Matches(a, b) / (a.Length + b.Length);

        static int Matches(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
        {
            int bestA = 0, bestB = 0, best = 0;
            for (var i = 0; i < a.Length; i++)
            {
                for (var j = 0; j < b.Length; j++)
                {
                    var k = 0;
                    while (i + k < a.Length && j + k < b.Length && a[i + k] == b[j + k])
                    {
                        k++;
                    }
                    if (k > best)
                    {
                        (bestA, bestB, best) = (i, j, k);
                    }
                }
            }
            return best == 0 ? 0 : best + Matches(a[..bestA], b[..bestB]) + Matches(a[(bestA + best)..], b[(bestB + best)..]);
        }
    }

    [GeneratedRegex("^SP(WI|PR)[0-9]{3}$")]
    private static partial Regex RegularSpellName();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlugCharacters();
}
