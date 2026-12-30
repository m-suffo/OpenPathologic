using OpenPathologic.Runtime;

namespace OpenPathologic.Generated;

/// <summary>What the game uses of the imported scripts, with nothing inside (ENG-90). The demo is built against this assembly and never
/// carries it: the player's PC makes the real one, with the same name, from its own copy of the game.</summary>
internal static class ImportedScene
{
    // The compiler copies a constant into the game, so it has to be the name the import writes.
    internal const string Name = "scene_eva_danko.bin";
    internal static WorldScript? World => throw Missing();
    internal static IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> Objects => throw Missing();
    internal static IReadOnlyDictionary<string, Func<ScriptHost, ItemUse, ObjectScript>> Items => throw Missing();
    internal static IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>> Quests => throw Missing();

    internal static SceneScript Create(ScriptHost host, IScriptServices services) => throw Missing();

    private static InvalidOperationException Missing() => new("The scripts of the game were not imported.");
}
