using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>One option in display order. The last two script arguments select the next node and reply effects.</summary>
public sealed record DialogueReply(int TextId, string Text, int NextId, int ReplyId);

/// <summary>What somebody says in place of the lines of their script. Any of the replies ends the conversation.</summary>
public sealed record FixedTalk(string Message, IReadOnlyList<string> Replies);

/// <summary>One room's dialogue. Borrows the text table and trace sink. Single-threaded, with synchronous reply dispatch.</summary>
public sealed class Dialogue
{
    private readonly IReadOnlyDictionary<int, string>? _strings;
    private readonly Action<string> _trace;
    private readonly List<DialogueReply> _replies = [];
    private Func<int, int, bool>? _reply;
    // What runs after the last reply: the wrapper's end, then what waits for it, in order.
    private readonly List<Action> _finish = [];
    private int _result;
    private readonly Func<FixedTalk?>? _instead;
    private FixedTalk? _fixed;
    private DialogueReply[] _fixedReplies = [];

    /// <summary><paramref name="instead"/> is asked at each opening for the talk that replaces the script's, or null.</summary>
    internal Dialogue(IReadOnlyDictionary<int, string>? strings, Action<string> trace, Func<FixedTalk?>? instead = null)
    {
        _strings = strings;
        _trace = trace;
        _instead = instead;
    }

    /// <summary>Whether DoDialog has opened the panel.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>Whether the last reply ended the conversation.</summary>
    public bool HasEnded { get; private set; }
    /// <summary>Current message id.</summary>
    public int MessageId { get; private set; }
    /// <summary>Current line resolved from main.dat, or the one that replaces it.</summary>
    public string Message => _fixed?.Message ?? Text(MessageId);
    /// <summary>Last emotion selected by the dialogue group.</summary>
    public string Emotion { get; private set; } = "";
    /// <summary>Resolved name of the speaker.</summary>
    public string NpcName { get; private set; } = "";
    /// <summary>Resolved speaker description.</summary>
    public string NpcDescription { get; private set; } = "";
    /// <summary>Primary image key.</summary>
    public string Photo { get; private set; } = "";
    /// <summary>Alternate image key.</summary>
    public string Photo2 { get; private set; } = "";
    /// <summary>Branch-dependent player name key.</summary>
    public int PlayerNameId { get; private set; }
    /// <summary>Options in AddReply order, or those that replace them.</summary>
    public IReadOnlyList<DialogueReply> Replies => _fixed == null ? _replies : _fixedReplies;

    /// <summary>Installs the active group's handler 11 and resumes the caller after its wait.</summary>
    public void Bind(Func<int, int, bool> reply, Action finish)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(finish);
        if (!IsOpen || _reply != null) throw new InvalidOperationException("Expected a new dialogue.");
        _reply = reply;
        _finish.Add(finish);
    }

    /// <summary>Resumes the outer use handler after the dialogue wrapper returns.</summary>
    public void AfterStop(Action resume)
    {
        ArgumentNullException.ThrowIfNull(resume);
        if (IsOpen) _finish.Add(resume);
        else resume();
    }

    /// <summary>Runs handler 11 synchronously for a zero-based choice, including the final reply's side effects.</summary>
    public void Choose(int index)
    {
        if (!IsOpen || _reply == null) throw new InvalidOperationException("No active dialogue.");
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Replies.Count);
        bool wasFixed = _fixed != null;
        Answer(Replies[index]);
        // The day's conversation that follows a first meeting would say the same again.
        if (wasFixed && _fixed != null && IsOpen && _reply != null) Answer(_fixedReplies[index]);
    }

    private void Answer(DialogueReply choice)
    {
        _trace($"Handler11 next={choice.NextId} reply={choice.ReplyId}");
        _result = choice.ReplyId;
        // Group slot 3 is set by the terminal branch of handler 11.
        if (_reply!(choice.NextId, choice.ReplyId)) Finish();
    }

    // Lets the scripts go on after the last reply.
    private void Finish()
    {
        HasEnded = true;
        Action[] finish = [.. _finish];
        _finish.Clear();
        _reply = null;
        for (int i = 0; i < finish.Length; i++)
        {
            finish[i]();
            // A first meeting goes straight into the day's conversation: the rest waits for that one.
            if (!IsOpen || _reply == null) continue;
            _finish.AddRange(finish[(i + 1)..]);
            return;
        }
    }

    internal void Create()
    {
        if (IsOpen) throw new UnsupportedFormatException("Nested dialogue is unsupported.");
        _result = -1;
        MessageId = PlayerNameId = 0;
        NpcName = NpcDescription = Photo = Photo2 = Emotion = "";
        HasEnded = false;
        _fixed = null;
        _replies.Clear();
    }

    /// <summary>Conversations opened so far. A new one can start in the same step the last one closed.</summary>
    public int Openings { get; private set; }

    /// <summary>The actor who talks, by name, when the room's own scripts opened the conversation.</summary>
    public string? Speaker { get; private set; }

    internal void Open(string? speaker = null)
    {
        Speaker = speaker;
        _fixed = _instead?.Invoke();
        // No node and no effect: the script's handler 11 goes straight to its terminal branch.
        _fixedReplies = _fixed == null ? [] : [.. _fixed.Replies.Select(text => new DialogueReply(0, text, -1, -1))];
        IsOpen = true;
        Openings++;
    }

    internal void Stop()
    {
        IsOpen = false;
        _reply = null;
        _finish.Clear();
    }

    internal void Method(string name, object?[] args)
    {
        switch (name, args)
        {
            case ("SetNPCName", [int id]): NpcName = Text(id); break;
            case ("SetNPCDescription", [int id]): NpcDescription = Text(id); break;
            case ("SetPhoto", [string key]): Photo = key; break;
            case ("SetPhoto2", [string key]): Photo2 = key; break;
            case ("SetPlayerName", [int id]): PlayerNameId = id; break;
            case ("SetMessage", [string emotion, int id]):
                Emotion = emotion;
                MessageId = id;
                break;
            case ("ClearReplies", []): _replies.Clear(); break;
            case ("AddReply", [int id, int next, int reply]):
                _replies.Add(new DialogueReply(id, Text(id), next, reply));
                break;
            case ("IsDialogEnd", [_]): args[0] = HasEnded; break;
            case ("GetReturnValue", [_]): args[0] = _result; break;
            // ENG-33 D1-K, hypothesis: the counterpart of GetReturnValue. Maria's R6795 pushes 2000 and calls it with the dialogue.
            case ("SetReturnValue", [int value]): _result = value; break;
            default: throw new UnsupportedFormatException($"Unsupported dialogue method {name}/{args.Length}.");
        }
    }

    private string Text(int id) => _strings?.GetValueOrDefault(id)
        ?? throw new UnsupportedFormatException($"Missing dialogue string {id}.");
}
