using Godot;

namespace OpenPathologic.Godot;

/// <summary>The drawn stand-in for the Bachelor's model in the inventory's bag view, used when the model does not load: a man in a
/// long coat, almost black, with a faint lighter edge, after our mockup v3 (2026-12-22). Our own drawing; no game or mod art.
/// Coordinates are units of a 340×680 area, x from its centre line. Not thread-safe.</summary>
internal sealed partial class InventoryFigureDrawing : Control
{
    private static readonly Color Body = new(0.11f, 0.1f, 0.095f);
    private static readonly Color Edge = new(0.24f, 0.23f, 0.22f);
    private static readonly Color Fold = new(0.07f, 0.065f, 0.06f);

    private static readonly float[][] Shapes =
    [
        // Trousers.
        [-46, 768, -12, 768, -14, 828, -43, 828], [12, 768, 46, 768, 43, 828, 14, 828],
        // Boots.
        [-45, 808, -14, 808, -12, 855, -17, 864, -60, 864, -60, 850, -45, 838],
        [14, 808, 45, 808, 45, 838, 60, 850, 60, 864, 17, 864, 12, 855],
        // Sleeves.
        [-69, 368, -82, 385, -91, 480, -94, 563, -91, 626, -71, 628, -69, 563, -65, 480, -62, 396],
        [69, 368, 82, 385, 91, 480, 94, 563, 91, 626, 71, 628, 69, 563, 65, 480, 62, 396],
        // Coat, long and flared, under a raised collar.
        [-18, 346, -45, 353, -69, 368, -74, 384, -67, 492, -65, 563, -74, 659, -83, 763, -33, 772, 0, 767, 33, 772, 83, 763,
            74, 659, 65, 563, 67, 492, 74, 384, 69, 368, 45, 353, 18, 346],
        // Neck.
        [-10, 316, 10, 316, 11, 349, -11, 349],
        // Collar.
        [-16, 330, -31, 337, -40, 358, -16, 373, 0, 356, 16, 373, 40, 358, 31, 337, 16, 330, 0, 347]
    ];

    public override void _Draw()
    {
        // The shapes were drawn on a 340×680 area whose top is 206 units below the window's top; scale to this control.
        var scale = new Vector2(Size.X / 340, Size.Y / 680);
        Vector2 Point(float x, float y) => new Vector2(170 + x, y - 206) * scale;

        foreach (float[] shape in Shapes)
        {
            var points = new Vector2[shape.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = Point(shape[2 * i], shape[2 * i + 1]);
            DrawColoredPolygon(points, Body);
            DrawPolyline([.. points, points[0]], Edge, 1.5f, antialiased: true);
        }
        // Head and hands.
        DrawCircle(Point(0, 292), 25 * scale.Y, Body);
        DrawArc(Point(0, 292), 25 * scale.Y, Mathf.Pi * 0.75f, Mathf.Pi * 1.75f, 24, Edge, 1.5f, antialiased: true);
        foreach (float x in new[] { -78f, 78f })
        {
            DrawCircle(Point(x, 640), 11 * scale.Y, Body);
            DrawArc(Point(x, 640), 11 * scale.Y, Mathf.Pi * 0.6f, Mathf.Pi * 1.6f, 12, Edge, 1.2f, antialiased: true);
        }
        // The coat's opening, belt and folds, a shade darker than the cloth.
        DrawLine(Point(0, 356), Point(1, 767), Fold, 2, antialiased: true);
        DrawRect(new Rect2(Point(-62, 562), new Vector2(124, 10) * scale), Fold);
        foreach ((float from, float to) in new[] { (-30f, -42f), (-50f, -66f), (30f, 42f), (50f, 66f) })
            DrawLine(Point(from, 600), Point(to, 760), Fold, 1.5f, antialiased: true);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized) QueueRedraw();
    }
}
