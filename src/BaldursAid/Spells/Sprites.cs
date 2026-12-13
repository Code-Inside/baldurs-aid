using System.Text.RegularExpressions;
using BaldursAid.Imaging;
using BaldursAid.InfinityEngine;

namespace BaldursAid.Spells;

/// <summary>A visual effect (VVC, or a bare BAM) with its display options and rendered frames.</summary>
internal sealed class Effect
{
    public required string Name { get; init; }
    public required Bam Bam { get; init; }

    /// <summary>Additive effect: brightness becomes alpha.</summary>
    public bool Blended { get; init; }
    public bool Translucent { get; init; }
    public int X { get; init; }
    public int Y { get; init; }

    /// <summary>Height above the ground.</summary>
    public int Z { get; set; }
    public bool Loop { get; set; }
    public List<Sprite> Frames { get; set; } = [];
}

/// <summary>Turns game graphics into sprites: coloured figures, creatures, effects and icons.</summary>
internal sealed partial class Sprites(GameArchive game)
{
    /// <summary>Length of the casting phase in frames.</summary>
    public const int CastFrames = 30;

    /// <summary>The casting glow sits at the height of the hands.</summary>
    public const int GlowHeight = 38;

    /// <summary>Colour gradients of the mage figure: metal, minor, major, skin, leather, armor, hair.</summary>
    private static readonly int[] FigureColors = [25, 81, 126, 12, 98, 113, 2];

    /// <summary>Effects the engine ties to an opcode; they are not named in the spell file.</summary>
    public static readonly Dictionary<int, string> Hardcoded = new()
    {
        [155] = "MINORGLB", // Minor Globe of Invulnerability
        [200] = "SPTURNI2", // Spell Turning
        [201] = "SPMAGGLO", // Spell Deflection
        [259] = "SPMAGGLO", // Spell Trap
    };

    /// <summary>Opcode 141 "lighting effects": hit animation air / earth / water.</summary>
    public static readonly string[] HitBams = ["SHAIR", "SHEARTH", "SHWATER"];

    /// <summary>Air rises from the ground, the other two fall down from this height.</summary>
    private static readonly Dictionary<string, int> HitHeight = new() { ["SHAIR"] = 0, ["SHEARTH"] = 58, ["SHWATER"] = 58 };

    private static readonly Bgra Shadow = new(0, 0, 0, 110);

    private readonly Dictionary<string, List<Sprite>> _figures = [];

    /// <summary>Animation prefix -> the creature uses the placeholder palette and is coloured from its CRE file.</summary>
    private readonly Dictionary<string, bool> _falseColor = [];
    private Dictionary<int, string>? _statusIcons;

    // ---------------------------------------------------------------- figures

    /// <summary>One animation cycle of a character figure, coloured with the given gradients.</summary>
    public List<Sprite> Figure(string name, int cycle, int[]? colors = null)
    {
        var key = $"{name}/{cycle}/{string.Join(',', colors ?? [])}";
        if (!_figures.TryGetValue(key, out var frames))
        {
            var bam = new Bam(game.Require(name, "BAM"));
            Colorize(bam, colors);
            _figures[key] = frames = bam.Cycles[cycle].Select(f => bam.Rgba(f)).ToList();
        }
        return frames;
    }

    /// <summary>
    /// A standing creature facing <paramref name="direction"/> (split BAMs: G1, G11..G15; some with an extra digit 1).
    /// </summary>
    public List<Sprite> Creature(string prefix, int direction = 0, int[]? colors = null)
    {
        foreach (var suffix in (string[])["G1", "G11", "G12", "G13", "G14", "G15", "1G1"])
        {
            if (game.Get(prefix + suffix, "BAM") is not { } data)
            {
                continue;
            }
            var bam = new Bam(data);
            if (colors is { Length: > 0 } && _falseColor.GetValueOrDefault(prefix))
            {
                Colorize(bam, colors);
            }
            bam.Palette[1] = Shadow;
            if (bam.Cycles.Count > 9 + direction)
            {
                var cycle = bam.Cycles[9 + direction];
                if (cycle.Length > 0 && bam.Frames[cycle[0]].Width > 1)
                {
                    return cycle.Select(f => bam.Rgba(f)).ToList();
                }
            }
        }
        if (game.Get(prefix + "SD", "BAM") is { } standing) // Icewind Dale format (skeletons, for example): SD = stand
        {
            var bam = new Bam(standing);
            bam.Palette[1] = Shadow;
            return bam.Cycles[0].Select(f => bam.Rgba(f)).ToList();
        }
        return [];
    }

