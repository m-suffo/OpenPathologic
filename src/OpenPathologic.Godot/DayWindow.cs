using Godot;
using OpenPathologic.Formats;

namespace OpenPathologic.Godot;

/// <summary>The text over the picture when a day begins or ends: <c>daychange_1920x1080</c> in the morning and
/// <c>daychangereal_1920x1080</c> with the narrator at midnight. The game goes on under it. Each text fades out in its last second.
/// Not thread-safe.</summary>
internal sealed partial class DayWindow : CanvasLayer
{
    private readonly record struct Page(string Text, double Seconds, Rect2 Place, string? Voice);

    /// <summary>Seconds of the losses and of the day's title (ui_daychange.bin).</summary>
    internal const double LossesSeconds = 10, TitleSeconds = 8;

    // The two forms, in their 1920×1080 design.
    private static readonly Rect2 Morning = new(560, 0, 800, 1080);
    private static readonly Rect2 Midnight = new(560, 475, 800, 130);
    private readonly PlayerArt _art;
    private readonly Queue<Page> _pages = new();
    private readonly Label _label = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        AutowrapMode = TextServer.AutowrapMode.WordSmart,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private AudioStreamPlayer? _voice;
    private Page? _page;
    private double _left;

    internal DayWindow(PlayerArt art)
    {
        _art = art;
        Layer = 6;
        Visible = false;
        // White letters on any sky: the dark edge is ours.
        OriginalFont.Shade(_label);
        AddChild(_label);
    }

    /// <summary>The text on screen, or empty.</summary>
    internal string Text => Visible ? _label.Text : "";

    /// <summary>The narrator's file being played, or null.</summary>
    internal string? Voice => _page?.Voice;

    /// <summary>Queues the morning: the losses when the day has them, then the day's title.</summary>
    internal void ShowMorning(string? losses, string? title)
    {
        Clear();
        if (losses != null) _pages.Enqueue(new Page(losses, LossesSeconds, Morning, null));
        if (title != null) _pages.Enqueue(new Page(title, TitleSeconds, Morning, null));
        Next();
    }

    /// <summary>Shows the narrator's text while he speaks, for at most the given seconds.</summary>
    internal void ShowMidnight(string text, string voice, double seconds)
    {
        Clear();
        _pages.Enqueue(new Page(text, seconds, Midnight, voice));
        Next();
    }

    /// <summary>Takes the text away and silences the narrator.</summary>
    internal void Clear()
    {
        _pages.Clear();
        _voice?.Stop();
        _page = null;
        Visible = false;
    }

    /// <summary>One frame of real time.</summary>
    internal void Tick(double seconds)
    {
        if (_page == null) return;
        _left -= seconds;
        // The window closes with the voice when that is shorter than its time.
        if (_page.Value.Voice != null && _voice is { Playing: false }) _left = Math.Min(_left, 0);
        if (_left <= 0) Next();
        else _label.Modulate = Colors.White with { A = (float)Math.Min(1, _left) };
    }

    private void Next()
    {
        Visible = _pages.TryDequeue(out Page page);
        _page = Visible ? page : null;
        if (!Visible) return;
        _left = page.Seconds;
        _label.Text = page.Text;
        _label.Modulate = Colors.White;
        float scale = GetViewport().GetVisibleRect().Size.Y / 1080;
        float side = (GetViewport().GetVisibleRect().Size.X - 1920 * scale) / 2;
        _label.Position = page.Place.Position * scale + Vector2.Right * side;
        _label.Size = page.Place.Size * scale;
        _label.AddThemeFontSizeOverride("font_size", Math.Max(1, (int)MathF.Round(20 * scale)));
        if (page.Voice is not { } file) return;
        using SoundBank bank = SoundBank.Open(_art.Directory);
        if (!bank.HasFile(file)) return;
        long budget = 32 * 1024 * 1024;
        AudioStreamOggVorbis stream = bank.LoadFile(file, ref budget);
        stream.Loop = false;
        if (_voice == null) AddChild(_voice = new AudioStreamPlayer { Bus = GameSettings.VoiceBus });
        _voice.Stream = stream;
        _voice.Play();
    }
}
