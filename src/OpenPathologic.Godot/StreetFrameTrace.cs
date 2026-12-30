using Godot;
using System.Diagnostics;
using System.Globalization;

namespace OpenPathologic.Godot;

// Owned by one pace-check street pass. All scopes are synchronous on the game thread.
internal sealed class StreetFrameTrace
{
    private readonly record struct Work(string Operation, string? Asset, double Ms, long Bytes);
    private sealed record Frame(string Place, int Number, double Ms, double PauseMs, long Bytes, Work[] Work, string Collection = "");

    private readonly List<Work> _work = [];
    private readonly List<Frame> _longest = new(20);
    private readonly Dictionary<string, Frame> _first = new(StringComparer.OrdinalIgnoreCase);
    private TimeSpan _pause;
    private long _bytes;

    internal readonly struct Scope(StreetFrameTrace trace, string operation, string? asset) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly long _startBytes = GC.GetAllocatedBytesForCurrentThread();

        public void Dispose() => trace._work.Add(new(operation, asset, Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - _startBytes));
    }

    internal Scope Measure(string operation, string? asset = null) => new(this, operation, asset);

    internal void BeginPlace()
    {
        _work.Clear();
        _pause = GC.GetTotalPauseDuration();
        _bytes = GC.GetAllocatedBytesForCurrentThread();
    }

    internal void EndFrame(string place, int number, double ms)
    {
        TimeSpan pause = GC.GetTotalPauseDuration();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        string collection = "";
        if (pause > _pause)
        {
            GCMemoryInfo last = GC.GetGCMemoryInfo(GCKind.Any);
            collection = string.Create(CultureInfo.InvariantCulture,
                $" gc_generation={last.Generation} gc_concurrent={last.Concurrent} gc_promoted_mb={last.PromotedBytes / 1048576.0:F1} gc_heap_mb={last.HeapSizeBytes / 1048576.0:F0}");
        }
        foreach (Work work in _work)
            if (work is { Operation: "character_build", Asset: { } actor } && !_first.ContainsKey(actor))
                _first.Add(actor, new(place, number, ms, (pause - _pause).TotalMilliseconds, bytes - _bytes, [work]));
        if (_longest.Count < 20 || ms > _longest[^1].Ms)
        {
            if (_longest.Count == 20) _longest.RemoveAt(19);
            int position = 0;
            while (position < _longest.Count && _longest[position].Ms >= ms) position++;
            _longest.Insert(position,
                new(place, number, ms, (pause - _pause).TotalMilliseconds, bytes - _bytes, [.. _work], collection));
        }
        _work.Clear();
        _pause = pause;
        _bytes = bytes;
    }

    internal void Report()
    {
        foreach ((string actor, Frame frame) in _first)
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"pace_first {frame.Place} actor={actor} frame={frame.Number} ms={frame.Ms:F2} build_ms={frame.Work[0].Ms:F2} gc_pause_ms={frame.PauseMs:F2}"));
        foreach (Frame frame in _longest)
        {
            string work = string.Join(' ', frame.Work.Select(w => string.Create(CultureInfo.InvariantCulture,
                $"{w.Operation}({w.Asset})={w.Ms:F2}ms/{w.Bytes}B")));
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"pace_long {frame.Place} frame={frame.Number} ms={frame.Ms:F2} gc_pause_ms={frame.PauseMs:F2}{frame.Collection} thread_bytes={frame.Bytes} {work}"));
        }
    }
}
