using Godot;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>
/// Turns sound keys into playable Ogg Vorbis streams. Owns the Sounds.vfs archive and disposes it.
/// Not thread-safe. Streams are decoded from VFS bytes on every call; there is no cache yet.
/// </summary>
internal sealed class SoundBank : IDisposable
{
    private readonly VfsArchive _sounds;
    private readonly SoundResolver _resolver;

    private SoundBank(VfsArchive sounds, SoundResolver resolver)
    {
        _sounds = sounds;
        _resolver = resolver;
    }

    /// <summary>Opens Sounds.vfs and reads the sound tables of World.vfs and Actors.vfs under <paramref name="dataDirectory"/>.</summary>
    internal static SoundBank Open(string dataDirectory)
    {
        using var world = VfsArchive.Open(Path.Combine(dataDirectory, "World.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251: true);
        IReadOnlyList<SoundTable> tables = SoundCatalog.LoadTables(world, actors);
        VfsArchive sounds = VfsArchive.Open(Path.Combine(dataDirectory, "Sounds.vfs"), useCp1251: true);
        return new SoundBank(sounds, new SoundResolver(sounds, tables));
    }

    /// <summary>Resolves a key; <paramref name="tableName"/> names the actor Extras file whose table applies.</summary>
    internal SoundMatch? Resolve(string key, string? tableName = null) => _resolver.Resolve(key, tableName);

    // stream_sounds values already name archive entries. Plain-key lookup can select another actor's file.
    internal byte[] ReadFile(string path, ref long remainingBytes)
    {
        long size = _sounds.GetEntry(path).Size;
        if (size > remainingBytes) throw new Formats.UnsupportedFormatException("Ambient sound budget exceeded.", path);
        remainingBytes -= size;
        return ReadBytes(path);
    }

    internal byte[] ReadBytes(string path)
    {
        using var bytes = new MemoryStream();
        _sounds.CopyEntryTo(path, bytes);
        return bytes.ToArray();
    }

    internal static AudioStreamOggVorbis DecodeFile(byte[] bytes) =>
        AudioStreamOggVorbis.LoadFromBuffer(bytes)
            ?? throw new InvalidDataException("Invalid ambient Ogg stream.");

    internal AudioStreamOggVorbis LoadFile(string path, ref long remainingBytes) => DecodeFile(ReadFile(path, ref remainingBytes));

    /// <summary>Loads the stream for a key.</summary>
    /// <exception cref="KeyNotFoundException">The key does not resolve.</exception>
    /// <exception cref="InvalidDataException">Godot could not decode the bytes as Ogg Vorbis.</exception>
    internal AudioStreamOggVorbis Load(string key, string? tableName = null)
    {
        SoundMatch match = Resolve(key, tableName) ?? throw new KeyNotFoundException($"Sound key not found: {key}.");
        return Decode(match.Path, ReadBytes(match.Path));
    }

    internal static AudioStreamOggVorbis Decode(string path, byte[] bytes) =>
        AudioStreamOggVorbis.LoadFromBuffer(bytes)
            ?? throw new InvalidDataException($"Godot could not decode {path}.");

    internal bool HasFile(string file)
    {
        try { _sounds.GetEntry(file); }
        catch (KeyNotFoundException) { return false; }
        return true;
    }

    public void Dispose() => _sounds.Dispose();
}
