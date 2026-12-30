using Godot;

namespace OpenPathologic.Godot;

/// <summary>The floor under the people of the street, found without asking every node of the town for each person (ENG-140). It lists once
/// the meshes the town was built with, which never move or change, and answers as <see cref="RoomCharacter.FloorUnder"/> does. Whether a
/// mesh is still there and shown is read each time, so the hours, the quests, the quality and a removed body need no notice. Everything
/// else in the town, and what enters it later, is walked each time. The nodes belong to the town. Main thread only.</summary>
/// <remarks><see cref="QuestActors"/> makes one each time the town enters the tree: nothing tells of a node added to a town that is out of
/// it. A load and a new game bring another town.</remarks>
internal sealed class StreetFloor(Node3D town)
{
    private readonly List<(MeshInstance3D Node, Aabb Box, Task<FloorMesh>? Floor)> _still = [];
    private readonly List<Node> _others = [];
    private readonly HashSet<ulong> _known = [];

    private readonly TownFloors? _floors = town.GetChildren().OfType<TownFloors>().FirstOrDefault();

    /// <summary>The meshes that never move and the floor known for each, for a check.</summary>
    internal IReadOnlyList<(MeshInstance3D Node, Aabb Box, Task<FloorMesh>? Floor)> Still
    {
        get
        {
            Prepare();
            return _still;
        }
    }

    /// <summary>Lists the town now, which the first question would do otherwise.</summary>
    internal void Prepare()
    {
        if (_known.Count == 0) List();
    }

    /// <summary>Takes a child that entered the town. Does nothing with one it knows, or before the first question, which lists them all.</summary>
    internal void Add(Node child)
    {
        if (_known.Count != 0 && _known.Add(child.GetInstanceId())) _others.Add(child);
    }

    /// <summary>The same as <see cref="RoomCharacter.FloorUnder"/> from the root of the town.</summary>
    internal float? Under(Node3D figure, Vector3 origin, float maxDrop = RoomCharacter.MaxDrop)
    {
        Prepare();
        // The collision bodies near the player come and go.
        _others.RemoveAll(node =>
        {
            if (!GodotObject.IsInstanceValid(node)) return true;
            if (town.IsAncestorOf(node)) return false;
            // Add takes it again if it returns.
            _known.Remove(node.GetInstanceId());
            return true;
        });
        float? best = RoomCharacter.FloorUnder(_others, figure, origin, maxDrop);
        foreach ((MeshInstance3D node, Aabb box, Task<FloorMesh>? floor) in _still)
        {
            if (!RoomCharacter.IsNear(box, origin, maxDrop) || !GodotObject.IsInstanceValid(node) || !town.IsAncestorOf(node)) continue;
            if (FloorOf(node, floor, origin, maxDrop) is { } y && (best == null || y > best)) best = y;
        }
        return best;
    }

    /// <summary>The same as <see cref="RoomCharacter.FloorOf"/>, from the floor known for the mesh when there is one.</summary>
    internal static float? FloorOf(MeshInstance3D node, Task<FloorMesh>? floor, Vector3 origin, float maxDrop) =>
        floor == null ? RoomCharacter.FloorOf(node, origin, maxDrop) :
        node.Visible ? floor.GetAwaiter().GetResult().Under(origin.X, origin.Z, origin.Y + RoomCharacter.FloorReach, origin.Y - maxDrop) : null;

    private void List()
    {
        foreach (Node part in TownParts()) Sort(part);
    }

    private IEnumerable<Node> TownParts()
    {
        foreach (Node child in town.GetChildren())
        {
            _known.Add(child.GetInstanceId());
            if (child is TownSubsetView)
                foreach (Node part in child.GetChildren()) yield return part;
            else yield return child;
        }
    }

    private static bool IsStatic(MeshInstance3D node) =>
        node is { Mesh: not null, Skin: null } && node.GetChildCount() == 0 && !node.HasMeta(RoomCharacter.CharacterMeta);

    private void Sort(Node node)
    {
        // The solids and the plants of the town hold no mesh of their own.
        if (node is CollisionObject3D or MultiMeshInstance3D) return;
        if (node is MeshInstance3D still && IsStatic(still))
        {
            // The town's meshes hold their place in the world: the floors are only good for a mesh that was not moved.
            Transform3D world = RoomCharacter.World(still);
            _still.Add((still, world * still.Mesh.GetAabb(), world == Transform3D.Identity ? _floors?.Of(still.Mesh) : null));
        }
        else _others.Add(node);
    }
}
