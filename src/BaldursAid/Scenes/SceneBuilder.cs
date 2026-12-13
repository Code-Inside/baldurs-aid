using BaldursAid.Imaging;
using BaldursAid.InfinityEngine;
using BaldursAid.Spells;

namespace BaldursAid.Scenes;

/// <summary>Stages a spell: a caster, targets where needed, and the effects of the spell in the right order.</summary>
internal sealed class SceneBuilder(GameArchive game, Sprites sprites)
{
    // Enemy figures are mages in different colours.
    private static readonly int[] EnemyColors = [30, 60, 54, 12, 23, 30, 3];
    private static readonly int[] Enemy2Colors = [27, 39, 58, 14, 23, 66, 0];

    /// <summary>Priest spells are cast by a cleric in armor.</summary>
    private static readonly int[] ClericColors = [30, 47, 84, 12, 23, 30, 3];

    private static readonly (int X, int Y)[] MirrorImages = [(-26, -6), (24, -4), (-10, 10), (14, 8)];

    private (string Model, int[]? Colors) _caster = ("CHMW1", null);

    public Scene Build(Spell spell)
    {
        _caster = spell.IsArcane ? ("CHMW1", null) : ("CHMC4", ClericColors);
        if (SpellBook.Special.GetValueOrDefault(spell.ResRef) == "timestop")
        {
            return TimeStop(spell);
        }
        return spell.Scene switch
        {
            "self" => Self(spell),
            "single" => Single(spell),
            "area" => Area(spell),
            "summon" => Summon(spell),
            _ => throw new InvalidOperationException($"No scene of type '{spell.Scene}'"),
        };
    }

    // ---------------------------------------------------------------- building blocks

    /// <summary>
    /// Frames of a figure that casts or stands. Direction 0 = south, 4 = west, 8 = north; negative values are
    /// mirrored (facing east). Without colours it is the caster of the current spell, otherwise a mage in those colours.
    /// </summary>
    private List<Sprite> Actor(bool casting, int direction, int[]? colors = null)
    {
        var (model, figureColors) = colors is null ? _caster : ("CHMW1", colors);
        var cycle = Math.Abs(direction);
        var frames = casting ? sprites.Figure(model + "CA", cycle, figureColors) : sprites.Figure(model + "G1", 9 + cycle, figureColors);
        return direction < 0 ? frames.Select(f => f.Mirrored()).ToList() : frames;
    }

    /// <summary>Cast phase: the figure casts with the glow of the spell school. <paramref name="others"/> adds more layers.</summary>
    private void CastPhase(Scene scene, Spell spell, Point caster, int direction, Func<int, IEnumerable<Layer>> others)
    {
        var glow = spell.Glow is { } name ? new Bam(game.Require(name, "BAM")) : null;
        var cast = Actor(casting: true, direction);
        scene.Phase("cast");
        for (var t = 0; t < Sprites.CastFrames; t++)
        {
            List<Layer> layers = [new(caster.Y, cast[Math.Min(t, cast.Count - 1)], caster), .. others(t)];
            if (glow is not null)
            {
                layers.Add(new Layer(caster.Y + 1, Sprites.GlowFrame(glow, t), new Point(caster.X, caster.Y - Sprites.GlowHeight)));
            }
            scene.Add(layers);
        }
    }

    /// <summary>The projectile flies from start to end in front of the <paramref name="background"/> layers.</summary>
    private void TravelPhase(Scene scene, Projectile projectile, Point start, Point end, Func<int, IEnumerable<Layer>> background, int steps = 12)
    {
        var bam = new Bam(game.Require(projectile.Bam, "BAM"));
        var cycle = bam.Cycles[bam.Cycles.Count >= 5 ? 4 : 0]; // 0 = south ... 4 = west; mirrored = east
        scene.Phase("travel");
        for (var t = 0; t < steps; t++)
        {
            var k = (t + 1) / (double)steps;
            var position = new Point(start.X + (end.X - start.X) * k, start.Y + (end.Y - start.Y) * k);
            scene.Add([.. background(t), new Layer(999, bam.Rgba(cycle[t % cycle.Length], blended: true).Mirrored(), position)]);
        }
    }

    /// <summary>Layers of a list of effects at time e (frames since the effects started).</summary>
    private static IEnumerable<Layer> EffectLayers(List<Effect> effects, int e, Point at) => effects
        .Where(v => v.Frames.Count > 0 && (e < v.Frames.Count || v.Loop))
        .Select(v => new Layer(at.Y + v.Y, v.Frames[e % v.Frames.Count], new Point(at.X + v.X, at.Y + v.Y - v.Z)));

