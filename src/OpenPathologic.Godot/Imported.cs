using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>ImportedScene owns the shared scripts. Each optional import adds only its own file names.</summary>
internal static class Imported
{
    /// <summary>Whether a new game can start as <paramref name="hero"/>.</summary>
    internal static bool CanPlay(Protagonist hero) =>
#if IMPORTED_KLARA
        hero == Protagonist.Klara ||
#endif
#if IMPORTED_HARUSPEX
        hero == Protagonist.Haruspex ||
#endif
        hero == Protagonist.Bachelor;

#if IMPORTED_SCENE
    internal static IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> Objects { get; } = Join(Generated.ImportedScene.Objects,
    [
#if IMPORTED_HARUSPEX
        Generated.ImportedHaruspex.Objects,
#endif
#if IMPORTED_KLARA
        Generated.ImportedKlara.Objects,
#endif
    ]);

    internal static IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>> Quests { get; } = Join(Generated.ImportedScene.Quests,
    [
#if IMPORTED_HARUSPEX
        Generated.ImportedHaruspex.Quests,
#endif
#if IMPORTED_KLARA
        Generated.ImportedKlara.Quests,
#endif
    ]);

    private static IReadOnlyDictionary<string, T> Join<T>(IReadOnlyDictionary<string, T> shared, IReadOnlyDictionary<string, T>[] own) =>
        own.Length == 0 ? shared : new Dictionary<string, T>(shared.Concat(own.SelectMany(scripts => scripts)), StringComparer.OrdinalIgnoreCase);

    internal static WorldScript? World(Protagonist hero) =>
#if IMPORTED_KLARA
        hero == Protagonist.Klara ? Generated.ImportedKlara.World :
#endif
#if IMPORTED_HARUSPEX
        hero == Protagonist.Haruspex ? Generated.ImportedHaruspex.World :
#endif
        hero == Protagonist.Bachelor ? Generated.ImportedScene.World : null;

    /// <summary>Script of the protagonist's <see cref="Protagonist.HomeScene"/>.</summary>
    internal static string HomeScript(Protagonist hero) =>
#if IMPORTED_KLARA
        hero == Protagonist.Klara ? Generated.ImportedKlara.Name :
#endif
#if IMPORTED_HARUSPEX
        hero == Protagonist.Haruspex ? Generated.ImportedHaruspex.Name :
#endif
        Generated.ImportedScene.Name;

    internal static SceneScript CreateHome(Protagonist hero, ScriptHost host, IScriptServices services) =>
#if IMPORTED_KLARA
        hero == Protagonist.Klara ? Generated.ImportedKlara.Create(host, services) :
#endif
#if IMPORTED_HARUSPEX
        hero == Protagonist.Haruspex ? Generated.ImportedHaruspex.Create(host, services) :
#endif
        Generated.ImportedScene.Create(host, services);

    internal static IReadOnlyDictionary<string, Func<ScriptHost, ItemUse, ObjectScript>> Items => Generated.ImportedScene.Items;
#endif
}
