using BaldursAid.Imaging;

namespace BaldursAid.Scenes;

internal readonly record struct Point(double X, double Y);

/// <summary>A sprite placed in a scene. Layers are drawn in ascending <see cref="Order"/> (usually the ground position).</summary>
internal readonly record struct Layer(double Order, Sprite Sprite, Point At);

/// <summary>The animation of one spell: frames of equal size, divided into named phases (cast, travel, hit ...).</summary>
internal sealed class Scene(int width, int height)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public List<Raster> Frames { get; } = [];

    public List<(string Label, int Start)> Phases { get; } = [];

    /// <summary>Starts a new phase at the next frame.</summary>
    public void Phase(string label) => Phases.Add((label, Frames.Count));

    /// <summary>Adds a frame: the overlay first, then the layers back to front.</summary>
    public void Add(IEnumerable<Layer> layers, Raster? overlay = null)
    {
        var canvas = new Raster(Width, Height);
        if (overlay is not null)
        {
            canvas.Composite(overlay, 0, 0);
        }
        foreach (var layer in layers.OrderBy(l => l.Order))
        {
            canvas.Composite(layer.Sprite.Image, (int)(layer.At.X - layer.Sprite.CenterX), (int)(layer.At.Y - layer.Sprite.CenterY));
        }
        Frames.Add(canvas);
    }
}