    /// <summary>Animation id of a creature -> BAM prefix from the INI file of that animation.</summary>
    public string? AnimationPrefix(uint animationId)
    {
        if (game.Text(animationId.ToString("X4"), "INI") is not { } ini)
        {
            return null;
        }
        var match = ResRefSetting().Match(ini);
        if (!match.Success)
        {
            return null;
        }
        var prefix = match.Groups[1].Value.ToUpperInvariant();
        _falseColor[prefix] = FalseColorSetting().IsMatch(ini);
        return prefix;
    }

    /// <summary>
    /// Replaces the placeholder palette of a figure.
    /// Entries 4..87 are seven gradients of 12 colours. Entries 88..255 are blocks of 8, each a mix of two
    /// gradients; which two is derived from the placeholder colours themselves.
    /// </summary>
    private void Colorize(Bam bam, int[]? colors)
    {
        var placeholder = (Bgra[])bam.Palette.Clone();
        var real = (colors ?? FigureColors).Select(Gradient).ToArray();
        for (var s = 0; s < 7; s++)
        {
            Array.Copy(real[s], 0, bam.Palette, 4 + s * 12, 12);
        }
        for (var block = 88; block < 256; block += 8)
        {
            var best = (Error: double.MaxValue, A: 0, B: 0);
            for (var a = 0; a < 7; a++)
            {
                for (var b = a; b < 7; b++)
                {
                    var error = 0.0;
                    for (var j = 0; j < 8; j++)
                    {
                        Bgra pa = placeholder[5 + a * 12 + j], pb = placeholder[5 + b * 12 + j], actual = placeholder[block + j];
                        error += Math.Abs(actual.B - (pa.B + pb.B) / 2.0) + Math.Abs(actual.G - (pa.G + pb.G) / 2.0)
                                 + Math.Abs(actual.R - (pa.R + pb.R) / 2.0);
                    }
                    if (error < best.Error)
                    {
                        best = (error, a, b);
                    }
                }
            }
            for (var j = 0; j < 8; j++)
            {
                Bgra ca = real[best.A][1 + j], cb = real[best.B][1 + j];
                bam.Palette[block + j] = new Bgra((byte)((ca.B + cb.B) / 2), (byte)((ca.G + cb.G) / 2), (byte)((ca.R + cb.R) / 2), 255);
            }
        }
        bam.Palette[1] = Shadow;
    }

    /// <summary>One row of 12 colours from MPALETTE.BMP.</summary>
    private Bgra[] Gradient(int index)
    {
        var bmp = game.Require("MPALETTE", "BMP");
        int pixels = (int)bmp.U32(10), width = bmp.I32(18), height = bmp.I32(22);
        var rowSize = (width * 3 + 3) & ~3;
        var o = pixels + (height - 1 - index) * rowSize; // BMP rows are stored bottom-up
        return Enumerable.Range(0, 12).Select(i => new Bgra(bmp[o + 3 * i], bmp[o + 3 * i + 1], bmp[o + 3 * i + 2], 255)).ToArray();
    }

    // ---------------------------------------------------------------- effects

