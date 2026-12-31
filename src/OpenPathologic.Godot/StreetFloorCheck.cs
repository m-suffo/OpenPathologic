#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>street-floor-check: <see cref="StreetFloor"/> gives everyone in the street the floor that the walk over the whole town gives, by day
/// and by night, and still does after each thing that changes the town: a mesh added, hidden, shown or removed, with the player there or in
/// a house, the subsets of a district, and a load.</summary>
internal static class StreetFloorCheck
{
    private const string House = "shouse1_kabak_danko.isc";
    // Over the roofs: there is no other floor.
    private const float SlabMeters = 200;
    private static readonly string SavePath = ProjectSettings.GlobalizePath("user://checks/street-floor-check.json");
    // The second half runs in the world the load starts.
    private static bool _isLoading;

    internal static async Task<bool> Run(RoomView view, RoomScriptServices services)
    {
        QuestWorld quests = services.World!.Quests!;
        view.SetProcess(true);
        int compared = 0, floors = 0;
        if (_isLoading)
        {
            Require(view.WasLoaded && view.TownPlayer != null, "The load did not reach the street.");
            await Frames(120);
            Everyone("loaded");
            Points("loaded");
            await Changes();
            File.Delete(SavePath);
            GD.Print("Street floor check passed.");
            return false;
        }

        services.Advance(TimeSpan.FromHours(10) - services.Host.Clock.Elapsed);
        await view.EnterTown();
        // After the one that draws them: each person when he appears, at the point his script gives.
        quests.ActorAdded += Appeared;
        Points("day");
        Everywhere();
        await Streets("day");
        await Changes();
        await Subsets();
        while (services.Host.Clock.Elapsed.TotalHours < 21) services.Advance(TimeSpan.FromHours(1));
        await Streets("night");
        Points("night");
        quests.ActorAdded -= Appeared;
        Require(view.QuickSave(SavePath) == "Game saved.", "The game was not saved.");
        _isLoading = true;
        Require(view.QuickLoad(SavePath) == "Loading.", "The load did not start.");
        return true;

        QuestActors People() => view.Active.GetChildren().OfType<QuestActors>().Single();

        float? Same(Node3D figure, Vector3 spot, string what)
        {
            QuestActors people = People();
            float? found = people.FloorUnder(figure, spot), walked = RoomCharacter.FloorUnder(view.Active, figure, spot);
            Require(IsSame(found, walked), $"The floor under {what} at {spot} is {walked ?? float.NaN} and not {found ?? float.NaN}.");
            compared++;
            if (walked != null) floors++;
            return walked;
        }

        void Appeared(QuestActor actor)
        {
            if (actor.Position is { } point && People().Nodes.TryGetValue(actor.Handle, out Node3D? figure))
                Same(figure, RoomGeometry.PositionMeters(point), actor.Name);
        }

        void Everyone(string when)
        {
            int before = compared;
            foreach (QuestActor actor in quests.Actors.Where(actor => !actor.IsRemoved && actor.Scene == WorldStart.OutdoorScene).ToArray()) Appeared(actor);
            GD.Print($"street_floor when={when} people={compared - before}");
        }

        void Points(string when)
        {
            (int before, int found) = (compared, floors);
            foreach (ScenePoint point in quests.OutdoorPoints) Same(view.TownPlayer!, RoomGeometry.PositionMeters(point.Position), point.Name);
            GD.Print($"street_floor when={when} points={compared - before} with_floor={floors - found}");
            Require(floors - found > 100, "Too few points have a floor to compare.");
        }

        // Every mesh of the town against Godot's own triangles: over the middle and near a corner of some of them, and at chance points.
        void Everywhere()
        {
            var street = new StreetFloor(view.Active);
            (int meshes, long triangles, long bytes) = view.Active.GetChildren().OfType<TownFloors>().Single().Size;
            var random = new Random(154);
            int asked = 0, with = 0, slow = 0, more = 0, less = 0, chance = 0, moreByChance = 0;
            foreach ((MeshInstance3D node, Aabb box, Task<FloorMesh>? floor) in street.Still)
            {
                if (floor == null)
                {
                    slow++;
                    continue;
                }
                if (!node.Visible) continue;
                Vector3[] faces = node.Transform * node.Mesh.GetFaces();
                int step = Math.Max(1, faces.Length / 3 / 60) * 3;
                for (int i = 0; i < faces.Length; i += step)
                {
                    Compare((faces[i] + faces[i + 1] + faces[i + 2]) / 3);
                    Compare(faces[i] * 0.98f + faces[i + 1] * 0.01f + faces[i + 2] * 0.01f);
                    Compare(box.Position + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * box.Size, isChance: true);
                }

                void Compare(Vector3 spot, bool isChance = false)
                {
                    float? expected = RoomCharacter.FloorOf(node, spot, RoomCharacter.MaxDrop), given = StreetFloor.FloorOf(node, floor, spot, RoomCharacter.MaxDrop);
                    asked++;
                    if (!IsSame(expected, given))
                    {
                        // Godot rounds the corners to 0.1 mm and passes over a floor within 1 mm of something steep, so ours may find one more.
                        bool isLess = expected != null && (given == null || given < expected);
                        if (isLess) less++;
                        else
                        {
                            more++;
                            if (isChance) moreByChance++;
                        }
                        if (isLess && less <= 20) GD.Print($"street_floor differs at={spot} godot={expected ?? float.NaN} ours={given ?? float.NaN}");
                    }
                    if (expected != null) with++;
                    if (expected != null && isChance) chance++;
                }
            }
            GD.Print($"street_floor everywhere={asked} with_floor={with} meshes={meshes} triangles={triangles} kb={bytes >> 10} others={slow} more={more} less={less} by_chance={chance} more_by_chance={moreByChance}");
            Require(with > 10000 && slow < 20, "Too little of the town was compared.");
            Require(less * 1000 < with && moreByChance * 50 < chance, "The floors of the town are not those of its meshes.");
        }

        // The two ways work out the height with different arithmetic.
        static bool IsSame(float? left, float? right) => left is { } a && right is { } b ? MathF.Abs(a - b) < 0.001f : left == null && right == null;

        async Task Streets(string time)
        {
            int before = compared;
            foreach (ScenePoint place in PaceCheck.Places(services))
            {
                await view.Enter(new PlayerPlacement(WorldStart.OutdoorScene, place.Position, place.Direction));
                await Frames(180);
                Everyone($"{time}_{place.Name}");
            }
            GD.Print($"street_floor when={time} compared={compared - before}");
            Require(compared - before > 100, "Too few people to compare.");
        }

        // What each change does to the floor at one place, so that a list that misses it cannot pass.
        async Task Changes()
        {
            Vector3 spot = view.TownPlayer!.GlobalPosition with { Y = SlabMeters };
            float top = SlabMeters - 0.25f;
            Expect(null, "nothing");
            MeshInstance3D slab = Slab();
            view.Active.AddChild(slab);
            Expect(top, "a mesh that was added");
            slab.Hide();
            Expect(null, "a hidden mesh");
            slab.Show();
            Expect(top, "a mesh that was shown");
            Node3D street = view.Active;
            await Visit(() => Expect(top, "a mesh that stayed"));
            slab.Hide();
            Expect(null, "a listed mesh that was hidden");
            slab.Show();
            slab.Free();
            Expect(null, "a mesh that was removed");
            view.Active.AddChild(slab = Slab());
            Expect(top, "a mesh that was added again");
            view.Active.RemoveChild(slab);
            Expect(null, "a mesh that was taken out");
            view.Active.AddChild(slab);
            Expect(top, "a mesh that returned");
            slab.Free();
            // Someone placed meanwhile looks for his floor as the street comes back, when what was added after the people has yet to enter.
            float? onEntry = null;
            var newcomer = new Node3D();
            await Visit(() => Expect(top, "a mesh added while the player was in a house"), () =>
            {
                street.AddChild(slab = Slab());
                QuestActors people = street.GetChildren().OfType<QuestActors>().Single();
                newcomer.TreeEntered += () => onEntry = people.FloorUnder(newcomer, spot);
                people.AddChild(newcomer);
            });
            newcomer.Free();
            Require(onEntry is { } entered && Mathf.IsEqualApprox(entered, top, 0.001f), $"The floor of a newcomer on entry is {onEntry ?? float.NaN}, not {top}.");
            await Visit(() => Expect(null, "a mesh removed while the player was in a house"), () => slab.Free());
            GD.Print("street_floor changes=ok");

            MeshInstance3D Slab() => new() { Mesh = new BoxMesh { Size = new Vector3(2, 0.5f, 2) }, Position = spot + Vector3.Down * 0.5f };

            void Expect(float? wanted, string what)
            {
                float? floor = Same(view.TownPlayer!, spot, what);
                Require(floor is { } y ? wanted is { } expected && Mathf.IsEqualApprox(y, expected, 0.001f) : wanted == null, $"Unexpected floor for {what}: {floor}.");
            }

            async Task Visit(Action back, Action? inside = null)
            {
                ScenePoint door = services.World!.GetLocator(House, "pt_door1")!;
                await view.Enter(new PlayerPlacement(House, door.Position, door.Direction));
                inside?.Invoke();
                await view.EnterTown();
                Require(view.Active == street, "The player did not come back to the same street.");
                back();
            }
        }

        // One triangle of each piece that a district shows or hides, before and after a script changes it.
        async Task Subsets()
        {
            TownSubsetView subsets = view.Active.GetChildren().OfType<TownSubsetView>().Single();
            Vector3[] spots = [.. subsets.Surfaces.SelectMany(surface => Flat(surface.Node))];
            float?[] Floors() => [.. spots.Select(spot => Same(view.TownPlayer!, spot, "a piece of a building"))];
            float?[] before = Floors();
            services.World!.Method("EnableSubsets", WorldStart.OutdoorScene, [4, 200, true, false]);
            await Frames(2);
            int changed = Floors().Zip(before).Count(pair => pair.First != pair.Second);
            GD.Print($"street_floor subset_spots={spots.Length} changed={changed}");
            Require(changed != 0, "The subsets changed no floor.");
            Points("subsets");
        }

        static IEnumerable<Vector3> Flat(MeshInstance3D node)
        {
            Vector3[] faces = node.Transform * node.Mesh.GetFaces();
            for (int i = 0; i < faces.Length; i += 3)
            {
                Vector3 normal = (faces[i + 1] - faces[i]).Cross(faces[i + 2] - faces[i]);
                if (MathF.Abs(normal.Y) < 0.9f * normal.Length()) continue;
                yield return (faces[i] + faces[i + 1] + faces[i + 2]) / 3 + Vector3.Up * 0.1f;
                yield break;
            }
        }

        async Task Frames(int count)
        {
            for (int i = 0; i < count; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
    }
}
#endif
