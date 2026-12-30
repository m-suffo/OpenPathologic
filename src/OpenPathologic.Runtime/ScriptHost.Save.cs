namespace OpenPathologic.Runtime;

public sealed partial class ScriptHost
{
    internal SaveHost Capture() => new(Clock.Elapsed.Ticks, Clock.FractionalTicks, _order,
        [.. _events.UnorderedItems.OrderBy(e => e.Priority.Due).ThenBy(e => e.Priority.Order)
            .Select(e => new SaveEvent(e.Element, e.Priority.Due.Ticks, e.Priority.Order))],
        [.. _messages.Select(m => new SaveMessage(m.FirstId, m.SecondId, m.Hours))]);

    // Replaces the clock, the armed events and the message log. The compiled handlers stay the ones of the running scene.
    internal void Restore(SaveHost saved)
    {
        if (_dispatching) throw new InvalidOperationException("Cannot restore during a callback.");
        Clock.Restore(TimeSpan.FromTicks(saved.ElapsedTicks), saved.FractionalTicks);
        _events.Clear();
        foreach (SaveEvent armed in saved.Events)
            _events.Enqueue(armed.Id, (TimeSpan.FromTicks(armed.DueTicks), armed.Order));
        _order = saved.Order;
        _messages.Clear();
        foreach (SaveMessage message in saved.Messages)
            _messages.Add(new ScriptMessage(message.FirstId, message.SecondId, message.Hours,
                _strings?.GetValueOrDefault(message.FirstId), _strings?.GetValueOrDefault(message.SecondId)));
    }
}