    /// <summary>
    /// Loads an effect with its frames. A bare BAM with a few cycles plays all of them one after the other.
    /// Hit effects (air / earth / water) are grayscale in the game and get the colour of the spell school.
    /// </summary>
    public Effect Effect(string name, (int R, int G, int B)? tint = null)
    {
        var vvc = game.Get(name, "VVC");
        var loops = Hardcoded.ContainsValue(name);
        var effect = vvc is null
            ? new Effect { Name = name, Bam = new Bam(game.Require(name, "BAM")), Blended = true, Y = 1, Loop = loops }
            : new Effect
            {
                Name = name,
                Bam = new Bam(game.Require(vvc.ResRef(8), "BAM")),
                Blended = (vvc.U16(0x18) & 0x08) != 0,
                Translucent = (vvc.U16(0x18) & 0x02) != 0,
                X = vvc.I32(0x28),
                Y = vvc.I32(0x2C),
                Z = vvc.I32(0x4C),
                Loop = (vvc.U32(0x20) & 1) != 0 || loops,
            };
        var isHit = HitHeight.TryGetValue(name, out var height);
        if (isHit)
        {
            effect.Z = height;
        }

        var bam = effect.Bam;
        IEnumerable<int> frames = bam.Cycles[0];
        if (vvc is null && bam.Cycles.Count is > 1 and <= 4)
        {
            frames = bam.Cycles.Where(c => c.Length > 1).SelectMany(c => c);
        }
        effect.Frames = frames.Select(f =>
        {
            var sprite = bam.Rgba(f, effect.Blended);
            if (effect.Translucent)
            {
                sprite = sprite.Faded(0.5);
            }
            return tint is { } color && isHit ? sprite with { Image = sprite.Image.Tinted(color) } : sprite;
        }).ToList();
        return effect;
    }

    /// <summary>Frame of the casting glow at time t: cycle 0 = build-up, 1 = loop, 2 = fade-out.</summary>
    public static Sprite GlowFrame(Bam glow, int t)
    {
        int[] start = glow.Cycles[0], loop = glow.Cycles[1], end = glow.Cycles[2];
        var frame = t < start.Length ? start[t]
            : t >= CastFrames - end.Length ? end[t - (CastFrames - end.Length)]
            : loop[(t - start.Length) % loop.Length];
        return glow.Rgba(frame, blended: true);
    }

    /// <summary>Colour of a casting glow as #rrggbb: the average of its 60 brightest pixels.</summary>
    public string GlowColor(string name)
    {
        var bam = new Bam(game.Require(name, "BAM"));
        var data = bam.Rgba(bam.Cycles[1][bam.Cycles[1].Length / 2]).Image.Data;
        var brightest = Enumerable.Range(0, data.Length / 4)
            .Select(i => (R: (int)data[4 * i], G: (int)data[4 * i + 1], B: (int)data[4 * i + 2]))
            .OrderByDescending(p => Math.Max(p.R, Math.Max(p.G, p.B)))
            .Take(60)
            .ToList();
        var n = brightest.Count;
        return $"#{brightest.Sum(p => p.R) / n:x2}{brightest.Sum(p => p.G) / n:x2}{brightest.Sum(p => p.B) / n:x2}";
    }

    // ---------------------------------------------------------------- icons

    /// <summary>
    /// Status icon on the portrait (opcode 142), three times enlarged. Uses the icon's own BAM if STATDESC.2DA
    /// names one, otherwise STATES.BAM starting at cycle 65.
    /// </summary>
    public Raster StatusIcon(int index)
    {
        if (_statusIcons is null)
        {
            _statusIcons = [];
            foreach (var line in Bytes.Lines(game.Text("STATDESC", "2DA") ?? "").Skip(3))
            {
                var words = Bytes.Words(line);
                if (words.Length >= 3 && int.TryParse(words[0], out var number))
                {
                    _statusIcons[number] = words[2];
                }
            }
        }
        var own = _statusIcons.GetValueOrDefault(index, "****");
        var hasOwn = own != "****" && game.Has(own, "BAM");
        var bam = new Bam(game.Require(hasOwn ? own : "STATES", "BAM"));
        var image = bam.Rgba(bam.Cycles[hasOwn ? 0 : index + 65][0]).Image;
        return image.Resized(image.Width * 3, image.Height * 3);
    }

    /// <summary>First frame of a spell icon, or null if the BAM does not exist.</summary>
    public Raster? SpellIcon(string name)
    {
        if (game.Get(name, "BAM") is not { } data)
        {
            return null;
        }
        var bam = new Bam(data);
        return bam.Rgba(bam.Cycles[0][0]).Image;
    }

    [GeneratedRegex(@"resref=(\w+)")]
    private static partial Regex ResRefSetting();

    [GeneratedRegex(@"false_color=1|\[monster_layered\]|\[character")]
    private static partial Regex FalseColorSetting();
}
