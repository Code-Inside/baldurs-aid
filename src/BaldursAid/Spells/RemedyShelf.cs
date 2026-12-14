using System.Text.Json.Nodes;
using BaldursAid.InfinityEngine;

namespace BaldursAid.Spells;

/// <summary>One effect of an item or spell ability (feature block), with the fields that decide what protects against it.</summary>
internal readonly record struct Feature(int Opcode, int Target, int Power, uint Parameter1, uint Parameter2, int Resist, string Resource, uint SaveType);

/// <summary>A potion or scroll ("potion" / "scroll") that can be bought somewhere in the game.</summary>
internal sealed record Remedy(string ResRef, string Kind, uint NameRef, uint DescriptionRef, string Icon, List<Feature> Effects);

/// <summary>
/// Works out which potions and scrolls help against which spell, from the effects of both:
/// immunity to an effect or to the spell itself, damage resistance, a cure afterwards, saving throws, magic resistance.
/// </summary>
internal sealed class RemedyShelf
{
    /// <summary>Item types of the ITM header that count as remedies.</summary>
    private static readonly Dictionary<int, string> ItemKinds = new() { [9] = "potion", [11] = "scroll" };

    /// <summary>"Learn spell": marks the scrolls a mage copies into the spell book. Those are just the spell itself.</summary>
    private const int LearnSpellOpcode = 147;

    /// <summary>SPL header flag "breaks sanctuary / invisibility": the spell is an attack.</summary>
    private const uint HostileFlag = 0x200;

    /// <summary>Harmful effects a remedy can protect against: opcode -> name of the effect in the web app.</summary>
    private static readonly Dictionary<int, string> Harmful = new()
    {
        [5] = "charm", [24] = "fear", [25] = "poison", [38] = "silence", [39] = "sleep", [40] = "slow", [45] = "stun",
        [74] = "blindness", [76] = "feeblemind", [78] = "disease", [80] = "deafness", [109] = "hold", [128] = "confusion",
        [134] = "petrification", [154] = "entangle", [157] = "web", [158] = "grease", [175] = "hold", [185] = "hold",
        [216] = "levelDrain",
    };

    /// <summary>Curing opcode of a remedy -> the harmful opcodes it ends. Haste (16) cancels Slow.</summary>
    private static readonly Dictionary<int, int[]> Cures = new()
    {
        [2] = [39], [11] = [25], [16] = [40], [43] = [134], [46] = [45], [48] = [38], [75] = [74], [77] = [76], [79] = [78],
        [81] = [80], [161] = [24], [162] = [109, 175], [224] = [216],
    };

    /// <summary>Resistance opcode of a remedy -> damage type of opcode 12 (high word of parameter 2) and its name.</summary>
    private static readonly Dictionary<int, (uint Type, string Name)> Resistances = new()
    {
        [27] = (1, "acid"), [28] = (2, "cold"), [29] = (4, "electricity"), [30] = (8, "fire"), [31] = (64, "magic"),
        [84] = (512, "magicFire"), [85] = (1024, "magicCold"), [173] = (32, "poison"),
    };

    /// <summary>Order of the kinds of help, strongest first.</summary>
    private static readonly string[] Kinds = ["immune", "block", "resist", "cure", "saves", "magicResistance"];

    private readonly GameArchive _game;

    public List<Remedy> Remedies { get; }

    public RemedyShelf(GameArchive game)
    {
        _game = game;
        var sold = game.Names("STO").Select(name => game.Require(name, "STO"))
            .SelectMany(store => Enumerable.Range(0, (int)store.U32(0x38)).Select(i => store.ResRef((int)store.U32(0x34) + 0x1C * i)))
            .ToHashSet();
        Remedies = [];
        foreach (var name in game.Names("ITM").Where(sold.Contains)) // sold in a shop: leaves out quest items and test items
        {
            var item = game.Require(name, "ITM");
            if (!ItemKinds.TryGetValue(item.U16(0x1C), out var kind))
            {
                continue;
            }
            var effects = new List<Feature>();
            foreach (var effect in Enumerable.Range(0, item.U16(0x68)).SelectMany(i => Features(item, (int)item.U32(0x64) + 0x38 * i)))
            {
                effects.Add(effect);
                if (effect.Opcode is 146 or 148 && game.Has(effect.Resource, "SPL")) // priest scrolls cast their spell on the reader
                {
                    effects.AddRange(SpellFeatures(effect.Resource, [effect.Resource], depth: 2)); // that spell only, not what it casts in turn
                }
            }
            if (effects.All(e => e.Opcode != LearnSpellOpcode))
            {
                Remedies.Add(new Remedy(name, kind, Text(item, 0x0C, 0x08), Text(item, 0x54, 0x50), item.ResRef(0x3A), effects));
            }
        }
    }

