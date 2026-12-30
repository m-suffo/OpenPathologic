using Godot;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

/// <summary>What every person of one body has in common: the skinned mesh with its texture, the bind frames and the clips. The street
/// shows hundreds of people of sixteen bodies, and preparing this again for each one stopped the picture for a moment (ENG-131).
/// Nobody may change it: a figure has its own copy only of the clips that repeat.</summary>
/// <param name="HeadBone">The bone a separate head hangs on, or -1 when the body has its own.</param>
/// <param name="Anchor">Where the record of a cutscene starts, or null for an ordinary character.</param>
/// <param name="Names">The clips, in the order of the file.</param>
internal sealed record CharacterModel(SkinnedMesh Body, ArrayMesh Mesh, Skin Skin, Transform3D[] Bind, int HeadBone, SceneHeadTransform? Head,
    AnimationLibrary Clips, string Play, Vector3? Anchor, IReadOnlyList<string> Names) : IDisposable
{
    /// <summary>Whether its bind frames had to be made rigid, which only the people of the quests and the street get.</summary>
    internal bool IsRigid { get; init; }

    public void Dispose()
    {
        Mesh.Dispose();
        Skin.Dispose();
        Clips.Dispose();
    }
}
