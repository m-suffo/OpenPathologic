using System.Globalization;

namespace OpenPathologic.Runtime;

/// <summary>The window message codes of <c>SendWorldWndMessage(code, values)</c> whose meaning the imported scripts confirm
/// (ENG-43j). The codes sent without values (5 to 9, 100 and 101) reach <see cref="ScriptHost.SendWorldWndMessage"/>, which
/// forwards them to the world's log (ENG-43u).</summary>
public static class WindowMessageCode
{
    /// <summary>Item received; values: the item (or its id) and the count.</summary>
    public const int ItemReceived = 3;
    /// <summary>Item removed; same values as <see cref="ItemReceived"/>.</summary>
    public const int ItemRemoved = 4;
    /// <summary>Hypothesis (context only): empty bottles were filled with water; sent by the water barrel and the pump after
    /// their <c>fill</c> sound, without values.</summary>
    public const int WaterFilled = 5;
    /// <summary>A letter was added; sent without values right after <c>AddMessage</c>.</summary>
    public const int LetterAdded = 6;
    /// <summary>A diary entry was added; sent without values right after <c>AddChild</c>.</summary>
    public const int DiaryUpdated = 7;
    /// <summary>The reputation change that follows as <see cref="Reputation"/> is zero or positive; no values.</summary>
    public const int ReputationRaised = 8;
    /// <summary>The reputation change that follows as <see cref="Reputation"/> is negative; no values.</summary>
    public const int ReputationLowered = 9;
    /// <summary>Exhaustion changed by one float (the item scripts send it after adding to <c>tiredness</c>).</summary>
    public const int Tiredness = 11;
    /// <summary>Hunger changed by one float.</summary>
    public const int Hunger = 12;
    /// <summary>Immunity changed by one float.</summary>
    public const int Immunity = 13;
    /// <summary>Infection changed by one float.</summary>
    public const int Infection = 14;
    /// <summary>Health changed by one float.</summary>
    public const int Health = 15;
    /// <summary>Reputation changed by one float.</summary>
    public const int Reputation = 16;
    /// <summary>Show the UI text whose id is the one int value (for example 400, "An empty bottle is required.").</summary>
    public const int ShowText = 200;
    /// <summary>A new day at seven in the morning, and the end of the world's entry on the first; sent without values. Opens
    /// <c>daychange.xml</c>.</summary>
    public const int Morning = 100;
    /// <summary>The real day changed; sent without values by the world's day-change handler beside <c>c_iWM_RealDayChange</c>.</summary>
    public const int DayChanged = 101;
}

/// <summary>One window message: its code and the values the script put in the vector, in order.</summary>
public sealed record WindowMessage(int Code, IReadOnlyList<object?> Values)
{
    /// <summary>The first value as a number, or null when there is none or it is not numeric.</summary>
    public double? Number => Values.Count > 0 && Values[0] is (int or float or double) ? Convert.ToDouble(Values[0], CultureInfo.InvariantCulture) : null;
}

/// <summary>Every window message the scripts sent, with or without values, in order, and an event for the adapter. Not thread-safe.</summary>
public sealed class WindowMessageLog
{
    private readonly List<WindowMessage> _messages = [];

    /// <summary>The messages in delivery order.</summary>
    public IReadOnlyList<WindowMessage> Messages => _messages;

    /// <summary>Raised after a message was logged.</summary>
    public event Action<WindowMessage>? Sent;

    /// <summary>Logs one message. A code that is not an int is ignored.</summary>
    public void Send(object? code, WorldVector values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (code is not int number) return;
        Add(new WindowMessage(number, [.. Enumerable.Range(0, values.Count).Select(values.Get)]));
    }

    /// <summary>Logs one message sent without values (<c>SendWorldWndMessage(code)</c>).</summary>
    public void Send(int code) => Add(new WindowMessage(code, []));

    private void Add(WindowMessage message)
    {
        _messages.Add(message);
        Sent?.Invoke(message);
    }
}
