using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>One script message with both original IDs and locally available texts.</summary>
public sealed record ScriptMessage(int FirstId, int SecondId, float Hours, string? FirstText, string? SecondText);

/// <summary>Single-threaded host for one compiled scene. Borrows the clock, trace sink and optional text table.
/// Only advance the clock through this host after starting a script.</summary>
public sealed partial class ScriptHost
{
    private const int MaxCallbacksPerAdvance = 10000;
    private readonly PriorityQueue<int, (TimeSpan Due, long Order)> _events = new();
    private readonly Action<string> _sink;
    private readonly List<ScriptMessage> _messages = [];
    private readonly IReadOnlyDictionary<int, string>? _strings;
    private long _order;
    private SceneScript? _script;
    private bool _dispatching;

    /// <summary>Uses the supplied clock and sends traces and messages to the supplied sink.</summary>
    public ScriptHost(GameClock clock, Action<string> sink, IReadOnlyDictionary<int, string>? strings = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sink);
        Clock = clock;
        _sink = sink;
        _strings = strings;
    }

    /// <summary>Borrowed local text table shared by world messages and room dialogue.</summary>
    public IReadOnlyDictionary<int, string>? Strings => _strings;

    /// <summary>The clock used by this scene.</summary>
    public GameClock Clock { get; }

    /// <summary>Messages in delivery order, including entry messages.</summary>
    public IReadOnlyList<ScriptMessage> Messages => _messages;

    /// <summary>Hypothesis: late registrations carry their due time unless this switch is enabled.</summary>
    public bool UseCurrentTimeForLateEvents { get; init; }

    /// <summary>Number of armed time events not yet dispatched.</summary>
    public int PendingEventCount => _events.Count;

    /// <summary>Armed events in dispatch order as (id, due time). Allocates a snapshot.</summary>
    public IReadOnlyList<(int Id, TimeSpan Due)> PendingEvents =>
        [.. _events.UnorderedItems.OrderBy(e => e.Priority.Due).ThenBy(e => e.Priority.Order).Select(e => (e.Element, e.Priority.Due))];

    /// <summary>Runs the entry once, then dispatches any immediately due events.</summary>
    public void Run(SceneScript script)
    {
        Start(script);
        Advance(TimeSpan.Zero);
    }

    /// <summary>Runs the entry once and leaves every armed event pending, including those already due.</summary>
    public void Start(SceneScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_script != null) throw new InvalidOperationException("The scene is already running.");
        _script = script;
        script.Entry();
    }

    /// <summary>Registers one absolute game-hour callback, preserving registration order for ties. Past events run on the next dispatch without rewinding.</summary>
    public void SetTimeEvent(int id, float hours)
    {
        if (!float.IsFinite(hours) || hours < 0 || hours >= TimeSpan.MaxValue.TotalHours)
            throw new MalformedDataException("Invalid script event time.");
        if (_script?.OnGameTime == null)
            throw new UnsupportedFormatException("Missing time event handler.");
        TimeSpan due = TimeSpan.FromHours(hours);
        _events.Enqueue(id, (due, _order++));
    }

    /// <summary>Dispatches in chronological order, including events re-armed within this interval.</summary>
    public void Advance(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, TimeSpan.MaxValue - Clock.Elapsed);
        if (_dispatching) throw new InvalidOperationException("Cannot advance during a callback.");
        TimeSpan end = Clock.Elapsed + duration;
        _dispatching = true;
        try
        {
            int count = 0;
            while (_events.TryPeek(out int id, out var next) && next.Due <= end)
            {
                if (++count > MaxCallbacksPerAdvance)
                    throw new UnsupportedFormatException("Too many time events in one advance.");
                _events.Dequeue();
                if (next.Due > Clock.Elapsed) Clock.Advance(next.Due - Clock.Elapsed);
                float hours = UseCurrentTimeForLateEvents ? GetGameTime() : (float)next.Due.TotalHours;
                _script!.OnGameTime!(id, hours);
            }
            Clock.Advance(end - Clock.Elapsed);
        }
        finally
        {
            _dispatching = false;
        }
    }

    /// <summary>Returns elapsed game hours in the script's floating-point representation.</summary>
    public float GetGameTime() => (float)Clock.Elapsed.TotalHours;

    /// <summary>Marks the terminal wait loop. The compiled entry returns, leaving handlers active.</summary>
    public void Hold() => Trace("Hold");

    /// <summary>Forwards diagnostic text to the caller.</summary>
    public void Trace(string text) => _sink(text);

    /// <summary>Logs message resource IDs and time, returning a scene-local sequence number.</summary>
    public int AddMessage(int firstId, int secondId, float hours)
    {
        string? first = _strings?.GetValueOrDefault(firstId);
        string? second = _strings?.GetValueOrDefault(secondId);
        _messages.Add(new ScriptMessage(firstId, secondId, hours, first, second));
        string record = string.Create(CultureInfo.InvariantCulture, $"AddMessage {firstId} {secondId} {hours}");
        Trace(_strings == null ? record : $"{record} {first} {second}");
        return _messages.Count;
    }

    /// <summary>Raised by <see cref="SendWorldWndMessage"/> with the code. A world that owns a <see cref="WindowMessageLog"/>
    /// forwards it there (ENG-43u).</summary>
    public event Action<int>? WindowMessageSent;

    /// <summary>Logs the world window notification code sent without values, then raises <see cref="WindowMessageSent"/>.</summary>
    public void SendWorldWndMessage(int code)
    {
        Trace(string.Create(CultureInfo.InvariantCulture, $"SendWorldWndMessage {code}"));
        WindowMessageSent?.Invoke(code);
    }
}
