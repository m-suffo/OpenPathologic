#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ui-windows-check (ENG-43e, ENG-43o): a script's <c>ShowWindow "people.xml"</c> opens the people list, key C's toggle
/// opens the character sheet with the player's stats, money, name, photo, reputation and armour, its people button swaps to the
/// list, and closing releases the player. The list is empty at the start of day 1 (every <c>vol_</c> flag is 0); after the
/// day-1 talks with Eva, Georg and Maria (who leaves <c>resque_list=1</c>) it shows Maria's seven people. Needs the local world
/// import; the session runs on injected frame time.</summary>
internal static class UiWindowsCheck
{
    // Dankovsky's list, in the order of the list builder of ui_people_text.bin.
    private const int ExpectedPeople = 7;

    internal static void Run(RoomScriptServices services, PlayerSession session)
    {
        ObjectRoom room = services.Home?.Room ?? throw new InvalidOperationException("The check needs the home room.");
        ObjectNatives caller = room.Objects[0];
        var player = (RoomPlayer)session.GetViewport().GetCamera3D().GetParent();
        CheckFont(session);
        session.Tick(1.0 / 60, sneak: false);

        // ShowWindow from a script: the request reaches the session after the use, once, and opens the list.
        Require(!session.People.Visible && !session.HasOpenWindow, "No window may be open at the start.");
        caller.Call("ShowWindow", ["people.xml", false]);
        Require(room.WindowRequests is ["people.xml"], "The room did not record the window request.");
        session.AfterUse(room);
        Require(session.People.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled &&
            Input.MouseMode == Input.MouseModeEnum.Visible, "ShowWindow people.xml did not open the list.");
        session.AfterUse(room);
        PeopleWindow people = session.People;
        Require(PeopleList.Branch(room.Variables) == 0 && room.Variables.Count(v => v.Key.StartsWith("vol_", StringComparison.Ordinal)) > 20,
            "The world start did not set the volunteer variables.");
        Require(people.Names.Count == 0 && people.Headings.Count == 0, "At the start of day 1 nobody is known yet.");
        people.Close();
        Require(!session.People.Visible && player.ProcessMode == Node.ProcessModeEnum.Inherit, "Closing the list did not release the player.");
        session.AfterUse(room);
        Require(!session.People.Visible, "A request must open its window only once.");

        // The list's own key (ENG-80).
        session.TogglePeople();
        Require(people.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled && session.HasOpenWindow, "The key did not open the list.");
        session.TogglePeople();
        Require(!people.Visible && player.ProcessMode == Node.ProcessModeEnum.Inherit, "The key did not close the list.");

        // Character sheet: stats and money as the HUD has them; name, photo, reputation and armour from the data.
        session.ToggleCharacter();
        CharacterWindow sheet = session.Character;
        Require(sheet.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled, "Key C did not open the character sheet.");
        float[] bars = [.. sheet.BarWidths];
        Require(bars.Length == 5 && bars.All(width => width >= 0) && bars.Any(width => width > 0), "Unexpected stat bars.");
        Require(sheet.TimeText.Contains(" : ", StringComparison.Ordinal) && sheet.StatLabel("clothes_text").Length > 0 &&
            sheet.StatLabel("health_text").Length > 0, "Missing time, clothes title or stat label.");
        Require(sheet.NameText == "Daniil Dankovsky" && sheet.PhotoName == "ui/stat_Danko.png" && sheet.HasPhoto,
            $"Unexpected name or photo: \"{sheet.NameText}\" {sheet.PhotoName} {sheet.HasPhoto}.");
        double reputation = session.State.Reputation;
        double armor = session.State.PhysicalArmor;
        Require(sheet.StatLabel("reputation_text") == "Reputation" && sheet.StatLabel("armor_phys_text").Length > 0 &&
            sheet.StatLabel("armor_bullet_text").Length > 0 && sheet.StatLabel("armor_fire_text").Length > 0 &&
            sheet.StatLabel("armor_disease_text").Length > 0, "Missing reputation or armour label.");
        // The bar form is 204 design units wide, or 408 with the interface mod (ENG-180); the state decides how much of it is filled.
        float full = (float)(sheet.BarWidth("reputation") / reputation);
        Require((Math.Abs(full - 408) < 1 || Math.Abs(full - 204) < 1) && Math.Abs(sheet.BarWidth("reputation") - reputation * full) < 1 && Math.Abs(sheet.BarWidth("armor_phys") - armor / 100 * full) < 1 &&
            sheet.BarWidth("armor_fire") == 0,
            $"The reputation or armour bar does not match the player state: rep={reputation} bar={sheet.BarWidth("reputation")} armor={armor} bar={sheet.BarWidth("armor_phys")}.");
        GD.Print($"ui_windows character bars={string.Join(',', bars.Select(b => b.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))} " +
            $"time=\"{sheet.TimeText}\" name=\"{sheet.NameText}\" photo={sheet.PhotoName} reputation={reputation:0.##} armor={armor:0.##} " +
            $"reputation_bar={sheet.BarWidth("reputation"):0} armor_bar={sheet.BarWidth("armor_phys"):0}");
        // The reputation bar follows the state while the sheet is open.
        session.State.Reputation = 0.5;
        sheet.Refresh();
        Require(Math.Abs(sheet.BarWidth("reputation") - full / 2) < 1, "The reputation bar did not follow the state.");
        session.State.Reputation = reputation;
        // ENG-43t (provisional rule): wearing the glove adds the fixed armor* constants of its OnSelect script to the bars.
        ClothesArmor? glove = session.Inventory.Catalog.Find("glove")?.Armor;
        Require(glove is { General: > 0, Disease: > 0 }, "The glove carries no armour constants from the data.");
        bool carried = session.Inventory.Count("glove") > 0;
        Require((carried || session.Inventory.Add("glove", 1)) && session.Gear.ToggleEquipped(session.Inventory, "glove"), "The glove could not be worn.");
        sheet.Refresh();
        Require(Math.Abs(sheet.BarWidth("armor_phys") - (armor + glove!.General + glove.Physical) / 100 * full) < 1 &&
            Math.Abs(sheet.BarWidth("armor_disease") - glove.Disease / 100.0 * full) < 1 && sheet.BarWidth("armor_fire") == 0 &&
            sheet.BarWidth("armor_phys") > armor / 100 * full, "Wearing the glove did not raise the armour bars.");
        GD.Print($"ui_windows glove_armor phys_bar={sheet.BarWidth("armor_phys"):0} disease_bar={sheet.BarWidth("armor_disease"):0}");
        session.Gear.ToggleEquipped(session.Inventory, "glove");
        if (!carried) session.Inventory.Remove("glove", 1);
        sheet.Refresh();
        Require(Math.Abs(sheet.BarWidth("armor_phys") - armor / 100 * full) < 1 && sheet.BarWidth("armor_disease") == 0, "Taking the glove off must restore the bars.");
        sheet.PressPeople();
        Require(session.People.Visible && !sheet.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled,
            "The people button did not swap to the list.");
        session.People.Close();
        Require(player.ProcessMode == Node.ProcessModeEnum.Inherit && !session.HasOpenWindow, "Closing did not release the player.");
        session.ToggleCharacter();
        session.ToggleCharacter();
        Require(!sheet.Visible && player.ProcessMode == Node.ProcessModeEnum.Inherit, "The key did not close the character sheet.");

        // After Maria hands over her list on day 1 the list shows the people she names, with names from main.dat and portraits.
        QuestWorld quests = services.World!.Quests!;
        using (var actors = VfsArchive.Open(Path.Combine(session.DataDirectory, "Actors.vfs"), useCp1251: true))
        {
            Talk(actors, "Eva");
            Talk(actors, "Georg");
            Talk(actors, "Maria");
        }
        Require(room.Variables.GetValueOrDefault("resque_list") is 1, "Maria did not leave resque_list.");
        var ui = new PlayerArt(session.DataDirectory);
        session.OpenPeople();
        Require(people.Visible && people.Headings.SequenceEqual([ui.Strings[PeopleList.HeadingTextId]]) && people.Names.Count == ExpectedPeople &&
            people.Names.All(name => name.Length > 0), $"Unexpected list after Maria: {people.Contents.Replace('\n', '|')}.");
        GD.Print($"ui_windows people count={people.Names.Count} names={people.Contents.Replace('\n', '|')} headings={people.Headings.Count}");
        people.Close();

        // A volunteer of the day (flag 2) goes to the first group, under its own heading; cleared flags drop people.
        room.SetVariable("vol_6", 2 | 4);
        session.OpenPeople();
        Require(people.Headings.SequenceEqual([ui.Strings[PeopleList.HeadingTextId], ui.Strings[PeopleList.VolunteersTextId]]) && people.Names.Count == ExpectedPeople, "A volunteer of the day must add the first group and its text.");
        people.Close();
        room.SetVariable("vol_6", 0);
        room.SetVariable("vol_26", 0);
        session.OpenPeople();
        Require(people.Names.Count == ExpectedPeople - 2, "Clearing the flags must drop the people.");
        people.Close();

        // ENG-43q: the real microscope of Eva's house (icot_eva_microscope, microscope.bin) opens its window through its use handler.
        // Without samples the empty view shows; with the player's blood and a quest sample the slots list them and picking one
        // shows its video and sets microscope_<item>.
        Require(!session.HasOpenWindow, "No window may be open before the microscope.");
        int requests = room.WindowRequests.Count;
        Require(services.Use("icot_eva_microscope", Vector3.Zero) && room.WindowRequests.Count == requests + 1 &&
            room.WindowRequests[^1] == "microscope.xml", "Using the microscope did not request its window.");
        session.AfterUse(room);
        MicroscopeWindow scope = session.Scope;
        Require(scope.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled && scope.HasOcular && scope.Samples.Count == 0 &&
            scope.VideoName == Microscope.EmptyVideo && !scope.Pick(0), "The microscope did not open empty.");
        scope.Close();
        Require(!scope.Visible && player.ProcessMode == Node.ProcessModeEnum.Inherit, "Closing the microscope did not release the player.");
        session.AfterUse(room);
        Require(!scope.Visible, "A request must open the microscope only once.");
        Require(session.Inventory.Add("blood", 2) && session.Inventory.Add("d6q01_lara_blood", 1) && session.Inventory.Add("d5q01_heart", 1),
            "The sample items are missing from items.xml.");
        Require(services.Use("icot_eva_microscope", Vector3.Zero), "The microscope could not be used again.");
        session.AfterUse(room);
        Require(scope.Visible && scope.Samples.Select(sample => sample.Item).SequenceEqual(["blood", "d6q01_lara_blood", "d5q01_heart"]),
            $"Unexpected samples: {string.Join(',', scope.Samples.Select(sample => sample.Item))}.");
        Require(!room.Variables.ContainsKey("microscope_blood"), "The variable must stay unset until the sample is looked at.");
        Require(scope.Pick(0) && scope.VideoName == "ui_blood.wmv" && room.Variables.GetValueOrDefault("microscope_blood") is 1,
            "Picking the blood did not show its video and set its variable.");
        Require(scope.Pick(1) && scope.VideoName == "ui_blood.wmv" && room.Variables.GetValueOrDefault("microscope_d6q01_lara_blood") is 1,
            "Picking the quest sample failed.");
        Require(scope.Pick(2) && scope.VideoName == "ui_diseased_alive_blood.wmv" && room.Variables.GetValueOrDefault("microscope_d5q01_heart") is 1 &&
            !scope.Pick(3), "Picking the heart did not show video 3.");
        GD.Print($"ui_windows microscope samples={string.Join('|', scope.Samples.Select(sample => $"{sample.Item}:{sample.Number}:{sample.Video}"))} " +
            $"video={scope.VideoName} text=\"{scope.VideoText.Replace('\n', ' ')}\"");
        scope.Close();
        session.Inventory.Remove("blood", 2);
        session.Inventory.Remove("d6q01_lara_blood", 1);
        session.Inventory.Remove("d5q01_heart", 1);
        InventoryBagCheck.Run(session);
        GD.Print("UI windows check passed.");

        void Talk(VfsArchive actors, string name)
        {
            SceneObject npc = SceneObjectReader.ReadCharacter(actors, "NPC_" + name, $"NPC_Danko_{name}.xml");
            ObjectRoom home = services.Home!.Room;
            var speakerRoom = new ObjectRoom(home.Scene, new SceneObjects(null, [npc]), home.Points, services.Log,
                quests.World, quests.Host.Strings, () => quests.OutdoorPoints);
            ObjectNatives speaker = speakerRoom.Objects.Single();
            ObjectScript script = Imported.Objects[npc.Script!](quests.Host, speaker);
            speaker.Script = script;
            script.Entry();
            script.Use!(ObjectRoom.PlayerHandle);
            Dialogue dialogue = speakerRoom.Dialogue;
            for (int i = 0; i < 100 && dialogue.IsOpen; i++) dialogue.Choose(0);
            Require(dialogue.HasEnded, "Conversation did not end.");
            session.Refresh();
            // The map some of them show is closed as the player would.
            if (session.Journal!.Visible) session.ToggleJournal(Key.M);
        }
    }

