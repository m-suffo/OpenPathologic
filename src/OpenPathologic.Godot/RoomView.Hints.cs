#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// ENG-92: when each of our key hints is first needed. Nothing is looked for once its hint has been shown.
public sealed partial class RoomView
{
    // Saving is explained after a while in the street, when there is something to lose.
    private const double SaveHintSeconds = 45;
    private KeyHints? _hints;
    private double _streetSeconds;
    // A loaded game is a new view, so this starts again with each load.
    private bool _hasBeenInTown, _wasFighting;

    /// <summary>The hints of the running game, once something was offered.</summary>
    internal KeyHints? Hints => _hints;

    /// <summary>Looks at the running game for one frame.</summary>
    internal void OfferHints(double realSeconds)
    {
        if (_playerSession is not { } session || GameSettings.Of(GetTree()) == null) return;
        if (_hints == null) AddChild(_hints = new KeyHints(session.Hud.Layer) { IsCovered = IsHintCovered });
        if (IsHintCovered()) return;
        // Ours (ENG-168): through the first day, how to move the first time the player is outside after each
        // load, and how to fight at each fight.
        bool isInTown = TownPlayer != null, isFighting = _interactive?.World?.Quests?.Combat?.CurrentTarget != null;
        if (_worldHost?.Clock.Day == 1)
        {
            if (isInTown && !_hasBeenInTown) _hints.Remind(KeyHint.Move);
            if (isFighting && !_wasFighting && session.Hands?.IsOut == false) _hints.Remind(KeyHint.Fight, isUrgent: true);
        }
        (_hasBeenInTown, _wasFighting) = (_hasBeenInTown || isInTown, isFighting);
        if (isFighting) _hints.Offer(KeyHint.Fight);
        _hints.Offer(KeyHint.Walk);
        if (session.Hud.NoticeIcon == "diary") _hints.Offer(KeyHint.Diary);
        if (session.Hud.ItemText.Length > 0) _hints.Offer(KeyHint.Items);
        if (_hints.Needs(KeyHint.Use) || _hints.Needs(KeyHint.Lockpick) && session.Inventory.Count("lockpick") > 0) OfferAimed(_hints, session);
        if (TownPlayer == null) return;
        _hints.Offer(KeyHint.Move);
        _hints.Offer(KeyHint.Map);
        _streetSeconds += realSeconds;
        if (_streetSeconds >= SaveHintSeconds) _hints.Offer(KeyHint.Save);
    }

    private void OfferAimed(KeyHints hints, PlayerSession session)
    {
        Camera3D eyes = GetViewport().GetCamera3D();
        if (eyes.GetParent() is RoomPlayer player && player.AimedDoor() != null) hints.Offer(KeyHint.Use);
        if (RoomScriptServices.AimedActor(eyes) is not { } actor || _interactive?.Objects?.Find(actor) is not { } target) return;
        hints.Offer(KeyHint.Use);
        if (session.Inventory.Count("lockpick") > 0 && target.GetProperty("locked") != 0 && target.GetProperty("lp") != 0) hints.Offer(KeyHint.Lockpick);
    }

    // The menu of Escape stops the tree and covers everything by itself.
    private bool IsHintCovered() => _playerSession is not { IsOver: false, HasOpenWindow: false } || _dialogue?.Visible == true || _change?.IsChanging == true ||
        _services?.World?.Quests is { } quests && (quests.IsWaitingForCamera || quests.Movie != null);
}
#endif
