using Godot;
using OpenPathologic.Formats;

namespace OpenPathologic.Godot;

/// <summary>The picture over everything while a scene is built, which stops the frames for some seconds: one of the seven
/// <c>loading_wide_bk*.tex</c> of <c>Textures.vfs</c>. No script or form names them, so when each one shows is a hypothesis: any, at random.
/// The bar below is ours. The caller frees it. Main thread only.</summary>
internal sealed partial class LoadingScreen : CanvasLayer
{
    private const int PictureCount = 7;
    private const float BarHeight = 6;
    private const ulong DrawMilliseconds = 60;
    private static LoadingScreen? _shown;
    private readonly ColorRect _bar = new() { Color = new Color("a89c8c"), Scale = new Vector2(0, 1) };
    private ulong _drawn;
    private double _done;

    private LoadingScreen(Texture2D? art)
    {
        ProcessMode = ProcessModeEnum.Always;
        // Over the fades of the doors.
        Layer = 101;
        AddToGroup(nameof(LoadingScreen));
        var picture = new TextureRect
        {
            Texture = art,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale
        };
        picture.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var dark = new ColorRect { Color = Colors.Black };
        dark.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(dark);
        AddChild(picture);
        foreach (ColorRect rect in new[] { new ColorRect { Color = new Color(0, 0, 0, 0.6f) }, _bar })
        {
            rect.SetAnchorsPreset(Control.LayoutPreset.BottomWide);
            rect.OffsetTop = -BarHeight;
            AddChild(rect);
        }
        _shown = this;
    }

    public override void _ExitTree()
    {
        if (_shown == this) _shown = null;
    }

    /// <summary>How much is loaded, from 0 to 1.</summary>
    internal static double Done => _shown?._done ?? 0;

    /// <summary>Says how much is loaded, from 0 to 1, and draws it at once: nothing else draws while a scene is built. It never goes back.
    /// Without a screen nothing happens.</summary>
    internal static void Report(double done)
    {
        if (_shown is not { } screen || !screen.IsInsideTree() || done <= screen._done) return;
        screen._done = Math.Min(1, done);
        if (Time.GetTicksMsec() - screen._drawn < DrawMilliseconds || DisplayServer.GetName() == "headless") return;
        // Straight to the server: a control only passes its place on with the next frame.
        RenderingServer.CanvasItemSetTransform(screen._bar.GetCanvasItem(),
            new Transform2D(new Vector2((float)screen._done, 0), Vector2.Down, screen._bar.Position));
        // Only the picture: the scene behind it, half built, took a slow graphics card most of the wait (ENG-146).
        Rid viewport = screen.GetViewport().GetViewportRid();
        RenderingServer.ViewportSetDisable3D(viewport, true);
        RenderingServer.ForceDraw();
        RenderingServer.ViewportSetDisable3D(viewport, screen.GetViewport().Disable3D);
        // From the end of the drawing, or a slow one would leave no time to build.
        screen._drawn = Time.GetTicksMsec();
    }

    // A lost picture must not stop a door from opening: the screen is black then.
    private static Texture2D? Art(string directory)
    {
        try { return new PlayerArt(directory).Texture($"loading_wide_bk0{Random.Shared.Next(PictureCount) + 1}.tex"); }
        catch (Exception error) when (error is PathologicDataException or IOException or KeyNotFoundException or UnauthorizedAccessException)
        {
            GD.PrintErr($"The loading picture could not be read: {error.Message}");
            return null;
        }
    }

    /// <summary>Shows one and waits until it has been drawn. Null when there is one already.</summary>
    internal static async Task<LoadingScreen?> Show(Node parent, string directory)
    {
        SceneTree tree = parent.GetTree();
        if (tree.GetNodesInGroup(nameof(LoadingScreen)).Count != 0) return null;
        var screen = new LoadingScreen(Art(directory));
        parent.AddChild(screen);
        for (int i = 0; i < 2; i++) await parent.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        return screen;
    }
}
