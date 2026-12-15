using System.Text.Json.Nodes;

namespace BaldursAid.Spells;

/// <summary>A game text in every language of the web app.</summary>
internal sealed record Translated(string De, string En)
{
    public JsonObject ToJson() => new() { ["de"] = De, ["en"] = En };
}

/// <summary>A creature a spell summons. Gender as in GENDER.IDS: 6 = summoned, 9 = summoned demon, ...</summary>
internal sealed record Summon(string Creature, uint NameRef, string? AnimationPrefix, int[] Colors, int Gender);

/// <summary>The projectile of a spell (PRO file). The area fields are only set for area projectiles.</summary>
internal sealed class Projectile
{
    public string? Name { get; init; }
    public string Bam { get; set; } = "";
    public bool Area { get; init; }

    /// <summary>The projectile graphic is not in the game data but assigned by hand.</summary>
    public bool Assumed { get; set; }

    /// <summary>Explosion type (FIREBALL.IDS).</summary>
    public int? Explosion { get; init; }
    public int Cone { get; init; }
    public int Radius { get; init; }
    public string Vvc { get; init; } = "";
    public string Spread { get; init; } = "";
    public string Ring { get; init; } = "";
}

/// <summary>Everything the build knows about one spell.</summary>
internal sealed class Spell
{
    public required string ResRef { get; init; }
    public required string Name { get; init; }
    public int Level { get; init; }

    /// <summary>BAM of the casting glow of the spell school.</summary>
    public string? Glow { get; init; }
    public string BookIcon { get; init; } = "";

    /// <summary>BAM/VVC effects played on the target.</summary>
    public List<string> Effects { get; set; } = [];

    /// <summary>Numbers of the status icons shown on the portrait.</summary>
    public List<int> Icons { get; set; } = [];

    /// <summary>Number of mirror images around the caster (0 = none).</summary>
    public int Mirror { get; set; }

    /// <summary>Projectile number of the spell (0 = none).</summary>
    public int ProjectileNumber { get; set; }

    public string School { get; set; } = "none";
    public uint NameRef { get; set; }
    public uint DescriptionRef { get; set; }

    /// <summary>Secondary type: the protection class that spell removers look at.</summary>
    public int SecondaryType { get; set; }
    public List<string> Classes { get; set; } = [];
    public int Target { get; set; }
    public int Range { get; set; }
    public int CastTime { get; set; }
    public List<Summon> Summons { get; } = [];

    /// <summary>Effects played at the target point (summoning portals).</summary>
    public List<string> AtPoint { get; } = [];

    /// <summary>Effects in the centre of the area, or on the caster. Only set by fix files.</summary>
    public List<string> Center { get; set; } = [];
    public bool Blur { get; set; }

    /// <summary>A fix file exists for this spell.</summary>
    public bool Fixed { get; set; }
    public Projectile? Projectile { get; set; }

    /// <summary>The hit effect is not in the game data but assigned by hand.</summary>
    public bool HitAssumed { get; set; }
    public string? GlowColor { get; set; }
    public (int R, int G, int B)? Tint { get; set; }

    /// <summary>Scene type: self, single, area, summon or special.</summary>
    public string Scene { get; set; } = "single";
    public bool AroundSelf { get; set; }

    public bool IsArcane => ResRef.StartsWith("SPWI", StringComparison.Ordinal);
}