    // ENG-39: the original's letters are the default font, cover every text of the windows, and keep the measures of their file.
    private static void CheckFont(PlayerSession session)
    {
        Require(PlayerArt.HasCursor, "The original's cursor is not in use.");
        FontFile font = OriginalFont.Current ?? throw new InvalidOperationException("The original font was not loaded.");
        Require(ThemeDB.GetDefaultTheme().DefaultFont == font, "The original font is not the default one.");
        char[] missing = [.. new PlayerArt(session.DataDirectory).Strings.Values.SelectMany(text => text).Where(c => c >= ' ' && !font.HasChar(c)).Distinct()];
        Require(missing.Length == 0, $"The font lacks {string.Join(' ', missing.Select(c => $"{(int)c:x4}"))}.");
        Require(font.GetHeight(22) == 40 && font.GetHeight(20) == 37, "A line does not have the height of the file.");
        float pair = font.GetStringSize("AV", HorizontalAlignment.Left, -1, 20).X;
        float alone = font.GetStringSize("A", HorizontalAlignment.Left, -1, 20).X + font.GetStringSize("V", HorizontalAlignment.Left, -1, 20).X;
        Require(pair < alone, "The letters do not close up.");
        GD.Print($"original_font size20={font.GetHeight(20)} av={pair}/{alone}");
    }
}
#endif
