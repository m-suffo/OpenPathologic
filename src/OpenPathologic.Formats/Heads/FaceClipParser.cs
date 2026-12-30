using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>Reads Classic HD .mms face clips.</summary>
public static class FaceClipParser
{
    /// <summary>Maximum input size in bytes. Observed files are below 269 KB.</summary>
    public const int MaxSize = 4 * 1024 * 1024;
    private const int MaxTrackCount = 256;
    private const int MaxItemCount = 65536;
    private const int MaxKeyCount = 65536;
    private const uint Signature = 0x46534d4d; // MMSF
    private const int HeaderSize = 32;

    /// <summary>Reads every track. The editor data before them and the hotkey library after them are skipped by length.</summary>
    public static FaceClip Parse(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Face clip exceeds the size limit.", resourcePath, dataOffset);
        var reader = new HeadReader(bytes, resourcePath, dataOffset);
        if (reader.UInt32() != Signature || reader.UInt32() is not (2 or 3)) throw reader.Unsupported("Unknown face clip header.");
        int size = reader.Count(MaxSize, 1);
        int durationMs = reader.Milliseconds();
        int trackCount = reader.Count(MaxTrackCount, HeaderSize);
        int leadSize = reader.Count(MaxSize, 1);
        uint libraryOffset = reader.UInt32();
        if (libraryOffset == 0 ? size != bytes.Length - HeaderSize : libraryOffset != HeaderSize + size)
            throw reader.Malformed("Face clip size disagrees with its header.");
        reader.UInt32();
        if (size < leadSize) throw reader.Malformed("Face clip data is shorter than its lead.");

        var tracks = new HeadReader(bytes.Slice(HeaderSize, size), resourcePath, dataOffset + HeaderSize);
        tracks.Take(leadSize);
        string? soundName = null;
        var items = new List<FaceClipItem>();
        for (int i = 0; i < trackCount; i++)
        {
            tracks.UInt32(); // 1, or 9 in six tracks. Meaning open.
            int trackSize = tracks.Count(MaxSize, 1);
            int itemCount = tracks.Count(MaxItemCount, HeaderSize);
            uint nameSize = tracks.UInt32();
            tracks.Zeros(4);
            HeadReader track = tracks.Part(trackSize);
            string trackName = nameSize == 0 ? "" : track.LongName();
            if (nameSize != 0 && trackName.Length + 4 != nameSize) throw track.Malformed("Face track name size disagrees.");
            for (int j = 0; j < itemCount; j++)
            {
                uint kind = track.UInt32();
                track.UInt32(); // Flags. Meaning open.
                int itemSize = track.Count(MaxSize, 1);
                int startMs = track.Milliseconds(), itemMs = track.Milliseconds();
                track.Zeros(3);
                HeadReader item = track.Part(itemSize);
                string name = item.LongName();
                if (kind == 2)
                {
                    item.LongName(); // The same file again.
                    soundName ??= name;
                }
                else if (kind == 1)
                {
                    int count = item.Count(MaxKeyCount, 8);
                    if (count == 0) throw item.Malformed("Face clip item has no keys.");
                    Vector2[] keys = item.Curve(count);
                    for (int k = 0; k < count; k++) keys[k].Y /= 100; // Stored as a percentage.
                    items.Add(new FaceClipItem(name, startMs, itemMs, Array.AsReadOnly(keys), trackName));
                }
                else throw item.Unsupported("Unknown face clip item.");
                item.RequireEnd();
            }
            track.RequireEnd();
        }
        tracks.RequireEnd();
        return new FaceClip(durationMs, soundName, items.AsReadOnly());
    }
}