    private static int Longest(IEnumerable<Effect> effects) => effects.Select(v => v.Frames.Count).DefaultIfEmpty(0).Max();

    private static Sprite Cycled(List<Sprite> frames, int t) => frames[t / 2 % frames.Count];

    // ---------------------------------------------------------------- scenes

    /// <summary>A spell on the caster.</summary>
    private Scene Self(Spell spell)
    {
        var scene = new Scene(220, 220);
        var me = new Point(110, 165);
        var stand = Actor(casting: false, 0);
        var effects = spell.Effects.Concat(spell.Center).Select(e => sprites.Effect(e, spell.Tint)).ToList();
        foreach (var effect in effects.Skip(spell.Effects.Count))
        {
            effect.Loop = true; // permanent effects assigned by hand keep running
        }
        CastPhase(scene, spell, me, 0, _ => []);
        scene.Phase("effect");
        var length = Math.Max(36, Longest(effects));
        for (var e = 0; e < length; e++)
        {
            var figure = Cycled(stand, e);
            List<Layer> layers = [new(me.Y, figure, me), .. EffectLayers(effects, e, me)];
            foreach (var (dx, dy) in MirrorImages.Take(spell.Mirror))
            {
                layers.Add(new Layer(me.Y + dy, figure.Faded(0.55), new Point(me.X + dx, me.Y + dy)));
            }
            if (spell.Blur) // Blur: flickering after-images close to the figure
            {
                int[] offsets = [-7, 7, -13];
                for (var k = 0; k < offsets.Length; k++)
                {
                    if ((e + k) % 3 != 0)
                    {
                        layers.Add(new Layer(me.Y - 1, figure.Faded(0.35), new Point(me.X + offsets[k], me.Y)));
                    }
                }
            }
            scene.Add(layers);
        }
        return scene;
    }

    /// <summary>A spell on one enemy.</summary>
    private Scene Single(Spell spell)
    {
        var scene = new Scene(440, 220);
        Point me = new(100, 165), foe = new(340, 165);
        var stand = Actor(casting: false, -4);
        var enemy = Actor(casting: false, 4, EnemyColors);
        var effects = spell.Effects.Select(e => sprites.Effect(e, spell.Tint)).ToList();
        IEnumerable<Layer> Foe(int t) => [new(foe.Y, Cycled(enemy, t), foe)];
        IEnumerable<Layer> Background(int t) => [new(me.Y, Cycled(stand, t), me), .. Foe(t)];

        CastPhase(scene, spell, me, -4, Foe);
        if (spell.Projectile is { } projectile && !SpellBook.NoTravel.Contains(projectile.Bam))
        {
            TravelPhase(scene, projectile, new Point(me.X + 18, me.Y - 36), new Point(foe.X, foe.Y - 32), Background);
        }
        scene.Phase("hit");
        var length = Math.Max(30, Longest(effects));
        for (var e = 0; e < length; e++)
        {
            scene.Add([.. Background(e), .. EffectLayers(effects, e, foe)]);
        }
        return scene;
    }

