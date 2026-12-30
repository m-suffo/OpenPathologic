using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

internal sealed partial class RoomDialogue : CanvasLayer
{
    private Dialogue _dialogue;
    private readonly RoomPlayer _player;
    private readonly string _directory;
    private readonly Control _canvas = new();
    private readonly ColorRect _top = new() { Color = Colors.Black };
    private readonly ColorRect _bottom = new() { Color = Colors.Black };
    private readonly TextureRect _portrait = new()
    {
        Name = "Portrait",
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
    };
    private readonly RichTextLabel _history = new() { ScrollFollowing = true };
    private readonly Label _name = Line();
    private readonly Label _text = Line();
    private readonly VBoxContainer _options = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly ScrollContainer _scroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    // Capture 17: the replies start 15 pixels to the right of the message, without numbers.
    private static readonly StyleBoxEmpty ReplyIndent = new() { ContentMarginLeft = 15, ContentMarginRight = 0, ContentMarginTop = 0, ContentMarginBottom = 0 };
    private bool _hasTrim;
    private Input.MouseModeEnum _previousMouse;
    private readonly TalkCamera _view = new();
    private PlayerArt? _art;
    private Control? _card;

    internal RoomDialogue(Dialogue dialogue, RoomPlayer player, string directory)
    {
        _dialogue = dialogue;
        _player = player;
        _directory = directory;
        OriginalFont.Install(directory);
        Visible = false;
        Layer = 10;
        AddChild(_view);
        AddChild(_canvas);
        // Loose dialog_1920x1080.xml. Keep vertical coordinates and the portrait aspect
        // fixed in design units. The text columns absorb changes in aspect ratio.
        Place(_top, 0, 0, 0, 200);
        Place(_bottom, 0, 740, 0, 340);
        Place(_history, 6, 16, -7, 177);
        _history.AddThemeFontSizeOverride("normal_font_size", 20);
        Place(_portrait, 2, 760, 234, 192);
        _portrait.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) ToggleCard();
        };
        Place(_name, 12, 957, 230, 110);
        _name.Modulate = new Color("999592");
        Place(_scroll, 250, 772, -7, 300);
        _scroll.AddChild(_options);
        _options.AddThemeConstantOverride("separation", 5);
        // The first reply is five pixels further from the message than the replies from each other.
        _text.AddThemeStyleboxOverride("normal", new StyleBoxEmpty { ContentMarginBottom = 5 });
        _options.AddChild(_text);
        Border(0, 0, 0, 2);
        Border(0, 198, 0, 2);
        Border(0, 952, 234, 2);
        Border(234, 760, 236, 320);
        Border(0, 1078, 0, 2);
    }

    /// <summary>Shows another room's dialogue, after a scene change (ENG-33 D1-N). Never while this one is open.</summary>
    internal void Attach(Dialogue dialogue)
    {
        if (Visible) throw new InvalidOperationException("A conversation is open.");
        _dialogue = dialogue;
    }

    private void Border(int x, int y, int right, int height) =>
        Place(new ColorRect { Color = new Color("535452") }, x, y, right, height);

    private void Place(Control control, int x, int y, int right, int height)
    {
        _canvas.AddChild(control);
        control.AnchorRight = right <= 0 ? 1 : 0;
        control.OffsetLeft = x;
        control.OffsetRight = right;
        control.OffsetTop = y;
        control.OffsetBottom = y + height;
    }

    private static Label Line()
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", 22);
        label.AddThemeColorOverride("font_color", new Color("e3e1dd"));
        return label;
    }

    public override void _Ready()
    {
        Resize();
        GetViewport().SizeChanged += Resize;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (size.Y <= 0) return;
        _canvas.Scale = Vector2.One * (size.Y / 1080);
        _canvas.Size = size / _canvas.Scale;
    }

    private void LoadArt()
    {
        using var archive = VfsArchive.Open(Path.Combine(_directory, "Textures.vfs"), useCp1251: true);
        int budget = RoomBuilder.MaxTextureSize;
        byte[] Read(string key) => RoomBuilder.Read(archive, archive.GetEntry(key), RoomBuilder.MaxTextureSize, ref budget);

        // A speaker without a portrait file still talks.
        _portrait.Texture = null;
        byte[]? portrait = null;
        try { portrait = Read(_dialogue.Photo); }
        catch (KeyNotFoundException) { GD.Print($"Missing dialogue portrait {_dialogue.Photo}"); }
        if (portrait != null)
        {
            using var image = new Image();
            if (image.LoadPngFromBuffer(portrait) != Error.Ok)
                throw new UnsupportedFormatException("Could not decode the dialogue portrait.");
            _portrait.Texture = ImageTexture.CreateFromImage(image);
        }

        // XML UV rectangles in the 512 x 32 DDS atlases, in left-to-right order.
        if (_hasTrim) return;
        Texture2D middle = RoomTexture.Load(Read("ui/ui_group_6_1.tex")).Texture;
        int[] edges = [0, 400, 800, 1120, 1520, 1920];
        for (int i = 0; i < 5; i++)
        {
            int atlas = i switch { 0 => 3, 4 => 2, _ => 1 };
            var strip = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                Texture = new AtlasTexture
                {
                    Atlas = atlas == 1 ? middle : RoomTexture.Load(Read($"ui/ui_group_6_{atlas}.tex")).Texture,
                    Region = new Rect2(1, 1, atlas == 1 ? 480 : 400, 20)
                }
            };
            _canvas.AddChild(strip);
            strip.AnchorLeft = edges[i] / 1920f;
            strip.AnchorRight = edges[i + 1] / 1920f;
            strip.OffsetTop = 740;
            strip.OffsetBottom = 760;
        }
        _hasTrim = true;
    }

    internal bool HasVisibleText => _text.IsVisibleInTree() && _text.Size.X > 0 && _text.Size.Y > 0;
    internal bool HasPortrait => _portrait.IsVisibleInTree() && _portrait.Texture != null;
    /// <summary>The big photo, name and description of who talks, or null while closed.</summary>
    internal Control? Card => _card;

    /// <summary>Opens the card of who talks or closes it, as a click on the portrait does (<c>ui_dialog_photo.bin</c>, handler 2).</summary>
    internal void ToggleCard()
    {
        if (_card != null)
        {
            CloseCard();
            return;
        }
        _art ??= new PlayerArt(_directory);
        var form = new UiForm(_art, "dialog_photo_1920x1080.xml");
        Rect2 photo = form.Area("ui_dialog_bphoto.bin"), area = form.Area("ui_dialog_btext.bin");
        try { form.AddChild(UiForm.Picture(_art.Texture(_dialogue.Photo2), photo)); }
        catch (KeyNotFoundException) { GD.Print($"Missing dialogue photo {_dialogue.Photo2}"); }
        // ui_dialog_btext.bin: 25 of margin, the name over the description with 18 in between, both in the middle of the height.
        var lines = new VBoxContainer
        {
            Position = area.Position + new Vector2(25, 0),
            Size = area.Size - new Vector2(50, 0),
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        lines.AddThemeConstantOverride("separation", 18);
        foreach ((string text, float light) in new[] { (_dialogue.NpcName.ToUpperInvariant(), 1f), (_dialogue.NpcDescription, 0.8f) })
        {
            Label line = Line();
            line.Text = text;
            line.AddThemeFontSizeOverride("font_size", 16);
            line.AddThemeColorOverride("font_color", new Color(light, light, light));
            lines.AddChild(line);
        }
        form.AddChild(lines);
        _canvas.AddChild(form);
        _card = form;
    }

    private void CloseCard()
    {
        _card?.QueueFree();
        _card = null;
    }

    internal bool StripActive => _top.IsVisibleInTree() && _bottom.IsVisibleInTree() && _top.GetRect().End.Y < _bottom.Position.Y;
    internal int HistoryLength { get; private set; }
    private const int HistoryGap = 7;

    internal void Refresh()
    {
        // The day's conversation can open in the same step the first meeting closes (ENG-71): a new window with an empty history.
        // Between the two its script gives the view back and goes to the face again (CameraSwitchToNormal, CameraTransit).
        if (Visible && _dialogue.IsOpen && _openings != _dialogue.Openings)
        {
            Clear();
            _view.Repeat();
            ShowWindow();
        }
        if (Visible != _dialogue.IsOpen)
        {
            Visible = _dialogue.IsOpen;
            _player.ProcessMode = Visible ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit;
            if (!Visible)
            {
                _view.Leave();
                CloseCard();
                Input.MouseMode = _previousMouse;
                return;
            }
            _previousMouse = Input.MouseMode;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            LoadArt();
            Clear();
            // Standing still, or the head would go on swaying with the last step.
            _player.Velocity = Vector3.Zero;
            LookAtSpeaker();
            ShowWindow();
        }
        if (!Visible) return;
        _text.Text = _dialogue.Message;
        _scroll.ScrollVertical = 0;
        foreach (Node child in _options.GetChildren())
        {
            if (child == _text) continue;
            _options.RemoveChild(child);
            child.QueueFree();
        }
        for (int i = 0; i < _dialogue.Replies.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                Text = _dialogue.Replies[i].Text,
                Flat = true,
                Alignment = HorizontalAlignment.Left,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                FocusMode = Control.FocusModeEnum.None,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            button.AddThemeFontSizeOverride("font_size", 22);
            foreach (string state in new[] { "normal", "hover", "pressed" }) button.AddThemeStyleboxOverride(state, ReplyIndent);
            button.AddThemeColorOverride("font_color", new Color("c1bab6"));
            button.AddThemeColorOverride("font_hover_color", Colors.White);
            button.Pressed += () => Choose(index);
            _options.AddChild(button);
        }
    }

    /// <summary>Whether the window is up: the scripts open it when the view has reached the face (CameraWaitForPlayFinish).</summary>
    internal bool IsShown => Visible && (!_view.IsActive || _view.IsThere);

    private void ShowWindow() => _canvas.Visible = IsShown;

    public override void _Process(double delta)
    {
        // Who talked may have died or had their script stop.
        if (Visible && !_dialogue.IsOpen) Refresh();
        ShowWindow();
    }

    /// <summary>Takes the window away and gives the player's view back at once: the game ended during the talk.</summary>
    internal void Abandon()
    {
        // The view may still be on its way back from a talk that is over.
        TalkCamera.Finish(GetTree());
        if (!Visible) return;
        Visible = false;
        CloseCard();
        _player.ProcessMode = ProcessModeEnum.Inherit;
    }

    /// <summary>Ends what is left of a talk that is over, its closing and the way back of the view, before a window opens: the window
    /// stops the player it finds at the eyes. A talk that goes on stays as it is.</summary>
    internal void Settle()
    {
        if (Visible && !_dialogue.IsOpen) Refresh();
        if (!Visible) TalkCamera.Finish(GetTree());
    }

    // The checks move the player themselves and keep its view.
    private void LookAtSpeaker()
    {
        if (!_player.IsPhysicsProcessing()) return;
        if (_dialogue.Speaker is { } name)
        {
            if (HeadLook.Of(GetParent(), name) is { } head) _view.Begin(_player, head, null);
        }
        else if (GetTree().GetNodesInGroup(nameof(QuestActors)).OfType<QuestActors>().Select(each => each.Speaker()).FirstOrDefault(each => each != null) is { } speaker)
            _view.Begin(_player, speaker.Head, speaker.View);
    }

    /// <summary>The view of the conversation.</summary>
    internal TalkCamera View => _view;

    private int _openings;

    private void Clear()
    {
        _openings = _dialogue.Openings;
        CloseCard();
        _history.Clear();
        HistoryLength = 0;
        _name.Text = _dialogue.NpcName;
    }

    internal void SelectReply(Key key)
    {
        if (key is >= Key.Key1 and <= Key.Key9) Choose((int)key - (int)Key.Key1);
    }

    private void Choose(int index)
    {
        if (!Visible || index >= _dialogue.Replies.Count) return;
        Append(_dialogue.NpcName, _dialogue.Message, new Color("dedddd"));
        // R5759 returns a branch key, not a main.dat text ID. Capture 17 identifies key 1.
        Append(_dialogue.PlayerNameId switch { 1 => "Bachelor", 2 => "Haruspex", _ => "Player" }, _dialogue.Replies[index].Text, new Color("b5aeaa"));
        _dialogue.Choose(index);
        Refresh();
    }

    private void Append(string speaker, string line, Color color)
    {
        _history.PushColor(color);
        _history.PushTable(2);
        // Capture 17: the lines start at 396, and one turn is 47 pixels below the other.
        _history.SetTableColumnExpand(0, true, 388, shrink: false);
        _history.SetTableColumnExpand(1, true, 1506, shrink: false);
        _history.PushCell();
        _history.SetCellPadding(new Rect2(0, 0, 0, HistoryGap));
        _history.AddText(speaker.ToUpperInvariant());
        _history.Pop();
        _history.PushCell();
        _history.SetCellPadding(new Rect2(0, 0, 0, HistoryGap));
        _history.AddText(line);
        _history.Pop();
        _history.Pop();
        _history.Pop();
        _history.Newline();
        HistoryLength++;
    }
}
