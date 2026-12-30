using System.Numerics;
using System.Xml.Linq;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    /// <summary>Looks up a 3D key in the actor's Extras and returns an available archive file.</summary>
    public Func<string, string, string?>? CitizenSoundFile { get; set; }

    /// <summary>Starts a one-shot at a scene position in original units (actor, key, file, position).</summary>
    public Action<QuestActor, string, string, Vector3>? PlayCitizenSound { get; set; }

    /// <summary>Requests the indoor attack theme for the challenging resident's scene.</summary>
    public Action<string>? PlayAttackMusic { get; set; }

    /// <summary>Shakes the gamepad: a strength from 0 to 1 and milliseconds.</summary>
    public Action<float, int>? RumbleRequested { get; set; }
}

public sealed partial class QuestNatives
{
    /// <summary>Reads the Sounds3D block of the actor's Extras, then those of the files it refers to. The caller retains the archive.</summary>
    public static string? CitizenSound(VfsArchive actors, string extras, string key)
    {
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentException.ThrowIfNullOrEmpty(key);
        try
        {
            // Voices are in the actor's own file or in one it refers to: citizen_common.xml for people, bull_sounds.xml for a bull.
            // The pers_sounds reference inside Sounds3D has only footsteps.
            XElement own = XElement.Parse(Read(extras));
            return Find(own) ?? own.Elements("reference").Select(r => (string?)r.Attribute("filename")).OfType<string>()
                .Select(name => Find(XElement.Parse(Read(name)))).FirstOrDefault(file => file != null);
        }
        catch (System.Xml.XmlException error)
        {
            throw new MalformedDataException("Invalid citizen sound table.", extras, innerException: error);
        }

        string? Find(XElement xml) => xml.Elements("Sounds3D").Elements()
            .FirstOrDefault(tag => tag.Name.LocalName == key && tag.Value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))?.Value;

        string Read(string path)
        {
            if (actors.GetEntry(path).Size > 1 << 20) throw new UnsupportedFormatException("Citizen Extras too large.", path);
            using var bytes = new MemoryStream();
            actors.CopyEntryTo(path, bytes);
            return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
        }
    }

    /// <summary>Handles citizen sound probes and positional playback. Returns false for unrelated calls.</summary>
    public bool TrySoundCall(string name, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        if (name == "PlayLoopedGlobalSound" && arguments is [string loop, Vector3 at])
        {
            Actor.Loop = new ActorLoop(loop, at);
            RecordSound($"{name} {loop}");
            return true;
        }
        if (!Actor.IsCitizen && !Actor.IsStroller && !Actor.IsHouseRat && Actor.ScriptName != "quest_b1_02_agony.bin") return false;
        object?[] a = arguments;
        switch (name)
        {
            case "PlayGlobalMusic" when a is ["attack"] && Actor.IsCitizen:
                RecordSound("PlayGlobalMusic attack");
                _quests.PlayAttackMusic?.Invoke(Actor.Scene);
                return true;
            case "IsExisting3DSound" or "Is3DSoundLoaded" when a is [_, string key]:
                // On-demand playback: there is no separate asynchronous loading state.
                a[0] = FileOf(key) != null;
                RecordSound($"{name} {key} result={a[0]}");
                return true;
            case "PlayGlobalSound" when a is [string sound, Vector3 offset]:
                Play(sound, offset);
                return true;
            case "Speak" when a is [string speech]:
                Play(speech, Vector3.Zero);
                return true;
            default:
                return false;
        }

        string? FileOf(string key) => Actor.Extras is { } extras ? _quests.CitizenSoundFile?.Invoke(extras, key) : null;

        void Play(string key, Vector3 offset)
        {
            string? file = FileOf(key);
            RecordSound($"{name} {key} file={file ?? "missing"}");
            if (file != null && Actor.Position is { } feet)
                _quests.PlayCitizenSound?.Invoke(Actor, key, file, feet + offset);
        }
    }
}
