#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// Same first replies as day1-quests. Stage the speakers, without navigating between houses.
internal static class JournalCheck
{
    private static int _mapsShown;

    internal static void Run(RoomScriptServices services, PlayerSession session, string directory)
    {
        QuestWorld quests = services.World!.Quests!;
        WorldStart world = quests.World;
        JournalWindow journal = session.Journal!;
        Diary diary = quests.Diary;
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        Require(diary.Entries is [{ Id: 30, Section: 0 }] && session.Hud.NoticeIcon == "diary", "Missing opening mission.");
        session.Hud.Tick(4.1);
        Require(session.Hud.NoticeIcon == "mail", "Missing the initial letter's notice.");
        session.Hud.Tick(4.1);
        Talk("Eva");
        Require(world.Marks.Count == 3 && diary.Entries.Count == 1, "Unexpected Eva marks or entries.");
        Talk("Georg");
        Require(diary.Entries is [_, { Id: 2, ParentId: -1 }, { Id: 31, ParentId: 2 }] && diary.SelectedSection == 1,
            "Georg's first journal update is incomplete.");
        Require(session.Hud.NoticeIcon == "diary", "Missing diary notice.");
        session.Hud.Tick(4.1);
        Require(session.Hud.NoticeIcon.Length == 0, "Diary notice did not expire.");
        Talk("Maria");
        Talk("Viktor");
        TalkActor("pers_patrool");
        Talk("Alexandr");
        Talk("BigVlad");
        Talk("MladVlad");
        Talk("Anna");
        Talk("Julia");
        Talk("Lara");
        Talk("Ospina");
        Talk("BigVlad");
        Talk("MladVlad", 1);
        TalkActor("NPC_Rubin");
        Talk("Georg");
        Require(world.Variables["d1q01"] is 1000 && diary.Entries.Count == 16, "Unexpected day-one dialogue outcome.");

        QuestActor powder = quests.Actors.Single(a => a.Extras == "d1q04_item_powder.xml" && !a.IsRemoved);
        world.PlayerScene = powder.Scene;
        Require(quests.Use(powder.Handle, world.FindActor("player")), "Powder use failed.");
        session.Refresh();
        Require(quests.ItemMessages is [{ Name: "powder", Delta: 1 }] && session.Hud.ItemText.Count(c => c == '+') == 1,
            "Expected a single pickup notice.");
        world.PlayerScene = services.Home!.Room.Scene;
        Talk("Lara");
        Require(quests.ItemMessages is [_, { Delta: -1 }, { Delta: 1000 }] &&
            session.Hud.ItemText.Contains("+1000", StringComparison.Ordinal) && !session.Hud.ItemText.Contains('-'),
            "Missing payment notice, or a notice for the powder handed in.");
        Require(diary.Entries.Select(e => e.Id).SequenceEqual([30, 2, 31, 32, 33, 34, 37, 681, 49, 43, 44, 41, 619, 620, 621, 622, 45, 47]) &&
            diary.SelectedSection == 2 && diary.Entries.Select(e => e.QuestId).Distinct().SequenceEqual([30, 2, 37, 43]),
            "Unexpected final diary.");
        var player = (RoomPlayer)session.GetViewport().GetCamera3D().GetParent();
        Require(_mapsShown > 0 && quests.MapView != null, "No dialogue showed the map.");
        GD.Print($"dialogue_maps={_mapsShown}");
        session.ToggleJournal(Key.J);
        Require(player.ProcessMode == Node.ProcessModeEnum.Disabled, "Journal did not freeze movement.");
        // It opens on the section the last entry selected; each tab lists its own entries and no others.
        Require(journal.Visible && !journal.IsMap && diary.SelectedSection == 2, "The diary did not open.");
        foreach (int section in new[] { 0, 1, 2 })
        {
            journal.ShowSection(section);
            Require(diary.SelectedSection == section && diary.Entries.All(e => !string.IsNullOrWhiteSpace(e.Text) &&
                journal.Contents.Contains(e.Text, StringComparison.Ordinal) == (e.Section == section)), $"Wrong diary text in section {section}.");
        }
        session.ToggleJournal(Key.L);
        ScriptMessage letter = quests.Host.Messages[0];
        Require(journal.Visible && journal.IsLetters && !journal.IsMap && letter.FirstText != null && letter.SecondText != null &&
            journal.Contents.Contains(letter.FirstText, StringComparison.Ordinal) &&
            journal.Contents.Contains(letter.SecondText, StringComparison.Ordinal) && journal.LetterDay == 1,
            "Missing letter title or text, or the wrong day's tab.");
        journal.ShowDay(2);
        Require(journal.LetterDay == 2 && journal.Contents.Trim().Length == 0, "Day 2 shows letters on day 1.");
        journal.ShowDay(1);
        GD.Print($"journal letters={quests.Host.Messages.Count} first_chars={letter.SecondText?.Length}");
        session.ToggleJournal(Key.L);
        Require(!journal.Visible, "L did not close the letters.");
        // As in a game where nobody showed the map yet.
        quests.MapView = null;
        session.ToggleJournal(Key.M);
        MapMarkLocation[] marks = [.. quests.LocateMarks()];
        TownMapView map = journal.TownMap!;
        Require(journal.Visible && journal.IsMap && map.Map is { Width: 2048, Height: 2048, Picture: "city.tex", Districts.Count: 16 } && marks.Length == 10 &&
            map.MarkCount == 10 && marks.All(m => m.Position != null && !string.IsNullOrWhiteSpace(m.Text)), "Missing map, mark or mark text.");
        GD.Print($"journal entries={diary.Entries.Count} section={diary.SelectedSection} marks={marks.Length} kinds={string.Join(',', marks.Select(m => m.Mark.Kind))}");
        // The view covers the window at every scale, and each mark tells its text, with its hour, only under the cursor.
        Require(Math.Abs(map.ViewScale - map.MinScale) < 1e-4 && map.TipText.Length == 0 && Covers(map), "The map must open at its whole width.");
        foreach (float factor in new[] { TownMapView.ButtonStep, 100, 0.001f, 1.5f })
        {
            map.ZoomBy(factor, new Vector2(900, 500));
            map.Pan(new Vector2(4000, -4000));
            Require(Covers(map) && map.ViewScale >= map.MinScale && map.ViewScale <= TownMapView.MaxScale, "The map left a gap.");
        }
        foreach (MapMarkLocation shown in marks)
        {
            Vector2 spot = map.ToMap(shown.Position!.Value.X, shown.Position.Value.Z);
            map.Pan(map.Size / 2 - map.ToView(spot));
            map.Point(map.ToView(spot) + new Vector2(20, 0));
            Require(map.TipText.Contains(shown.Text!, StringComparison.Ordinal) && map.TipText.Contains(':', StringComparison.Ordinal), $"No text over the mark {shown.Mark.Name}.");
        }
        // The Stillwater is place 5. Indoors the player is at the house's own point; Eva's is on it.
        var home = map.Map.Places.Single(place => place.Id == 5);
        Require(map.PlayerSpot is { } inside && new Rect2(home.Left, home.Top, home.Right - home.Left, home.Bottom - home.Top).Grow(12).HasPoint(inside),
            $"The player is not at Eva's house: {map.PlayerSpot} {home}.");
        // The disease shows only with the map of the day.
        Require(!map.ShowsDisease, "The disease shows without its map.");
        world.SetVariable("RMap1", 1);
        world.SetVariable("Region3State", 1);
        Require(map.ShowsDisease && map.DistrictColor(3) != null && map.DistrictColor(4) == null, "The bought map does not show the disease.");
        world.SetVariable("RMap1", 0);
        world.SetVariable("Region3State", 0);
        journal.ShowDrawing(true);
        Require(journal.DrawingShown, "The sign does not show the drawing.");
        journal.ShowDrawing(false);
        // Playtest map teleport works only in the town: indoors a click says so and moves nothing.
        var indoors = player.Position;
        map.Pick(map.Size / 2);
        Require(journal.Visible && player.Position == indoors && session.Hud.UpdateText.Contains("solo en el pueblo", StringComparison.Ordinal),
            "Map click indoors must not teleport.");
        float left = map.ViewScale;
        session.ToggleJournal(Key.M);
        session.ToggleJournal(Key.M);
        Require(Math.Abs(map.ViewScale - left) < 1e-4, "The map forgot how it was left.");
        session.ToggleJournal(Key.Escape);
        Require(!journal.Visible && player.ProcessMode == Node.ProcessModeEnum.Inherit, "Map did not release the player.");
        quests.Host.Advance(TimeSpan.FromHours(24) - quests.Host.Clock.Elapsed);
        session.Refresh();
        Require(world.Marks.Count == 0 && diary.Entries is [{ Id: 30 }], "Unexpected journal at midnight.");
        GD.Print("Journal check passed.");

        static bool Covers(TownMapView map) =>
            map.ToView(Vector2.Zero) is { X: <= 0.01f, Y: <= 0.01f } start && map.ToView(new Vector2(map.Map.Width, map.Map.Height)) is var end &&
            start.IsFinite() && end.X >= map.Size.X - 0.01f && end.Y >= map.Size.Y - 0.01f;

        void Talk(string name, int first = 0)
        {
            SceneObject npc = SceneObjectReader.ReadCharacter(actors, "NPC_" + name, $"NPC_Danko_{name}.xml");
            ObjectRoom home = services.Home!.Room;
            var room = new ObjectRoom(home.Scene, new SceneObjects(null, [npc]), home.Points, services.Log,
                world, quests.Host.Strings, () => quests.OutdoorPoints);
            ObjectNatives speaker = room.Objects.Single();
            ObjectScript script = Imported.Objects[npc.Script!](quests.Host, speaker);
            speaker.Script = script;
            script.Entry();
            if (name == "Viktor") room.EnterActorTrigger("icot_viktor_NPC_Trigger", npc.Name, ObjectRoom.PlayerHandle);
            script.Use!(ObjectRoom.PlayerHandle);
            Reply(room.Dialogue, first);
        }

        void TalkActor(string name)
        {
            QuestActor speaker = quests.Find(name)!;
            quests.PlayerPosition = speaker.Position + System.Numerics.Vector3.UnitZ * 150;
            if (name == "pers_patrool") quests.Advance(8);
            Require(quests.Use(speaker.Handle, world.FindActor("player")), "Quest speaker unavailable.");
            Reply(quests.Dialogue, 0);
        }

        void Reply(Dialogue dialogue, int first)
        {
            for (int i = 0; i < 100 && dialogue.IsOpen; i++) dialogue.Choose(i == 0 ? first : 0);
            Require(dialogue.HasEnded, "Conversation did not end.");
            session.Refresh();
            // A dialogue that shows the map opens it; the check goes on without it.
            if (session.Journal!.Visible)
            {
                Require(session.Journal.IsMap, "A dialogue opened the wrong page.");
                _mapsShown++;
                session.ToggleJournal(Key.M);
            }
        }
    }
}
#endif
