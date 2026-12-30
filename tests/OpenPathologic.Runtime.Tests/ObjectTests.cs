using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-D: synthetic checks of the room object reader and natives.
internal static class ObjectTests
{
    internal static void Reader()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("top.isc", "<Scene><reference filename=\"base.isc\" node=\"Scene\"/><Actor Name=\"box\" Extras=\"box.xml\"/></Scene>"u8.ToArray()),
                ("base.isc", "<Scene><Name>lab</Name><Actor Name=\"plain\"/><Actor Name=\"lab@door1\" Extras=\"door.xml\"/></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs",
                ("npc.xml", "<Extras><Script>speaker.bin</Script><Properties><reference node=\"voice\"/></Properties></Extras>"u8.ToArray()),
                ("guard.xml", "<Extras><reference filename=\"guard_base.xml\" node=\"Extras\"/></Extras>"u8.ToArray()),
                ("guard_base.xml", "<Extras><Script>guard.bin</Script></Extras>"u8.ToArray()),
                ("box.xml", "<Extras><usable/><Script>box.bin</Script><keep/><ContainerCapacity>0</ContainerCapacity></Extras>"u8.ToArray()),
                ("door.xml", "<Extras><Properties><locked type=\"int\">0</locked></Properties><Script>door.bin</Script><Sounds><door_closed>door_closed.ogg</door_closed></Sounds></Extras>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            Check(SceneObjectReader.ReadCharacter(actors, "speaker", "npc.xml").Script == "speaker.bin");
            Check(SceneObjectReader.ReadCharacter(actors, "guard", "guard.xml").Script == "guard.bin");
            SceneObjects read = SceneObjectReader.Read(scenes, actors, "top.isc");
            Check(read.SceneName == "lab" && read.Objects is [
            { Name: "box", Script: "box.bin", ContainerCapacity: 0, IsUsable: true, Properties.Count: 0 },
            { Name: "lab@door1", Script: "door.bin", IsUsable: false, ContainerCapacity: null }]);
            Check(read.Objects[1].Properties["locked"] == 0 && read.Objects[1].Sounds["door_closed"] == "door_closed.ogg");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void InteriorLinks()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("inner.isc", """
                    <Scene>
                      <Actor Name="speaker" Extras="NPC_Danko_Test.xml" Location="pt_test"/>
                      <reference filename="base.isc" node="Scene"/>
                    </Scene>
                    """u8.ToArray()),
                ("base.isc", """
                    <Scene>
                      <Actor Name="outer@door2" Extras="outdoor_door.xml"/>
                      <Actor Name="cot" Extras="bed.xml"/>
                    </Scene>
                    """u8.ToArray()),
                ("unknown.isc", "<Scene><Actor Name=\"other\" Extras=\"NPC_Danko_Other.xml\"/><reference filename=\"base.isc\" node=\"Scene\"/></Scene>"u8.ToArray()),
                ("mixed.isc", "<Scene><Actor Name=\"mixed\" Extras=\"NPC_Danko_Mixed.xml\"/></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs",
                ("NPC_Danko_Test.xml", """
                    <Extras><Script>NPC_Danko_Test.bin</Script>
                      <Properties>
                        <reference filename="voiceover_danko.xml" node="voiceover/test"/>
                      </Properties>
                    </Extras>
                    """u8.ToArray()),
                ("voiceover_danko.xml", """
                    <voiceover><test><reference filename="voiceover_common.xml" node="voiceover/test"/><d1m1>day.mms</d1m1></test></voiceover>
                    """u8.ToArray()),
                ("voiceover_common.xml", "<voiceover><other><c1>x.mms</c1></other><test><c1>any.mms</c1><d1m1>late.mms</d1m1></test></voiceover>"u8.ToArray()),
                ("NPC_Danko_Other.xml", "<Extras><Properties><reference filename=\"voiceover_danko.xml\" node=\"Extras/Properties\"/></Properties></Extras>"u8.ToArray()),
                ("NPC_Danko_Mixed.xml", """
                    <Extras><Properties>
                      <reference filename="voiceover_danko.xml" node="voiceover/mixed"/>
                      <price type="float">0.5</price>
                    </Properties></Extras>
                    """u8.ToArray()),
                ("outdoor_door.xml", """
                    <Extras><reference filename="outdoor_door_base.xml" node="Extras"/>
                      <Properties><locked type="int">0</locked></Properties>
                    </Extras>
                    """u8.ToArray()),
                ("outdoor_door_base.xml", "<Extras><usable/><Script>outdoor_door.bin</Script><Sounds><door_open>test.ogg</door_open></Sounds></Extras>"u8.ToArray()),
                ("bed.xml", "<Extras><usable/><Script>bed.bin</Script></Extras>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            SceneObjects all = SceneObjectReader.Read(scenes, actors, "inner.isc");
            Check(all.Objects is [{ Script: "NPC_Danko_Test.bin", Properties.Count: 0 }, { Script: "outdoor_door.bin" }, { Script: "bed.bin" }]);
            Check(SceneNpcReader.Read(scenes, actors, "inner.isc").Npcs is [{ Name: "speaker", Point: "pt_test" }]);
            SceneObject speaker = SceneObjectReader.ReadCharacter(actors, "speaker", "NPC_Danko_Test.xml");
            Check(speaker.Voices.Count == 2 && speaker.Voices["d1m1"] == "day.mms" && speaker.Voices["c1"] == "any.mms");
            ObjectNatives talker = Room([]).Add(speaker);
            object?[] line = ["c1", null];
            talker.Method("GetProperty", talker.Handle, line);
            Check(line[1] is "any.mms" && talker.HasProperty("d1m1") && !talker.HasProperty("c2"));
            SceneObject door = SceneObjectReader.ReadDoors(scenes, actors, "inner.isc").Objects.Single();
            Check(door is { Name: "outer@door2", Script: "outdoor_door.bin", SoundTable: "outdoor_door_base.xml", IsUsable: true });
            Check(door.Properties["locked"] == 0 && door.Sounds["door_open"] == "test.ogg");
            Check(SceneObjectReader.ReadContainers(scenes, actors, "inner.isc").Objects.Count == 0);
            Check(SceneObjectReader.ReadContainers(scenes, actors, "unknown.isc", includeBeds: true).Objects is [{ Name: "cot" }]);
            Throws<UnsupportedFormatException>(() => SceneObjectReader.Read(scenes, actors, "unknown.isc"));
            Throws<UnsupportedFormatException>(() => SceneObjectReader.Read(scenes, actors, "mixed.isc"));
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void Entrances()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("town.osc", "<Scene><reference filename=\"base.osc\" node=\"Scene\"/></Scene>"u8.ToArray()),
                ("base.osc", "<Scene><Actor Name=\"a&b\"/><Actor Name=\"lab@door1\" Extras=\"outdoor_door_x.xml\"/><Actor Name=\"lab@door2\" Extras=\"missing.xml\"/></Scene>"u8.ToArray()),
                ("cycle.osc", "<Scene><Actor Name=\"lab@door1\" Extras=\"outdoor_door_cycle.xml\"/></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs",
                ("outdoor_door_x.xml", "<Extras><reference filename=\"outdoor_region.xml\" node=\"Extras\"/></Extras>"u8.ToArray()),
                ("outdoor_region.xml", "<Extras><reference filename=\"base.xml\" node=\"Extras\"/><Properties><locked type=\"int\">1</locked><lp type=\"int\">1</lp></Properties></Extras>"u8.ToArray()),
                ("base.xml", "<Extras><usable/><Script>door.bin</Script><Sounds><door_closed>lock.ogg</door_closed></Sounds></Extras>"u8.ToArray()),
                ("outdoor_door_cycle.xml", "<Extras><reference filename=\"outdoor_door_cycle.xml\" node=\"Extras\"/></Extras>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            SceneObject door = SceneObjectReader.ReadDoors(scenes, actors, "town.osc").Objects.Single();
            Check(door is { Name: "lab@door1", Script: "door.bin", Extras: "outdoor_door_x.xml", SoundTable: "base.xml", IsUsable: true });
            Check(door.Properties["lp"] == 1 && door.Properties["locked"] == 1 && door.Sounds["door_closed"] == "lock.ogg");
            Throws<UnsupportedFormatException>(() => SceneObjectReader.ReadDoors(scenes, actors, "cycle.osc"));
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void TownBins()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("town.osc", "<Scene><reference filename=\"base.osc\" node=\"Scene\"/></Scene>"u8.ToArray()),
                ("base.osc", "<Scene><Actor Name=\"lab@door1\" Extras=\"outdoor_door_x.xml\"/><Actor Name=\"trash01\" Extras=\"rubbish_bin.xml\"/><Actor Name=\"urn01\" Extras=\"urna.xml\"/><Actor Name=\"barrel01\" Extras=\"barrel_water.xml\"/><Actor Name=\"pump01\" Extras=\"kolonka_water.xml\"/><Actor Name=\"fountain01\" Extras=\"fontan_water.xml\"/><Actor Name=\"lamp\" Extras=\"lamp.xml\"/></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs",
                ("outdoor_door_x.xml", "<Extras><usable/><Script>door.bin</Script></Extras>"u8.ToArray()),
                ("rubbish_bin.xml", "<Extras><usable/><Script>rubbish_bin.bin</Script></Extras>"u8.ToArray()),
                ("urna.xml", "<Extras><usable/><Script>urna.bin</Script></Extras>"u8.ToArray()),
                ("barrel_water.xml", "<Extras><usable/><Script>barrel_water.bin</Script><Sounds><fill>fill_bottle.ogg</fill></Sounds></Extras>"u8.ToArray()),
                ("kolonka_water.xml", "<Extras><usable/><Script>kolonka_water.bin</Script><Sounds3D><bottle>b.ogg</bottle></Sounds3D></Extras>"u8.ToArray()),
                ("fontan_water.xml", "<Extras><usable/><Script>fontan_water.bin</Script></Extras>"u8.ToArray()),
                ("lamp.xml", "<Extras><Script>lamp.bin</Script></Extras>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            // Doors alone, as before; the town read also keeps the bins and still skips other actors.
            Check(SceneObjectReader.ReadDoors(scenes, actors, "town.osc").Objects is [{ Name: "lab@door1" }]);
            Check(SceneObjectReader.ReadTown(scenes, actors, "town.osc").Objects is
                [{ Name: "lab@door1", Script: "door.bin" }, { Name: "trash01", Script: "rubbish_bin.bin", IsUsable: true },
                { Name: "urn01", Script: "urna.bin", IsUsable: true }, { Name: "barrel01", Script: "barrel_water.bin", IsUsable: true },
                { Name: "pump01", Script: "kolonka_water.bin", IsUsable: true }, { Name: "fountain01", Script: "fontan_water.bin", IsUsable: true }]);
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void DoorNatives()
    {
        var lines = new List<string>();
        var point = new ScenePoint("pt_door1", Vector3.One, Vector3.UnitX);
        var world = new WorldStart(new WorldDefinition("test.bin", new Dictionary<string, string> { ["lab"] = "wrapper.isc" }),
            _ => [point], lines.Add);
        int handle = world.FindActor("lab@door1");
        world.Method("SetProperty", handle, ["locked", true]);
        var definition = new SceneObject("lab@door1", "door.xml", "door.bin",
            new Dictionary<string, int> { ["lp"] = 1, ["locked"] = 0 }, new Dictionary<string, string>(), null, true);
        var town = new ObjectRoom(WorldStart.OutdoorScene, new SceneObjects(null, [definition]), [], lines.Add, world);
        var room = new ObjectRoom("wrapper.isc", new SceneObjects("lab", [definition with { Name = "inside@door1" }]),
            [point], lines.Add, world, outdoor: town);
        ObjectNatives entrance = town.Objects.Single();
        ObjectNatives exit = room.Objects.Single();
        Check(entrance.GetProperty("locked") == 1);
        object?[] a = [null, "lab@door1"];
        exit.Call("FindActor", a);
        Check(a[0] is int door && room.Get(door) == entrance && exit.HasMethod(door, "HasProperty", 2));
        exit.Method("SetProperty", a[0], ["locked", false]);
        Check(entrance.GetProperty("locked") == 0);
        world.Method("SetProperty", handle, ["locked", true]);
        Check(entrance.GetProperty("locked") == 1);
        a = [null, "lab@door1", 0, 3];
        entrance.Call("_strsub", a);
        Check(a[0] is "lab");
        Throws<UnsupportedFormatException>(() => entrance.Call("_strsub", [null, "x", 1, int.MaxValue]));
        a = [null, "lab"];
        entrance.Call("GetSceneByName", a);
        Check(a[0] is "wrapper.isc" && entrance.GetLocator("wrapper.isc", "pt_door1") == point);
        a = [null, "absent"];
        entrance.Call("GetSceneByName", a);
        Check(a[0] == null);
        a = [null];
        entrance.Call("CreateIntVector", a);
        entrance.Method("add", a[0], [403]);
        entrance.Call("SendWorldWndMessage", [200, a[0]]);
        Check(lines[^1].EndsWith("SendWorldWndMessage 200 403", StringComparison.Ordinal));
    }

    internal static void Natives()
    {
        var lines = new List<string>();
        ObjectRoom room = Room(lines);
        ObjectNatives door = room.Find("lab@door1")!;
        ObjectNatives box = room.Find("box")!;
        Check(door.Handle == 2 && box.Handle == 3 && room.Get(3) == box && room.Get(ObjectRoom.PlayerHandle) == null);

        object?[] a = [false];
        box.Call("SetVisibility", a);
        Check(!box.IsVisible);
        a = [true];
        box.Call("IsOverrideActive", a);
        Check(a[0] is false);
        box.Call("ActivateSleepMode", [ObjectRoom.PlayerHandle]);
        var windows = new List<string>();
        room.WindowRequested = windows.Add;
        box.Call("ShowWindow", ["microscope.xml", false]);
        box.Call("ShowWindow", ["people.xml", false]);
        Check(windows is ["microscope.xml", "people.xml"] && room.WindowRequests.SequenceEqual(windows));
        box.Call("Barter", [ObjectRoom.PlayerHandle]);
        room.SetVariable("nouse_container", 1);
        a = ["nouse_container", null];
        box.Call("GetVariable", a);
        Check(a[1] is 1);
        a = ["unset", null];
        box.Call("GetVariable", a);
        Check(a[1] is 0);
        var sounds = new List<SoundRequest>();
        room.SoundRequested = sounds.Add;
        door.Call("PlaySound", ["door_closed"]);
        door.Call("PlaySharedSound", ["door_open"]);
        Check(sounds is [{ Actor: "lab@door1", Key: "door_closed", Table: "door.xml", IsShared: false },
        { Key: "door_open", Table: "door.xml", IsShared: true }]);
        Check(lines.Contains("box: ActivateSleepMode user=1") && lines.Contains("box: ShowWindow microscope.xml False") &&
            lines.Contains("box: Barter user=1 capacity=0 items=0") &&
            lines.Contains("lab@door1: PlaySound door_closed file=door_closed.ogg") &&
            lines.Contains("lab@door1: PlaySharedSound door_open file=null"));

        // Door side: closed, open to either side, closed again. ClassifyActor reports the adapter's input.
        door.IsActorClassified = true;
        a = [false, ObjectRoom.PlayerHandle];
        door.Call("ClassifyActor", a);
        Check(a[0] is true);
        a = [null];
        door.Call("GetOpenSide", a);
        Check(a[0] is 0);
        door.Call("Open", [true]);
        Check(door.OpenSide == 1);
        door.Call("Open", [false]);
        Check(door.OpenSide == -1);
        door.Call("Close", []);
        Check(door.OpenSide == 0);

        // Properties: own GetProperty, and SetProperty or GetProperty through a FindActor handle.
        a = ["locked", null];
        door.Call("GetProperty", a);
        Check(a[1] is 0);
        a = [null, "lab@door1"];
        box.Call("FindActor", a);
        Check(a[0] is 2);
        box.Method("SetProperty", 2, ["locked", true]);
        Check(door.GetProperty("locked") == 1);
        a = ["locked", null];
        box.Method("GetProperty", 2, a);
        Check(a[1] is 1);
        a = [null, "player"];
        box.Call("FindActor", a);
        Check(a[0] is ObjectRoom.PlayerHandle);
        a = [null, "missing"];
        box.Call("FindActor", a);
        Check(a[0] is 0);

        // Names and scenes, as indoor_door builds pt_<scene>@<suffix>.
        a = [null];
        door.Call("GetActorName", a);
        Check(a[0] is "lab@door1");
        a = [null];
        door.Call("GetScene", a);
        Check(a[0] is "top.isc");
        a = [null];
        door.Method("GetName", "top.isc", a);
        Check(a[0] is "lab");
        a = [null];
        door.Call("GetMainOutdoorScene", a);
        Check(a[0] is WorldStart.OutdoorScene);
        a = [null, "lab@door1", "@"];
        door.Call("_strchr", a);
        Check(a[0] is 3);
        a = [null, "lab", "@"];
        door.Call("_strchr", a);
        Check(a[0] is -1);
        a = [null, "lab@door1", 4];
        door.Call("_strsub", a);
        Check(a[0] is "door1");
        Throws<UnsupportedFormatException>(() => door.Call("_strsub", [null, "lab", 4]));
        Check(door.GetLocator(WorldStart.OutdoorScene, "pt_lab@door1") == null &&
            door.GetLocator("top.isc", "pt_inside") is { Name: "pt_inside" });
        Check(lines.Contains("lab@door1: GetLocator pt_lab@door1 found=False outdoor=unloaded"));
        door.Call("Teleport", [ObjectRoom.PlayerHandle, WorldStart.OutdoorScene, Vector3.Zero, Vector3.UnitZ]);
        a = [false];
        box.Method("IsOnGround", ObjectRoom.PlayerHandle, a);
        Check(a[0] is true);
        box.Event(87, 0);
        Check(lines.Contains("box: Event87 handler=0"));

        Throws<UnsupportedFormatException>(() => box.Call("Missing", []));
        Throws<UnsupportedFormatException>(() => box.Method("SetProperty", 99, ["locked", 1]));
        Throws<UnsupportedFormatException>(() => box.Unproven(4, 88));
        Check(room.Requests.Count == lines.Count && lines[^1].Contains("88", StringComparison.Ordinal));
    }

    // ENG-33 D1-G: opcode 88, HasProperty, outdoor points and the player's teleport request.
    internal static void ExitNatives()
    {
        var lines = new List<string>();
        var outdoor = new ScenePoint("pt_lab@door1", new Vector3(5, 6, 7), Vector3.UnitX);
        ObjectRoom room = Room(lines, outdoorPoints: () => [outdoor]);
        ObjectNatives door = room.Find("lab@door1")!;
        Check(door.GetLocator(WorldStart.OutdoorScene, "pt_lab@door1") == outdoor &&
            door.GetLocator(WorldStart.OutdoorScene, "pt_missing") == null &&
            lines.Contains("lab@door1: GetLocator pt_lab@door1 found=True"));
        Check(door.HasMethod(door.Handle, "HasProperty", 2) && door.HasMethod(door.Handle, "GetProperty", 2) &&
            !door.HasMethod(door.Handle, "IsDead", 1) && !door.HasMethod(0, "HasProperty", 2) &&
            !door.HasMethod(ObjectRoom.PlayerHandle, "HasProperty", 2));
        object?[] a = ["locked", null];
        door.Method("HasProperty", door.Handle, a);
        Check(a[1] is true);
        a = ["lp", null];
        door.Method("HasProperty", door.Handle, a);
        Check(a[1] is false);
        Check(room.TakeTeleport() == null);
        door.Call("Teleport", [ObjectRoom.PlayerHandle, WorldStart.OutdoorScene, outdoor.Position, outdoor.Direction]);
        Check(room.TakeTeleport() is { Scene: WorldStart.OutdoorScene } placement && placement.Position == outdoor.Position &&
            placement.Direction == outdoor.Direction && room.TakeTeleport() == null);
        // Another actor's teleport is not the player's scene change.
        door.Call("Teleport", [door.Handle, WorldStart.OutdoorScene, outdoor.Position, outdoor.Direction]);
        Check(room.TakeTeleport() == null);
    }

    internal static void DialogueNatives()
    {
        var strings = new Dictionary<int, string> { [1] = "Speaker", [2] = "Bio", [3] = "Hello", [4] = "Go", [5] = "Bye" };
        ObjectRoom room = Room([], strings: strings);
        ObjectNatives actor = room.Find("box")!;
        object?[] handle = [null];
        actor.Call("CreateDialog", handle);
        Dialogue dialog = room.Dialogue;
        Check(ReferenceEquals(dialog, handle[0]));
        actor.Method("SetNPCName", dialog, [1]);
        actor.Method("SetNPCDescription", dialog, [2]);
        actor.Method("SetPhoto", dialog, ["a"]);
        actor.Method("SetPhoto2", dialog, ["b"]);
        actor.Method("SetPlayerName", dialog, [7]);
        Check(dialog is { NpcName: "Speaker", NpcDescription: "Bio", Photo: "a", Photo2: "b", PlayerNameId: 7 });
        actor.Call("DoDialog", handle);
        actor.Method("SetMessage", dialog, ["happy", 3]);
        actor.Method("AddReply", dialog, [5, -1, 12]);
        actor.Method("AddReply", dialog, [4, 6, 11]);
        Check(dialog is { IsOpen: true, Emotion: "happy", MessageId: 3, Message: "Hello", Replies.Count: 2 });
        object?[] result = [null];
        actor.Method("IsDialogEnd", dialog, result);
        Check(result[0] is false);
        Throws<UnsupportedFormatException>(() => actor.Call("CreateDialog", [null]));
        Throws<UnsupportedFormatException>(() => actor.Method("AddReply", dialog, [99, 1, 1]));
        Throws<UnsupportedFormatException>(() => actor.Method("SetPhoto", dialog, [1]));
        var events = new List<int>();
        dialog.Bind((next, reply) =>
        {
            events.Add(reply);
            if (next == -1) return true;
            Check(next == 6);
            actor.Method("ClearReplies", dialog, []);
            actor.Method("AddReply", dialog, [5, -1, 14]);
            return false;
        }, () =>
        {
            actor.Method("IsDialogEnd", dialog, result);
            Check(result[0] is true);
            actor.Call("StopDialog", handle);
            actor.Method("GetReturnValue", dialog, result);
            events.Add((int)result[0]!);
        });
        dialog.AfterStop(() => events.Add(99));
        Throws<ArgumentOutOfRangeException>(() => dialog.Choose(-1));
        Throws<ArgumentOutOfRangeException>(() => dialog.Choose(2));
        dialog.Choose(1);
        Check(events is [11] && dialog.Replies is [{ Text: "Bye", ReplyId: 14 }] && dialog.IsOpen);
        dialog.Choose(0);
        Check(events is [11, 14, 14, 99] && !dialog.IsOpen);
        Throws<InvalidOperationException>(() => dialog.Choose(0));
        actor.Call("CreateDialog", handle);
        Check(!dialog.HasEnded && dialog.Replies.Count == 0 && dialog.NpcName.Length == 0);
    }

    // ENG-71: a first meeting opens the day's conversation as it closes; what waits for the use to end waits for that one too.
    internal static void DialogueChain()
    {
        ObjectRoom room = Room([], strings: new Dictionary<int, string> { [5] = "Bye" });
        ObjectNatives actor = room.Find("box")!;
        Dialogue dialog = room.Dialogue;
        var events = new List<string>();
        Open("meeting");
        dialog.AfterStop(() =>
        {
            events.Add("met");
            Open("day");
            dialog.AfterStop(() => events.Add("result"));
        });
        dialog.AfterStop(() => events.Add("idle"));
        dialog.Choose(0);
        Check(string.Join(',', events) == "meeting,met" && dialog is { IsOpen: true, HasEnded: false, Openings: 2 });
        dialog.Choose(0);
        Check(string.Join(',', events) == "meeting,met,day,result,idle" && dialog is { IsOpen: false, HasEnded: true });

        void Open(string name)
        {
            object?[] handle = [null];
            actor.Call("CreateDialog", handle);
            actor.Call("DoDialog", handle);
            actor.Method("AddReply", dialog, [5, -1, 1]);
            dialog.Bind((_, _) => true, () => { events.Add(name); actor.Call("StopDialog", handle); });
        }
    }

    // ENG-124: the world replaces the lines of whoever talks. Any reply ends it with no reply of the script, and the day's conversation
    // that a first meeting opens does not say the same again.
    internal static void DialogueInstead()
    {
        FixedTalk? instead = null;
        var world = new WorldStart(new WorldDefinition("test.bin", new Dictionary<string, string>()), _ => [], _ => { }) { TalkInstead = () => instead };
        ObjectRoom room = Room([], world, new Dictionary<int, string> { [3] = "Hello", [5] = "Bye" });
        ObjectNatives actor = room.Find("box")!;
        Dialogue dialog = room.Dialogue;
        var events = new List<string>();
        Open("own");
        Check(dialog is { Message: "Hello", Replies: [{ Text: "Bye" }] });
        // What was open goes on as it was.
        instead = new FixedTalk("Go.", ["No.", "Yes."]);
        Check(dialog.Message == "Hello");
        dialog.Choose(0);
        Check(string.Join(',', events) == "reply1,own" && !dialog.IsOpen);

        events.Clear();
        Open("meeting");
        dialog.AfterStop(() => Open("day"));
        dialog.AfterStop(() => events.Add("idle"));
        Check(dialog is { IsOpen: true, Message: "Go.", Replies: [{ Text: "No." }, { Text: "Yes." }] });
        Throws<ArgumentOutOfRangeException>(() => dialog.Choose(2));
        dialog.Choose(1);
        Check(string.Join(',', events) == "reply-1,meeting,reply-1,day,idle" && dialog is { IsOpen: false, HasEnded: true });

        instead = null;
        Open("own");
        Check(dialog.Message == "Hello");

        void Open(string name)
        {
            object?[] handle = [null];
            actor.Call("CreateDialog", handle);
            actor.Call("DoDialog", handle);
            actor.Method("SetMessage", dialog, ["Neutral", 3]);
            actor.Method("AddReply", dialog, [5, -1, 1]);
            dialog.Bind((next, reply) => { events.Add($"reply{reply}"); return next == -1; }, () =>
            {
                object?[] result = [null];
                actor.Method("IsDialogEnd", dialog, result);
                Check(result[0] is true);
                events.Add(name);
                actor.Call("StopDialog", handle);
            });
        }
    }

    internal static void DialogueEffects()
    {
        var lines = new List<string>();
        var world = new WorldStart(new WorldDefinition("test.bin", new Dictionary<string, string>()), _ => [], lines.Add);
        ObjectRoom room = Room(lines, world);
        ObjectNatives actor = room.Find("box")!;
        object?[] output = [null];
        actor.Call("self", output);
        Check(Equals(output[0], actor.Handle));
        actor.Call("SetVariable", ["intro", 1]);
        Check(world.Variables["intro"] is 1);
        world.Call("SetVariable", ["intro", 2]);
        object?[] variable = ["intro", null];
        actor.Call("GetVariable", variable);
        Check(variable[1] is 2);
        actor.Method("GetMap", WorldStart.OutdoorScene, output);
        actor.Method("AddMark", output[0], ["test", "point", 1, 10, 6f]);
        Check(world.Marks["test"] == new MapMark("test", "point", 1, 10, 6f));
        actor.Method("SetMapParams", output[0], [null, null, 2]);
        actor.Method("ShowMap", room.Dialogue, output);
        Check(lines.Contains("box: Stub SetMapParams null null 2") && lines.Contains("box: Stub ShowMap"));
        ObjectNatives door = room.Find("lab@door1")!;
        door.SetProperty("locked", 1);
        object?[] found = [null, door.Name];
        actor.Call("FindActor", found);
        actor.Method("SetProperty", found[0], ["locked", false]);
        Check(door.GetProperty("locked") == 0);
    }

    internal static void DialogueStubs()
    {
        var lines = new List<string>();
        ObjectNatives actor = Room(lines).Find("box")!;
        foreach (string name in new[] { "lshHasAnimation", "lshHasSpeech" })
        {
            object?[] args = [true, "sample"];
            actor.Call(name, args);
            Check(args[0] is false && lines[^1] == $"box: Stub {name} sample");
        }
        foreach ((string name, int count) in new (string, int)[] {
            ("PlayAnimation", 2), ("WaitForAnimEnd", 0), ("lshGetAnimTimes", 3), ("lshPlayAnimation", 3),
            ("lshStopAnimation", 0), ("lshWaitForAnimEnd", 0), ("lshPlaySpeech", 1), ("lshStopSpeech", 0),
            ("CameraSwitchToNormal", 1), ("StopAnimation", 0), ("StopGroup0", 0) })
        {
            actor.Call(name, new object?[count]);
            Check(lines[^1] == $"box: Stub {name}");
        }
        actor.Stub("CameraTransit");
        Check(lines[^1] == "box: Stub CameraTransit");
        Throws<UnsupportedFormatException>(() => actor.Call("PlayAnimation", []));
    }

    internal static ObjectRoom Room(List<string> lines, WorldStart? world = null, IReadOnlyDictionary<int, string>? strings = null,
        Func<IReadOnlyList<ScenePoint>>? outdoorPoints = null)
    {
        var properties = new Dictionary<string, int> { ["locked"] = 0 };
        var sounds = new Dictionary<string, string> { ["door_closed"] = "door_closed.ogg" };
        var objects = new SceneObjects("lab", [
            new SceneObject("lab@door1", "door.xml", "door.bin", properties, sounds, null, true),
            new SceneObject("box", "box.xml", "box.bin", new Dictionary<string, int>(), new Dictionary<string, string>(), 0, true)]);
        return new ObjectRoom("top.isc", objects, [new ScenePoint("pt_inside", Vector3.One, Vector3.UnitZ)], lines.Add, world, strings, outdoorPoints);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