    /// <summary>The potions and scrolls that help against a spell, strongest help first, each with its reasons for the web app.</summary>
    public JsonArray Against(string resRef)
    {
        var spl = _game.Require(resRef, "SPL");
        if ((spl.U32(0x18) & HostileFlag) == 0)
        {
            return [];
        }
        var spells = new HashSet<string> { resRef };
        var features = SpellFeatures(resRef, spells, depth: 0);
        var harmful = features.Select(f => f.Opcode).Where(Harmful.ContainsKey).ToHashSet();
        var damage = features.Where(f => f.Opcode == 12).Select(f => f.Parameter2 >> 16).ToHashSet();
        var hasSave = features.Any(f => (f.SaveType & 0x1F) != 0);
        var checksMagicResistance = features.Any(f => f is { Target: 2, Resist: 1 });

        var found = new List<(int Order, string ResRef, JsonArray Reasons)>();
        foreach (var remedy in Remedies)
        {
            var prevented = new SortedSet<string>(StringComparer.Ordinal);
            var cured = new SortedSet<string>(StringComparer.Ordinal);
            var resisted = new SortedDictionary<string, uint>(StringComparer.Ordinal);
            bool wholeSpell = false, wholeSpellCured = false, blocked = false;
            uint saves = 0, magicResistance = 0;
            foreach (var effect in remedy.Effects)
            {
                switch (effect.Opcode)
                {
                    case 101 when harmful.Contains((int)effect.Parameter2): // immunity to an effect
                        prevented.Add(Harmful[(int)effect.Parameter2]);
                        break;
                    case 206 when spells.Contains(effect.Resource): // protection from this very spell
                        wholeSpell = true;
                        break;
                    case 102 when features.Any(f => f.Power == effect.Parameter1): // immunity to a spell level
                        blocked = true;
                        break;
                    case 321 when spells.Contains(effect.Resource): // removes the effects of this spell
                        wholeSpellCured = true;
                        break;
                    case 166 when checksMagicResistance:
                        magicResistance = Math.Max(magicResistance, effect.Parameter1);
                        break;
                    case >= 33 and <= 37 when hasSave && (int)effect.Parameter1 >= 5: // small bonuses are not worth mentioning
                        saves = Math.Max(saves, effect.Parameter1);
                        break;
                    default:
                        if (Resistances.TryGetValue(effect.Opcode, out var resistance) && damage.Contains(resistance.Type) && (int)effect.Parameter1 > 0)
                        {
                            resisted[resistance.Name] = Math.Max(resisted.GetValueOrDefault(resistance.Name), effect.Parameter1);
                        }
                        else if (Cures.TryGetValue(effect.Opcode, out var ends))
                        {
                            cured.UnionWith(ends.Where(harmful.Contains).Select(op => Harmful[op]));
                        }
                        break;
                }
            }
            cured.ExceptWith(prevented);

            var reasons = new JsonArray();
            if (wholeSpell || prevented.Count > 0)
            {
                reasons.Add(new JsonObject { ["kind"] = "immune", ["effects"] = Names(wholeSpell ? [] : prevented) });
            }
            else if (blocked)
            {
                reasons.Add(new JsonObject { ["kind"] = "block" });
            }
            foreach (var (type, percent) in resisted)
            {
                reasons.Add(new JsonObject { ["kind"] = "resist", ["damage"] = type, ["percent"] = percent });
            }
            if (!wholeSpell && (wholeSpellCured || cured.Count > 0))
            {
                reasons.Add(new JsonObject { ["kind"] = "cure", ["effects"] = Names(wholeSpellCured ? [] : cured) });
            }
            if (saves > 0)
            {
                reasons.Add(new JsonObject { ["kind"] = "saves", ["bonus"] = saves });
            }
            if (magicResistance > 0)
            {
                reasons.Add(new JsonObject { ["kind"] = "magicResistance", ["percent"] = magicResistance });
            }
            if (reasons.Count > 0)
            {
                found.Add((Array.IndexOf(Kinds, reasons[0]!["kind"]!.GetValue<string>()), remedy.ResRef, reasons));
            }
        }
        return new JsonArray(found.OrderBy(f => f.Order).ThenBy(f => f.ResRef, StringComparer.Ordinal)
            .Select(f => (JsonNode)new JsonObject { ["id"] = f.ResRef, ["reasons"] = f.Reasons }).ToArray());

        static JsonArray Names(IEnumerable<string> names) => new(names.Select(n => (JsonNode)n).ToArray());
    }

    /// <summary>The effects of the highest-level ability, with EFF files resolved and the spells it casts included.</summary>
    private List<Feature> SpellFeatures(string resRef, HashSet<string> seen, int depth)
    {
        var spl = _game.Require(resRef, "SPL");
        var result = new List<Feature>();
        int abilities = spl.U16(0x68);
        if (abilities == 0)
        {
            return result;
        }
        foreach (var feature in Features(spl, (int)spl.U32(0x64) + 0x28 * (abilities - 1)))
        {
            var effect = feature;
            if (effect.Opcode == 177 && _game.Get(effect.Resource, "EFF") is { } eff) // effect for certain creatures only
            {
                effect = effect with { Opcode = (int)eff.U32(0x10), Parameter1 = eff.U32(0x1C), Parameter2 = eff.U32(0x20), Resource = eff.ResRef(0x30) };
            }
            result.Add(effect);
            if (effect.Opcode is 146 or 148 or 326 or 333 && depth < 2 && _game.Has(effect.Resource, "SPL") && seen.Add(effect.Resource))
            {
                result.AddRange(SpellFeatures(effect.Resource, seen, depth + 1));
            }
        }
        return result;
    }

    /// <summary>The feature blocks of one ability. Items and spells store them the same way.</summary>
    private static IEnumerable<Feature> Features(byte[] data, int ability)
    {
        int table = (int)data.U32(0x6A), count = data.U16(ability + 0x1E), first = data.U16(ability + 0x20);
        for (var i = 0; i < count; i++)
        {
            var o = table + 0x30 * (first + i);
            yield return new Feature(data.U16(o), data[o + 2], data[o + 3], data.U32(o + 4), data.U32(o + 8), data[o + 0x0D], data.ResRef(o + 0x14), data.U32(o + 0x24));
        }
    }

    /// <summary>String reference of the identified item, or of the unidentified one if the game has no text for it.</summary>
    private uint Text(byte[] item, int identified, int unidentified) =>
        _game.String(item.U32(identified)) != "" ? item.U32(identified) : item.U32(unidentified);
}
