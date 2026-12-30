#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-47b (<c>ending-check</c>): the texts of the mornings, the narrator at midnight for a day done, and the end of the game for
/// a day whose main quest was not, all through the world's own script and clock.</summary>
internal static class EndingCheck
{
    internal static void Run(RoomView view, RoomScriptServices services, PlayerSession session, bool failed)
    {
        WorldStart world = services.World ?? throw new InvalidOperationException("The check needs the world.");
        GameClock clock = services.Host.Clock;
        session.ShowMorning();
        Require(session.Day.Text.StartsWith("Day One", StringComparison.Ordinal), $"The first morning must show its title, got \"{session.Day.Text}\".");
        Pass(DayWindow.TitleSeconds + 0.1);
        Require(session.Day.Text.Length == 0, "The title must go.");

        if (failed)
        {
            Fail();
            return;
        }
        // The main quest done: the narrator at midnight, then the losses and the title at seven.
        world.Call("SetVariable", ["d1q01", 1000]);
        Skip(new TimeSpan(1, 0, 1, 0));
        Require(!world.IsGameOver && !session.IsOver && session.Day.Voice == "volonteers_alive.ogg" && session.Day.Text.Length > 0,
            $"The narrator must speak at midnight: \"{session.Day.Text}\" {session.Day.Voice}.");
        session.Day.Clear();
        Skip(new TimeSpan(1, 7, 1, 0));
        string losses = session.Day.Text;
        GD.Print($"morning={System.Text.Json.JsonSerializer.Serialize(losses)}");
        Require(losses.Contains("second day", StringComparison.Ordinal) && !losses.Contains('%') && world.Variables.GetValueOrDefault("ps_dead_count2") is int and >= 10 and < 20,
            "The second morning must count the losses.");
        Pass(DayWindow.LossesSeconds + 0.1);
        Require(session.Day.Text.StartsWith("Day Two", StringComparison.Ordinal), "The title must follow the losses.");

        GD.Print("Ending check passed.");

        // The first day's main quest left undone ends the game at midnight (R8278 of world_danko): the masks, the picture, then the menu.
        void Fail()
        {
            Require(!Equals(world.Variables.GetValueOrDefault("d1q01"), 1000), "Unexpected quest state.");
            Skip(new TimeSpan(1, 0, 1, 0));
            Require(world.IsGameOver && session.Ending.IsFailure && !session.Death.Visible && session.Day.Text.Length == 0, "A failed day must end the game.");
            // ENG-55: the longer scene of the masks, five cuts, then the picture.
            var cuts = new List<int>();
            for (double each = 0; each < DeathScene.Failure.Seconds - 0.3; each += 0.2)
            {
                session.Tick(0.2, sneak: false);
                if (session.Ending.Masks is { CurrentCut: >= 0 } masks && !cuts.Contains(masks.CurrentCut)) cuts.Add(masks.CurrentCut);
            }
            Require(cuts.SequenceEqual([0, 1, 2, 3, 4]) && session.Ending.Masks != null, $"The scene of the failed day must show its five cuts, not {string.Join(',', cuts)}.");
            session.Tick(0.5, sneak: false);
            Require(session.Ending.Masks == null && session.Ending.IsFailure && !session.Death.Visible, "The picture must follow the scene of the masks.");
            Require(!session.Ending.Leave(), "The picture must stay a moment.");
            session.Tick(1.1, sneak: false);
            Require(session.Ending.Leave() && session.Death.Visible && !session.Ending.IsPlaying, "The menu must follow the picture.");
            session.Refresh();
            Require(session.Death.Visible && !session.Ending.IsPlaying && view.SaveRefusal() != null, "The game must end once and refuse a save.");
            GD.Print("Ending check passed: failed day.");
        }

        void Skip(TimeSpan to)
        {
            view.AdvanceFrame((to - clock.Elapsed).TotalMinutes / GameClock.GameMinutesPerRealSecond);
            session.Refresh();
        }

        void Pass(double seconds)
        {
            for (double left = seconds; left > 0; left -= 0.1) session.Tick(0.1, sneak: false);
        }
    }
}
#endif