    /// <summary>A spell on an area with three enemies in it.</summary>
    private Scene Area(Spell spell)
    {
        var projectile = spell.Projectile is { Area: true } area ? area
            : throw new InvalidOperationException("An area scene needs an area projectile");
        var scene = new Scene(460, 260);
        Point me = new(70, 200), centre = new(320, 160);
        (Point Position, int[] Colors, int Direction)[] foes =
            [(new(270, 150), EnemyColors, 4), (new(350, 135), Enemy2Colors, 3), (new(335, 195), EnemyColors, 5)];
        var stand = Actor(casting: false, -4);
        var enemies = foes.Select(f => (f.Position, Frames: Actor(casting: false, f.Direction, f.Colors))).ToList();
        var cone = projectile.Cone != 0 && game.Get(SpellBook.ConeBams.GetValueOrDefault(projectile.Name ?? "", ""), "BAM") is { } coneData
            ? new Bam(coneData)
            : null;
        if (spell.AroundSelf) // area around the caster (Sunfire, for example)
        {
            me = new Point(centre.X - 12, centre.Y + 8);
            stand = Actor(casting: false, 0);
        }
        IEnumerable<Layer> Foes(int t) => enemies.Select(e => new Layer(e.Position.Y, Cycled(e.Frames, t), e.Position));
        IEnumerable<Layer> Background(int t) => [new(me.Y, Cycled(stand, t), me), .. Foes(t)];

        CastPhase(scene, spell, me, spell.AroundSelf ? 0 : -4, Foes);
        if (!SpellBook.NoTravel.Contains(projectile.Bam) && !spell.AroundSelf)
        {
            TravelPhase(scene, projectile, new Point(me.X + 18, me.Y - 36), new Point(centre.X, centre.Y - 20), Background);
        }

        var radiusX = Math.Min(projectile.Radius * 0.42, 120);
        var radiusY = radiusX * 0.72;
        var outline = new Raster(scene.Width, scene.Height);
        if (cone is null)
        {
            outline.DrawEllipse(centre.X - radiusX, centre.Y - radiusY, centre.X + radiusX, centre.Y + radiusY, (255, 255, 255, 70));
        }
        var central = new[] { projectile.Vvc, projectile.Spread }.Concat(spell.Center)
            .Where(n => n != "" && game.HasGraphic(n)).Select(n => sprites.Effect(n)).ToList();
        var ring = projectile.Ring != "" && game.Has(projectile.Ring, "BAM") ? sprites.Effect(projectile.Ring) : null;
        var hits = spell.Effects.Select(e => sprites.Effect(e, spell.Tint)).ToList();
        var hardcoded = projectile.Explosion is { } explosion ? SpellBook.HardcodedAreas.GetValueOrDefault(explosion, ("", [])) : ("", []);
        var hardBams = hardcoded.Bams.Where(n => game.Has(n, "BAM")).Select(n => new Bam(game.Require(n, "BAM"))).ToList();
        (double Angle, double Distance)[] scatter =
            [(0.3, .75), (1.2, .5), (2.1, .8), (3.0, .45), (3.9, .8), (4.8, .55), (5.6, .8), (0.9, .15), (2.6, .2), (4.4, .1)];
        var spots = scatter
            .Select(s => new Point(centre.X + Math.Cos(s.Angle) * radiusX * s.Distance, centre.Y + Math.Sin(s.Angle) * radiusY * s.Distance))
            .ToList();

        scene.Phase("impact");
        var length = Math.Max(hardBams.Count > 0 || cone is not null ? 44 : 30,
            Math.Max(Longest(central.Concat(hits)), ring is null ? 0 : ring.Frames.Count + 6));
        for (var e = 0; e < Math.Min(length, 50); e++)
        {
            List<Layer> layers = [.. Background(e), .. EffectLayers(central, e, centre)];
            foreach (var enemy in enemies)
            {
                layers.AddRange(EffectLayers(hits, e, enemy.Position));
            }
            if (ring is not null && e < ring.Frames.Count + 6) // a ring of sprites growing to the edge of the area
            {
                var grow = Math.Min(1.0, (e + 1) / 6.0);
                for (var i = 0; i < 12; i++)
                {
                    var angle = 2 * Math.PI * i / 12;
                    var p = new Point(centre.X + Math.Cos(angle) * radiusX * grow, centre.Y + Math.Sin(angle) * radiusY * grow);
                    layers.Add(new Layer(p.Y, ring.Frames[Math.Min(e, ring.Frames.Count - 1)], p));
                }
            }
            if (hardBams.Count > 0 && hardcoded.Kind == "tiles") // ground tiles: build-up first, then the loop
            {
                int[] first = hardBams[0].Cycles[0], loop = hardBams[^1].Cycles[0];
                var glow = hardcoded.Bams[0] != "WEBC"; // tendrils and grease have a black background (additive), the web has not
                for (var i = 0; i < spots.Count; i++)
                {
                    var t = e - i % 3;
                    if (t < 0)
                    {
                        continue;
                    }
                    var tile = hardBams.Count > 1 && t < first.Length
                        ? hardBams[0].Rgba(first[t], glow)
                        : hardBams[^1].Rgba(loop[t % loop.Length], glow);
                    layers.Add(new Layer(spots[i].Y - 40, tile, spots[i]));
                }
            }
            if (hardBams.Count > 0 && hardcoded.Kind == "rain") // chunks fall one after the other at changing spots
            {
                for (var i = 0; i < spots.Count; i++)
                {
                    var cycle = hardBams[0].Cycles[i % hardBams[0].Cycles.Count];
                    var t = e - i * 4;
                    if (t >= 0 && t % (cycle.Length + 8) < cycle.Length)
                    {
                        layers.Add(new Layer(spots[i].Y + 1, hardBams[0].Rgba(cycle[t % (cycle.Length + 8)], blended: true), spots[i]));
                    }
                }
            }
            if (cone is not null) // cone: the graphic several times along the line to the target
            {
                var cycle = cone.Cycles[cone.Cycles.Count >= 5 ? 4 : 0];
                double[] steps = [0.2, 0.45, 0.7, 0.95];
                for (var i = 0; i < steps.Length; i++)
                {
                    var t = e - i * 2;
                    if (t >= 0 && t < cycle.Length * 2)
                    {
                        var p = new Point(me.X + (centre.X - me.X) * steps[i], me.Y - 20 + (centre.Y - me.Y) * steps[i] + 20);
                        var frame = cone.Rgba(cycle[t % cycle.Length], blended: true);
                        layers.Add(new Layer(p.Y + 2, cone.Cycles.Count >= 5 ? frame.Mirrored() : frame, p));
                    }
                }
            }
            if (hardBams.Count > 0 && hardcoded.Kind == "pillars") // pillars: once, staggered, on the targets and next to them
            {
                var targets = enemies.Select(en => en.Position).Concat(spots.Take(3)).ToList();
                for (var i = 0; i < targets.Count; i++)
                {
                    var bam = hardBams[i % hardBams.Count];
                    var t = e - i * 3;
                    if (t >= 0 && t < bam.Cycles[0].Length)
                    {
                        layers.Add(new Layer(targets[i].Y + 1, bam.Rgba(bam.Cycles[0][t], blended: true), targets[i]));
                    }
                }
            }
            scene.Add(layers, outline);
        }
        return scene;
    }

