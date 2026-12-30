using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>What the files say of the people of the streets: who the scene declares, who lives in the houses and where one can walk. It changes
/// nothing in the world, so any thread can read it before the player goes out (ENG-134).</summary>
internal sealed record TownPlan(IReadOnlyList<ScenePlacedActor> Actors, IReadOnlyList<HouseCitizen> Citizens, SceneNavigation? Navigation, StreetMap? Streets)
{
    /// <summary><paramref name="points"/> are the outdoor points of the world.</summary>
    internal static TownPlan Read(string directory, Protagonist hero, IReadOnlyList<ScenePoint> points, Func<string, bool> isImported)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var definitions = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        SceneNavigation? navigation = SceneNavigation.Read(scenes, hero.Town);
        return new TownPlan(SceneQuestActorReader.Read(scenes, definitions, hero.Town, () => points, isImported),
            [.. SceneQuestActorReader.Citizens(WorldReader.Read(worlds, scenes, hero.World), scenes, definitions, scripts)], navigation,
            navigation == null ? null : StreetMap.Read(scenes, definitions, hero.Town, points, navigation.Graph));
    }
}
