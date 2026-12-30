using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    // The saved actors while Restore rebuilds them. Null at every other time.
    private IReadOnlyList<SaveActor>? _restoring;

    // The death handler of a resident waits for the fall and only then lets the body be searched. The other bodies worth a search lie down again
    // after a load. Longer than any fall: one that never ends stops no save.
    private const double FallSeconds = 10;

    /// <summary>Why the quests cannot be saved now, or null at a safe point. Suspended script positions and the values
    /// scripts keep in local variables are not saved, so a save is taken only where none is mid-flight: no dialogue, camera
    /// wait, fight or fighter falling dead.</summary>
    public string? UnsafeToSave =>
        Dialogue.IsOpen ? "a conversation is open" :
        IsWaitingForCamera ? "a camera sequence is playing" :
        Movie != null ? "a video is playing" :
        Combat.Enemy != null || Combat.IsPlayerDead ? "a fight is in progress" :
        _actors.Any(actor => actor is { DiedAt: { } died, IsFighter: true, IsCitizen: true, IsAmbient: false, IsRemoved: false, IsLeaving: false, IsCorpse: false } && Now - died < FallSeconds)
            ? "somebody is falling dead" : null;

    internal SaveQuests Capture() => new(Now,
        [.. _actors.Where(actor => !actor.IsAmbient).Select(actor => new SaveActor(actor.Handle, actor.Name, actor.Kind.ToString(), actor.Scene, actor.Extras,
            actor.ScriptName, actor.Point, SaveVector.Of(actor.Position), SaveVector.Of(actor.Direction), SaveVector.Of(actor.MovementTarget),
            actor.IsRemoved || actor.IsLeaving, actor.IsDead, actor.IsAnimationRequested, actor.Health, SaveVector.Of(actor.LightScale)!,
            _enabledObjects.Contains(actor.Handle), actor.Script is { } script && !actor.IsRemoved && !actor.IsLeaving ? ScriptLocals.Capture(script) : [],
            actor.Stock.Items.Count == 0 ? null : [.. actor.Stock.Items.Select(item => new SaveStack(item.Name, item.Count))]))],
        [.. _timers.Where(timer => !timer.Actor.IsAmbient).Select(timer => new SaveTimer(timer.Actor.Handle, timer.Id, timer.Period, timer.Due, timer.Group))],
        PlayerNoAccess, Sepia.First, Sepia.Second, _random.Draws);

    // Rebuilds the outdoor actors on a world that has just run its start. Every live actor whose script was imported gets
    // that script's entry again, so it starts from its own beginning (the idle loop of a guard, the use handler of the powder);
    // what a script kept in locals, and where a suspended routine stood, is not restored.
    internal void Restore(SaveQuests saved)
    {
        Now = saved.Now;
        _nextStreet = 0;
        _streetVersion = -1;
        _afterCamera = null;
        CameraMotion = null;
        CameraKey = null;
        foreach (Coroutine routine in _coroutines) routine.Due = Math.Max(routine.Due, Now);
        // The start drew bread or milk anew under the same handles: what the save has is added below.
        foreach (QuestActor item in _actors.Where(actor => actor.ScriptName == ItemScript).ToArray())
            if (saved.Actors.Any(actor => actor.Handle == item.Handle && actor.Extras != item.Extras)) Forget(item.Handle);
        _restoring = saved.Actors;
        try
        {
            foreach (SaveActor actor in saved.Actors)
                if (_actors.All(existing => existing.Handle != actor.Handle))
                    Add(new QuestActor(World.NewHandle(), actor.Name, ParseKind(actor.Kind), actor.Scene)
                    {
                        Extras = actor.Extras,
                        ScriptName = actor.ScriptName,
                        Point = actor.Point,
                        Position = actor.Position?.ToVector(),
                        Direction = actor.Direction?.ToVector()
                    });
        }
        finally
        {
            _restoring = null;
        }
        // The new game's own actors that the saved game no longer has, and the saved removals.
        var live = saved.Actors.Where(actor => !actor.IsRemoved).Select(actor => actor.Handle).ToHashSet();
        foreach (QuestActor actor in _actors.ToArray())
            // A save from before ENG-109 knows nothing of the things lying outdoors: they stay.
            if (!actor.IsRemoved && !live.Contains(actor.Handle) &&
                (actor.ScriptName != ItemScript || saved.Actors.Any(known => known.Handle == actor.Handle))) Remove(actor.Handle);
        _enabledObjects.Clear();
        foreach (SaveActor actor in saved.Actors)
        {
            QuestActor target = _actors.Single(candidate => candidate.Handle == actor.Handle);
            if (target.Name != actor.Name || target.Kind != ParseKind(actor.Kind))
                throw new MalformedDataException("The save was made with a different quest start.");
            target.Position = actor.Position?.ToVector();
            target.Direction = actor.Direction?.ToVector();
            target.MovementTarget = actor.MovementTarget?.ToVector();
            target.Point = actor.Point;
            target.IsDead = actor.IsDead;
            // A body has no idle routine or death animation left to finish after loading.
            if (target.IsDead && (target.CorpseGroup != null || target.IsQuestRat))
            {
                StopRoutines(target);
                target.Animation.TryCall("LockAnimationEnd", ["all", "fdie"]);
            }
            target.IsAnimationRequested = actor.IsAnimationRequested;
            target.Health = actor.Health;
            target.IsFightingPlayer = false;
            target.Opponent = null;
            target.LightScale = actor.LightScale.ToVector();
            if (actor.IsObjectEnabled && !actor.IsRemoved) _enabledObjects.Add(actor.Handle);
            // After every entry has run again: what the scripts kept between their handlers is what the save had.
            if (target.Script is { } script && !target.IsRemoved) ScriptLocals.Restore(script, actor.Locals);
            target.Stock.Clear();
            foreach (SaveStack item in actor.Stock ?? []) target.Stock.Add(item.Name, item.Count);
        }
        _timers.Clear();
        foreach (SaveTimer timer in saved.Timers)
            if (Get(timer.ActorHandle) is { } owner)
                _timers.Add(new ActorTimer(owner, timer.Id, timer.Period) { Due = timer.Due, Group = timer.Group });
        _coroutines.RemoveAll(routine => routine.Natives.Actor.IsRemoved);
        // The entries that ran again drew numbers and set camera values of their own: these are the saved ones.
        _random.Reseed(World.OtherSeed);
        _random.Replay(saved.Draws);
        // The adapter brings the player in again, and the script of that interior places its people then: first send them away, as on
        // leaving. What the script keeps of them, such as the goods of the barman, stays (ENG-77).
        foreach (QuestActor interior in _actors.Where(actor => actor is { Kind: QuestActorKind.Scene, IsRemoved: false, IsHouse: false } &&
            actor.Scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase)).ToArray())
            Dispatch(interior.Handle, 0, 6);
        // A game loaded inside a house has its residents before the street is shown for the first time.
        if (World.Inventory is { } inventory && _actors.Any(actor => actor is { IsCitizen: true, IsRemoved: false })) inventory.Citizens = this;
        PlayerNoAccess = saved.PlayerNoAccess;
        Sepia = (saved.SepiaFirst, saved.SepiaSecond);
    }

    // During Restore a script entry may add actors the saved game already has. Give such an actor the saved handle, and a
    // saved removal stays removed without running its script.
    private bool Adopt(QuestActor actor)
    {
        SaveActor? match = _restoring!.FirstOrDefault(saved => _actors.All(existing => existing.Handle != saved.Handle) &&
            saved.Name == actor.Name && saved.Kind == actor.Kind.ToString() && saved.Scene == actor.Scene &&
            saved.ScriptName == actor.ScriptName && saved.Extras == actor.Extras &&
            (saved.Point == null || actor.Point == null || saved.Point == actor.Point));
        if (match == null) return false;
        actor.Handle = match.Handle;
        if (!match.IsRemoved) return false;
        actor.IsRemoved = true;
        _actors.Add(actor);
        return true;
    }

    private static QuestActorKind ParseKind(string kind) =>
        Enum.TryParse(kind, out QuestActorKind parsed) && Enum.IsDefined(parsed) ? parsed
            : throw new MalformedDataException("The save holds an unknown actor kind.");
}