    /// <summary>A summoning: portal effect, the creature fades in and then stands there.</summary>
    private Scene Summon(Spell spell)
    {
        var scene = new Scene(440, 240);
        Point me = new(100, 180), spot = new(320, 175);
        var stand = Actor(casting: false, -4);
        var portal = spell.AtPoint.Where(game.HasGraphic).Select(n => sprites.Effect(n)).ToList();
        var summon = spell.Summons[^1];
        var creature = summon.AnimationPrefix is { } prefix ? sprites.Creature(prefix, colors: summon.Colors) : [];
        IEnumerable<Layer> Background(int t) => [new(me.Y, Cycled(stand, t), me)];

        CastPhase(scene, spell, me, -4, _ => []);
        scene.Phase("summon");
        var length = Math.Max(20, Longest(portal));
        var half = length / 2;
        for (var e = 0; e < length; e++)
        {
            List<Layer> layers = [.. Background(e), .. EffectLayers(portal, e, spot)];
            if (creature.Count > 0 && e > half)
            {
                layers.Add(new Layer(spot.Y - 1, Cycled(creature, e).Faded((e - half) / (double)(length - half)), spot));
            }
            scene.Add(layers);
        }
        scene.Phase("result");
        for (var e = 0; e < 30; e++)
        {
            List<Layer> layers = [.. Background(e)];
            if (creature.Count > 0)
            {
                layers.Add(new Layer(spot.Y, Cycled(creature, e), spot));
            }
            scene.Add(layers);
        }
        return scene;
    }

    /// <summary>Re-created by hand: a shock wave, after which everybody but the caster stands still in gray.</summary>
    private Scene TimeStop(Spell spell)
    {
        var scene = new Scene(440, 240);
        var me = new Point(130, 180);
        (Point Position, int[] Colors, int Direction)[] foes = [(new(300, 160), EnemyColors, 4), (new(350, 200), Enemy2Colors, 5)];
        var stand = Actor(casting: false, -4);
        var enemies = foes.Select(f => (f.Position, Frames: Actor(casting: false, f.Direction, f.Colors))).ToList();
        IEnumerable<Layer> Foes(int t) => enemies.Select(e => new Layer(e.Position.Y, Cycled(e.Frames, t), e.Position));

        CastPhase(scene, spell, me, -4, Foes);
        var frozen = enemies.Select(e => new Layer(e.Position.Y, Cycled(e.Frames, Sprites.CastFrames + 6).Grayscale(), e.Position)).ToList();
        scene.Phase("timestop");
        for (var e = 0; e < 16; e++)
        {
            var wave = new Raster(scene.Width, scene.Height);
            var radius = 12 + e * 26;
            foreach (var (inset, alpha) in ((int, int)[])[(0, 150), (6, 90), (12, 40)])
            {
                var r = radius - inset;
                wave.DrawEllipse(me.X - r, me.Y - 30 - r * 0.7, me.X + r, me.Y - 30 + r * 0.7,
                    (190, 215, 255, (byte)Math.Max(0, alpha - e * 6)), thickness: 3);
            }
            scene.Add([new(me.Y, Cycled(stand, e), me), .. e >= 6 ? frozen : Foes(Sprites.CastFrames + e)], wave);
        }
        scene.Phase("after");
        for (var e = 0; e < 36; e++)
        {
            scene.Add([new(me.Y, Cycled(stand, e), me), .. frozen]);
        }
        return scene;
    }
}
