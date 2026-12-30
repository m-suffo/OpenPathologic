using Godot;
using static OpenPathologic.Godot.FilmStage;

namespace OpenPathologic.Godot;

// The figures of the introduction: where they are, the poses and what they do in each shot. A model numbers its bones its own way. The
// numbers come from fitting the joints and the features of the faces to where the frames of the video show them.
internal sealed partial class IntroScene
{
    private readonly Dictionary<string, Quaternion[]> _poses = [];
    private readonly Dictionary<string, Grip> _grips = [];

    private static Eye Head(double time, float up, float left, float tilt = 0, float right = 0, float rise = 0, float ahead = 0) =>
        new(time, new Vector3(right, rise, -ahead), new Vector3(up, left, tilt));

    private static Eye Stand(double time, Vector3 at, float yaw) => new(time, at, new Vector3(0, yaw, 0));

    // What a face does at a time: where the eyes look from the head, how closed the lids are, how strong its mood and how
    // open the mouth. The resting lips of every head are a little apart. -1 presses them together and pulls the corners down.
    private static Eye Look(double time, float up, float left, float lids = 0.12f, float mood = 0, float lips = -0.4f) => new(time, new Vector3(lids, mood, lips), new Vector3(up, left, 0));

    // The units of the library that stay as they are, and one mood that comes and goes with the looks.
    private static void Face(FilmFigure figure, double seconds, Eye[] looks, (string Unit, float Strength)[] always, string? mood = null)
    {
        (Vector3 face, Vector3 look) = Between(looks, seconds);
        figure.Look(mood == null ? always : [.. always, (mood, face.Y)], face.X, face.Z, new Vector2(look.Y, look.X));
    }

    private const string Corners = "(base)_LipCorners_Up&Down", Width = "(base)_Lip_Width", UpperLip = "(base)_LipUpper_Up&Down", LowerLip = "(base)_LipLowerCenter_Up&Down", Brows = "(base)_Brows_Up&Down";

    // A closed eye raises the lower lid and also shuts the upper one, which this much keeps up.
    private const float LidsHeld = 0.65f;

    // What each face of the video keeps all the time, against the resting head.
    private static readonly (string, float)[] ViktorFace = [(Width, 0.1f), (Corners, -0.12f), ("(base)_Eye_R_Closed", 0.25f), ("(base)_Eye_L_Closed", 0.25f), ("(base)_Blink", LidsHeld)], AlexandrFace = [(Width, 0.1f), (Corners, -0.12f), (Brows, -0.45f)], VladFace = [("(base)_Eye_R_Closed", 0.25f), ("(base)_Eye_L_Closed", 0.25f), ("(base)_Blink", LidsHeld), (Width, 0.12f), (Corners, -0.15f), ("(base)_LipCorner_L_Up&Down", -0.25f), (LowerLip, 0.4f), (Brows, -0.1f), ("(base)_Mouth_Open", -0.6f)],
        MariaFace = [(Width, -0.15f)], GeorgFace = [(Corners, 0.3f), (Brows, 0.25f)], BachelorFace = [(Width, 0.15f), (Corners, 0.1f)], EvaFace = [(Width, 0.2f), (UpperLip, 0.05f)];

    // Slow at both ends.
    private static float Ease(double seconds, double from, double length) => Mathf.SmoothStep(0, 1, (float)Part(seconds, from, length));

    // Goes from pose to pose and turns the head, each on its own times, and waits before the first and after the last. It slows down
    // at each pose, unless they are the frames of one quick movement.
    private void Play(FilmFigure figure, double seconds, (double Time, string Pose)[] poses, Eye[] head, bool isQuick = false)
    {
        int next = Array.FindIndex(poses, each => each.Time > seconds);
        (double from, string pose) = poses[next < 0 ? ^1 : Math.Max(next - 1, 0)];
        (double to, string following) = next < 0 ? (from, pose) : poses[Math.Max(next, 1)];
        (Vector3 shift, Vector3 turn) = Held(head, seconds);
        float part = to <= from ? 0 : isQuick ? (float)Part(seconds, from, to - from) : Ease(seconds, from, to - from);
        figure.Show(_poses[pose], _poses[following], part, turn, shift);
        if (!_grips.TryGetValue(pose, out Grip? grip)) return;
        figure.Hold(0, grip, _grips[following], part);
        figure.Hold(1, OnTheArm, OnTheArm, 0);
    }

    private static (Vector3 At, Vector3 Turn) Held(Eye[] path, double seconds) => At(path, Math.Clamp(seconds, path[0].Time, path[^1].Time));

    // From one look to the next and no further: a smooth way through a blink opens the lids too wide before and after it.
    private static (Vector3 At, Vector3 Turn) Between(Eye[] looks, double seconds)
    {
        int next = 1;
        while (next < looks.Length - 1 && looks[next].Time < seconds) next++;
        Eye from = looks[next - 1], to = looks[next];
        float part = Mathf.SmoothStep(0, 1, (float)((seconds - from.Time) / (to.Time - from.Time)));
        return (from.At.Lerp(to.At, part), from.Turn.Lerp(to.Turn, part));
    }

    private static readonly (int Knuckle, int Joint, int Tip)[] BachelorFingers = [(20, 24, 25), (21, 22, 23), (26, 27, 28)];

    // Ours: his fringe hangs up to 17 mm in front of the forehead, and from the side the sky shows between them. In the video it lies on
    // the skin and comes lower. Carry it back and down, less toward the crown and the ears, and in at his left temple.
    private static Vector3 Fringe(Vector3 point)
    {
        float part = Mathf.SmoothStep(0.02f, -0.05f, point.Z) * (1 - Mathf.SmoothStep(1.64f, 1.7f, point.Y));
        float side = Mathf.SmoothStep(0.02f, 0.055f, Mathf.Abs(point.X));
        return point + new Vector3(point.X < 0 ? 0.004f * side : 0, point.X < 0 ? Mathf.Lerp(-0.006f, -0.012f, side) : -0.006f, Mathf.Lerp(0.009f, 0.003f, side)) * part;
    }

    // Ours: her hair goes through the choker and into the chest when she bends. In the video it ends above them.
    private static Vector3 Strands(Vector3 point) => point.Y < 1.475f ? point with { Y = 1.475f + (point.Y - 1.475f) * 0.6f } : point;

    private void PoseBachelor()
    {
        _poses["bachelor"] = _bachelor.Make(rig =>
        {
            Aim(rig, 14, 18, new(0.24f, -1, 0.02f));
            Aim(rig, 18, 29, new(0.14f, -1, -0.12f));
            Aim(rig, 11, 15, new(-0.27f, -1, 0.02f));
            Aim(rig, 15, 19, new(-0.17f, -1, -0.15f));
        });
        foreach ((string name, Vector3 upper, Vector3 lower) in new (string, Vector3, Vector3)[]
        {
            ("at the door", new(-0.25f, -0.7f, -0.7f), new(0, 0.82f, -0.57f)),
            ("about to knock", new(-0.21f, -0.19f, -0.6f), new(0, 0.85f, 0.04f)),
            ("knock", new(-0.21f, -0.19f, -0.6f), new(0, 0.85f, -0.26f))
        })
            _poses[name] = _bachelor.Make(rig =>
            {
                Turn(rig, 6, new Vector3(-2, 0, 3));
                Aim(rig, 14, 18, new(0.2f, -0.96f, 0.26f));
                Aim(rig, 11, 15, upper);
                Aim(rig, 15, 19, lower);
                // A closed hand, its back to the camera.
                Aim(rig, 19, 21, lower);
                foreach ((int knuckle, int joint, int tip) in BachelorFingers)
                {
                    Aim(rig, knuckle, joint, new(0, -0.1f, -1));
                    Aim(rig, joint, tip, new(0, -1, 0.3f));
                }
                // Our thumb is a bare one, and lies across the fingers.
                if (!_bachelor.IsOurs) return;
                Aim(rig, 26, 27, new(0.35f, 0.35f, -0.85f));
                Aim(rig, 27, 28, new(-0.6f, -0.1f, -0.8f));
            });
    }

    // The camera walks with him: the steps swing the arms, the legs and the shoulders. One hand is behind at a time of each shot.
    private void Walk(double seconds, double behind, Vector3 at, float yaw)
    {
        const double stride = 2.1;
        float phase = (float)((seconds - behind) / stride * Math.Tau), swing = MathF.Cos(phase);
        Quaternion[] pose = _bachelor.Make(rig =>
        {
            // Short steps: the coat stretches between the legs, and the camera does not show the feet.
            Turn(rig, 1, Vector3.Right, -7 * swing);
            Turn(rig, 7, Vector3.Right, 7 * swing);
            Turn(rig, 3, Vector3.Right, -4 - 4 * MathF.Sin(phase));
            Turn(rig, 12, Vector3.Right, -4 + 4 * MathF.Sin(phase));
            Turn(rig, 2, new Vector3(-12, 5 - 5 * swing, 4));
            Aim(rig, 14, 18, new(0.2f, -1, 0.08f - 0.15f * swing));
            Aim(rig, 18, 29, new(0.27f, -0.85f, 0.23f - 0.1f * swing));
            Aim(rig, 11, 15, new(-0.34f, -1, 0.15f + 0.32f * swing));
            Aim(rig, 15, 19, new(-0.15f, -1, 0.4f * swing));
        });
        _bachelor.Root.Position = at + Vector3.Up * 0.025f * MathF.Cos(2 * phase);
        _bachelor.Root.RotationDegrees = new Vector3(0, yaw, 0);
        _bachelor.Show(pose, new Vector3(12, -5, 0));
    }

    private void PoseViktor()
    {
        _speaker.SoftPasses = 2;
        _poses["asleep"] = _speaker.Make(rig =>
        {
            // He lies higher than he sits: the thighs stay under the table.
            Legs(rig, -0.6f);
            Lean(rig, new(-31, 2, -11), new(-35, -27, 6));
            Aim(rig, 13, 14, new(0.53f, -0.28f, -0.69f));
            Aim(rig, 14, 15, new(-0.72f, -0.05f, -0.76f));
            Aim(rig, 23, 24, new(0.12f, -0.13f, -0.41f));
            Aim(rig, 24, 25, new(0.54f, 0.02f, 0.4f));
        });
        _poses["lying"] = _speaker.Make(rig =>
        {
            Legs(rig, -0.6f);
            Lean(rig, new(-24, 11, -2), new(-47, -29, -14));
            // The arms lie on the table from the elbows on, and the shoulders stay above it.
            Aim(rig, 13, 14, new(0.184f, -0.088f, -0.186f));
            Aim(rig, 14, 15, new(-0.2f, -0.015f, -0.137f));
            Aim(rig, 23, 24, new(0.08f, -0.058f, -0.217f));
            Aim(rig, 24, 25, new(0.17f, -0.01f, 0.17f));
            Hand(rig, 25, (26, 27), new(0.7f, -0.05f, 0.7f), new(0.9f, 0, -0.4f));
            Hand(rig, 15, (16, 17), new(-0.92f, -0.05f, -0.4f), new(0.4f, -0.22f, -0.92f));
            Curl(rig, [(16, 19, 21), (17, 18, 20)], new(-12, -20, -18));
            Aim(rig, 32, 33, new(-0.92f, -0.2f, -0.35f));
            Aim(rig, 33, 34, new(-0.92f, -0.2f, -0.35f));
        });
        Sitting("lifting", new(-17, 1, -12), new(-15, -9, -2), new(0.51f, -0.23f, -0.58f), new(-0.75f, -0.02f, -0.75f), new(-0.2f, -0.06f, -0.45f), new(0.8f, -0.02f, 0.1f));
        Sitting("rising", new(-14, -3, 0), new(-12, -7, 6), new(0.43f, -0.36f, -0.57f), new(-0.71f, -0.02f, -0.7f), new(-0.42f, -0.22f, -0.42f), new(0.86f, -0.03f, -0.16f));
        Sitting("awake", new(4, -3, 2), new(12, -3, 5), new(0.45f, -0.34f, -0.56f), new(-0.67f, -0.02f, -0.8f), new(-0.41f, -0.36f, -0.43f), new(0.82f, -0.02f, -0.39f));
        Sitting("to his right", new(-18, -13, 7), new(3, -16, 4), new(0.43f, -0.17f, -0.64f), new(-0.72f, -0.02f, -0.59f), new(-0.53f, -0.26f, -0.24f), new(0.87f, -0.04f, -0.21f));
        Sitting("ahead", new(-20, -13, 6), new(-1, -14, 4), new(0.43f, -0.19f, -0.63f), new(-0.75f, -0.03f, -0.58f), new(-0.54f, -0.26f, -0.24f), new(0.88f, -0.04f, -0.2f));
        Sitting("to his left", new(-23, -7, 4), new(-10, -10, 4), new(0.49f, -0.23f, -0.54f), new(-0.73f, -0.05f, -0.58f), new(-0.46f, -0.22f, -0.19f), new(0.88f, -0.05f, -0.19f));
        Sitting("leaning", new(-25, -2, 3), new(-14, -4, 3), new(0.52f, -0.25f, -0.5f), new(-0.78f, -0.04f, -0.55f), new(-0.38f, -0.19f, -0.26f), new(0.88f, -0.06f, -0.21f));

        // The forearms lie crossed on the table, not in it.
        void Sitting(string name, Vector3 waist, Vector3 chest, Vector3 upper, Vector3 right, Vector3 left, Vector3 leftHand) =>
            _poses[name] = _speaker.Make(rig =>
            {
                Legs(rig, -0.05f);
                Lean(rig, waist, chest);
                Aim(rig, 13, 14, upper);
                Aim(rig, 14, 15, right);
                // The right one shows its back to the camera.
                Roll(rig, 15, (Pose(rig, 17).Origin - Pose(rig, 15).Origin).Normalized(), (16, 17), new(0, -0.45f, -1));
                Aim(rig, 23, 24, left);
                Aim(rig, 24, 25, leftHand);
                // The left hand lies on its palm, and its fingers go under the right one.
                var across = new Vector3(0.86f, -0.1f, -0.35f);
                Aim(rig, 25, 27, across);
                Roll(rig, 25, across.Normalized(), (26, 27), Vector3.Forward);
                Curl(rig, [(16, 19, 21), (17, 18, 20), (26, 29, 31), (27, 28, 30)], new(-5, -10, -10));
                // The thumb lies along the hand. In the rest pose it stands up from the cuff.
                Aim(rig, 32, 33, new(-0.8f, -0.25f, -0.55f));
                Aim(rig, 33, 34, new(-0.8f, -0.25f, -0.55f));
            });

        static void Lean(Skeleton3D rig, Vector3 waist, Vector3 chest)
        {
            Turn(rig, 5, waist);
            Turn(rig, 10, chest);
        }

        static void Legs(Skeleton3D rig, float down)
        {
            Aim(rig, 1, 3, new(0.15f, down, -1));
            Aim(rig, 3, 6, new(0, -1, 0.2f));
            Aim(rig, 2, 4, new(-0.15f, down, -1));
            Aim(rig, 4, 8, new(0, -1, 0.2f));
        }
    }

    // Close to him the video has more of the table on his right, and under his elbow.
    private void SitClose(Eye[] seat, double seconds, Vector3 chair, float table)
    {
        (_speaker.Root.Position, _speaker.Root.RotationDegrees) = Held(seat, seconds);
        _table.Position = new Vector3(-0.6f, 0, table);
        _chair.Position = chair;
        _papers.Position = new Vector3(0.38f, 0.005f, -0.36f);
    }

    private static readonly Eye[] ViktorRises = [Stand(11, new(-3.272f, 0.121f, -3.95f), 176.4f), Stand(11.1, new(-3.297f, 0.03f, -3.882f), 169.8f), Stand(11.22, new(-3.224f, 0.033f, -3.886f), 170.8f), Stand(11.35, new(-3.242f, 0.028f, -3.73f), 171.7f)],
        ViktorLifts = [Head(11, 14, -55, 21, -0.004f, -0.032f, 0.02f), Head(11.06, 14, -42, 30, 0.01f, -0.025f, -0.005f), Head(11.16, 21, -21, 20, 0.02f, 0, -0.055f), Head(11.23, 14, -14, 12, -0.02f, 0.014f, -0.04f), Head(11.32, -21, -9, 2, -0.047f, 0.023f, -0.029f), Head(11.44, -20, -6, 1, -0.044f, 0.022f, -0.019f), Head(11.88, -21, -5, 0, -0.039f, 0.022f, -0.018f), Head(12.16, -23, -4, -1, -0.039f, 0.02f, -0.017f), Head(12.48, -25, -1, -1, -0.039f, 0.019f, -0.015f), Head(12.75, -25, -1, -1, -0.039f, 0.019f, -0.015f)],
        ViktorSits = [Stand(17.4, new(-3.206f, -0.004f, -3.74f), 175.6f), Stand(18, new(-3.205f, 0.008f, -3.771f), 175.2f), Stand(18.8, new(-3.183f, 0.04f, -3.841f), 175.1f), Stand(19.4, new(-3.2f, 0.055f, -3.886f), 173.7f)],
        ViktorEyes = [Look(11, 0, 0, 1), Look(11.1, 0, 0, 0.8f), Look(11.18, 0, 0, 0.3f), Look(11.4, 3, 6, 0.1f), Look(11.78, 3, 6, 0.1f), Look(11.88, 0, 6, 1), Look(12.02, 0, 6, 1), Look(12.12, 2, 2, 0.3f), Look(12.4, 2, 2, 0.15f)],
        ViktorSideEyes = [Look(17.2, 5, -6, 0.25f), Look(17.8, 4, -4, 0.2f), Look(18.2, 3, 4, 0.2f), Look(18.6, 2, 8, 0.2f), Look(19.4, 2, 2, 0.2f)],
        ViktorHead = [Head(17.24, 11, -25, 12, -0.028f, -0.019f, 0), Head(17.48, 9, -20, 13, -0.026f, -0.015f, -0.002f), Head(17.72, 8, -12, 14, -0.024f, -0.011f, -0.005f), Head(17.96, 5, 1, 14, -0.023f, -0.009f, -0.009f), Head(18.2, 4, 14, 17, -0.024f, -0.011f, -0.012f), Head(18.44, 1, 30, 19, -0.023f, -0.015f, -0.013f), Head(18.68, -2, 42, 20, -0.024f, -0.016f, -0.011f), Head(18.92, 1, 42, 17, -0.021f, -0.018f, -0.008f), Head(19.4, 9, 39, 11, -0.02f, 0, -0.004f)];

    private void ViktorSleeps(double seconds)
    {
        (_speaker.Root.Position, _speaker.Root.RotationDegrees) = (new Vector3(-2.95f, 0.15f, -3.8f), new Vector3(0, 163, 0));
        _speaker.Show(_poses["asleep"], new Vector3(20, -61, 10));
        Face(_speaker, seconds, ViktorEyes, ViktorFace);
    }

    private void ViktorWakes(double seconds)
    {
        SitClose(ViktorRises, seconds, new(-0.283f, 0.012f, 0.315f), -0.295f);
        Play(_speaker, seconds, [(11, "lying"), (11.1, "lifting"), (11.22, "rising"), (11.35, "awake")], ViktorLifts, isQuick: true);
        Face(_speaker, seconds, ViktorEyes, ViktorFace);
    }

    private void ViktorTurns(double seconds)
    {
        SitClose(ViktorSits, seconds, new(-0.28f, 0.012f, 0.34f), -0.105f);
        Play(_speaker, seconds, [(17.4, "to his right"), (18, "ahead"), (18.8, "to his left"), (19.4, "leaning")], ViktorHead, isQuick: true);
        Face(_speaker, seconds, ViktorSideEyes, ViktorFace);
    }

    // How he sits: the turns of the waist and the chest, the aims of the crossed leg, the leg on the floor and the left arm, and where his
    // right shoulder goes when it drops.
    private sealed record Seat(Vector3 Waist, Vector3 Chest, Vector3 Thigh, Vector3 Shin, Vector3 LowThigh, Vector3 LowShin, Vector3 Upper, Vector3 Lower, Vector3? Shoulder = null);

    private static readonly Seat Far = new(new(37, -5, 25), new(-23, -8, 5), new(0.34f, 0.32f, -0.35f), new(-0.79f, -0.22f, -0.27f),
            new(0.31f, -0.01f, -0.55f), new(0.13f, -0.96f, -0.06f), new(-0.18f, -0.49f, -0.45f), new(-0.13f, -0.43f, -0.65f)),
        Near = new(new(41, -5, 8), new(-27, 11, 17), new(0.37f, 0.37f, -0.27f), new(-0.78f, -0.22f, 0.2f),
            new(0.33f, 0.01f, -0.54f), new(0.05f, -1, -0.1f), new(-0.47f, -0.52f, -0.33f), new(0, -0.37f, -0.53f)),
        Close = Near with { Waist = new(36, -9, 5), Chest = new(-24, 10, 20), Upper = new(-0.47f, -0.72f, -0.5f), Lower = new(-0.425f, -0.685f, -0.585f), Shoulder = new(0.57f, -0.5f, 0.22f) };

    // How the right arm of a pose goes: the aims of the arm and the hand, where the knuckles go from the first to the last, and the fingers.
    private sealed record Gesture(string Pose, Seat Seat, Vector3 Upper, Vector3 Lower, Vector3 Hand, Vector3 Knuckles, Grip Fingers);

    private static readonly Grip Resting = new(new(0, 0, 0, 0), new(0, 0, 0, 0), new(0, 0, 0, 0), new(0, 0, 0, 0), new(0, 0, 0, 0)),
        OnTheArm = new(new(0, 5, 0, -4), new(-2, 10, 3, -1), new(2, 12, 5, 3), new(5, 12, 5, 7), new(-30, -5, 0, 5)),
        Curled = new(new(35, 40, 15, 0), new(40, 42, 15, 0), new(45, 42, 15, 0), new(50, 42, 15, 0), new(20, 15, 10, 10)),
        HalfOpen = new(new(15, 15, 5, -2), new(18, 18, 5, 0), new(22, 20, 8, 1), new(26, 22, 10, 3), new(5, 5, 5, 25)),
        Open = new(new(5, 0, 0, -4), new(5, 2, 0, 0), new(3, 2, 0, 3), new(0, 0, 0, 7), new(5, 5, 0, 18)),
        Flat = new(new(-22, -12, -6, -4), new(-20, -14, -8, 0), new(-15, -12, -8, 3), new(-8, -8, -6, 8), new(5, 0, 0, 38)),
        Holding = new(new(28, 68, 25, -2), new(30, 68, 25, 0), new(33, 68, 25, 1), new(36, 64, 25, 2), new(18, 16, 12, 0)),
        Fist = new(new(60, 68, 30, -1), new(62, 68, 30, 0), new(65, 68, 30, 1), new(68, 64, 30, 2), new(18, 16, 12, 0));

    private static readonly Gesture[] Gestures =
    [
        new("far", Far, new(0.18f, -0.21f, 0.01f), new(-0.08f, 0.22f, -0.13f), new(0.3f, 0.93f, 0.23f), new(0.67f, -0.03f, -0.74f), Curled),
        new("closed", Near, new(0.09f, -0.23f, -0.11f), new(-0.09f, 0.23f, -0.1f), new(0.14f, 0.83f, -0.54f), new(0.13f, -0.55f, -0.82f), Curled),
        new("opening", Near, new(0.09f, -0.23f, -0.11f), new(-0.09f, 0.23f, -0.1f), new(0.2f, 0.89f, -0.41f), new(0.32f, -0.45f, -0.83f), HalfOpen),
        new("open", Near, new(0.09f, -0.23f, -0.12f), new(-0.1f, 0.22f, -0.11f), new(0.67f, 0.64f, -0.38f), new(-0.15f, -0.39f, -0.91f), Open),
        new("still open", Near, new(0.09f, -0.23f, -0.11f), new(-0.09f, 0.22f, -0.11f), new(0.67f, 0.64f, -0.38f), new(-0.17f, -0.37f, -0.92f), Open),
        new("offered", Near, new(0.09f, -0.23f, -0.11f), new(-0.09f, 0.22f, -0.11f), new(0.85f, 0.3f, -0.45f), new(-0.36f, -0.33f, -0.87f), Flat),
        new("held", Near, new(0.12f, -0.23f, -0.09f), new(-0.1f, 0.21f, -0.13f), new(0.9f, 0.1f, -0.4f), new(-0.36f, -0.33f, -0.87f), Flat),
        new("held higher", Near, new(0.13f, -0.24f, -0.07f), new(-0.1f, 0.2f, -0.13f), new(0.84f, 0.32f, -0.45f), new(-0.36f, -0.31f, -0.88f), Flat),
        new("closing", Near, new(0.12f, -0.23f, -0.09f), new(-0.11f, 0.2f, -0.13f), new(0.32f, 0.86f, -0.4f), new(-0.29f, -0.31f, -0.9f), HalfOpen),
        new("fist", Close, new(0.06f, -0.25f, -0.1f), new(-0.06f, 0.18f, -0.18f), new(0.28f, 0.72f, -0.64f), new(-0.86f, -0.1f, -0.49f), Holding),
        new("fist aside", Close, new(0.06f, -0.25f, -0.1f), new(-0.03f, 0.18f, -0.18f), new(0.28f, 0.72f, -0.64f), new(-0.91f, 0, -0.4f), Fist),
        new("by the lapel", Close, new(0.06f, -0.25f, -0.09f), new(-0.02f, 0.19f, -0.18f), new(0.28f, 0.72f, -0.64f), new(-0.93f, 0.03f, -0.38f), Fist),
        new("at the lapel", Close, new(0.05f, -0.24f, -0.11f), new(-0.03f, 0.18f, -0.19f), new(0.07f, 0.73f, -0.68f), new(-0.8f, -0.37f, -0.47f), Fist),
        new("hand falls", Close, new(0, -0.24f, -0.14f), new(-0.05f, 0.13f, -0.23f), new(-0.43f, 0.51f, -0.75f), new(-0.31f, -0.86f, -0.41f), Fist),
        new("down", Close, new(-0.04f, -0.17f, -0.2f), new(-0.05f, 0, -0.27f), new(-0.4f, -0.1f, -0.9f), new(-0.11f, -0.98f, -0.17f), Curled)
    ];

    private static readonly Vector3 AlexandrAt = new(1.264f, -6.142f, 3.512f);

    // He lies back on one side, an ankle over the other knee.
    private void PoseAlexandr()
    {
        _speaker.Root.Position = AlexandrAt;
        _speaker.SoftPasses = 2;
        // The seat and the arms of the chair stay under him.
        _armchair.Position = new Vector3(0, -0.05f, 0);
        _speaker.Root.RotationDegrees = new Vector3(0, 7.2f, 0);
        foreach (Gesture each in Gestures)
        {
            _poses[each.Pose] = _speaker.Make(rig => Sit(rig, each.Seat, each));
            _grips[each.Pose] = each.Fingers;
        }

        static void Sit(Skeleton3D rig, Seat seat, Gesture to)
        {
            Turn(rig, 3, seat.Waist);
            Turn(rig, 7, seat.Chest);
            Aim(rig, 1, 2, seat.Thigh);
            Aim(rig, 2, 6, seat.Shin);
            // The leg turns as one piece under the ankle, which only lets the toes hang.
            Roll(rig, 2, seat.Shin.Normalized(), (6, 9), new(0, -0.35f, -1));
            Turn(rig, 6, seat.Shin.Cross(Pose(rig, 9).Origin - Pose(rig, 6).Origin).Normalized(), -25);
            Aim(rig, 4, 5, seat.LowThigh);
            Aim(rig, 5, 8, seat.LowShin);
            Roll(rig, 5, seat.LowShin.Normalized(), (8, 14), Vector3.Forward);
            Flat(rig, 8, 14);
            Aim(rig, 12, 13, seat.Upper);
            Aim(rig, 13, 15, seat.Lower);
            if (seat.Shoulder != null)
            {
                // A straight elbow shows as a fold from the side. This arm keeps nearly all the bend of the standing figure and turns as one piece.
                rig.SetBonePoseRotation(13, rig.GetBoneRest(13).Basis.GetRotationQuaternion().Slerp(rig.GetBonePoseRotation(13), 0.08f));
                Aim(rig, 12, 15, seat.Upper);
                Turn(rig, 12, seat.Upper.Normalized(), -45);
            }
            // The left hand lies on the arm of the chair.
            Hand(rig, 15, (16, 17), new(-0.3f, -0.2f, -1), new(-0.85f, -0.1f, 0.5f));
            if (seat.Shoulder is { } shoulder) Aim(rig, 20, 21, shoulder);
            Aim(rig, 21, 22, to.Upper);
            Aim(rig, 22, 23, to.Lower);
            Hand(rig, 23, (24, 25), to.Hand, to.Knuckles);
        }

        // The sole lies on the floor as in the standing figure, with the toes to the front.
        static void Flat(Skeleton3D rig, int foot, int toes)
        {
            Transform3D standing = rig.GetBoneGlobalRest(foot);
            Vector3 toe = rig.GetBoneGlobalRest(toes).Origin - standing.Origin;
            Basis turned = new Basis(Vector3.Up, new Vector3(toe.X, 0, toe.Z).SignedAngleTo(Vector3.Forward, Vector3.Up)) * standing.Basis;
            rig.SetBonePoseRotation(foot, (Pose(rig, rig.GetBoneParent(foot)).Basis.Inverse() * turned).Orthonormalized().GetRotationQuaternion());
        }
    }

    private static void Hand(Skeleton3D rig, int hand, (int First, int Last) knuckles, Vector3 along, Vector3 across)
    {
        Aim(rig, hand, knuckles.First, along);
        Roll(rig, hand, along.Normalized(), knuckles, across);
    }

    // The clips of the game bend a finger about one axis of each of its joints. The angles are from the standing figure.
    private static void Curl(Skeleton3D rig, (int Knuckle, int Middle, int Tip)[] fingers, Vector3 degrees)
    {
        foreach ((int knuckle, int middle, int tip) in fingers)
            foreach ((int joint, float angle) in new[] { (knuckle, degrees.X), (middle, degrees.Y), (tip, degrees.Z) })
                rig.SetBonePoseRotation(joint, rig.GetBoneRest(joint).Basis.GetRotationQuaternion() * new Quaternion(Vector3.Up, Mathf.DegToRad(angle)));
    }

    private void AlexandrSits(double seconds) => Play(_speaker, seconds, [(20, "far"), (28, "far")], [Head(20, -2, -2, 17, 0.02f, 0.008f, -0.004f), Head(28, -2, -2, 17, 0.02f, 0.008f, -0.004f)]);

    private static readonly Eye[] AlexandrTurns = [Head(28.8, -3, -11, 30, -0.009f, 0.002f, -0.022f), Head(29.6, -3, -11, 28, -0.004f, 0.002f, -0.02f), Head(30.4, -4, -13, 24, 0.003f, 0, -0.017f), Head(31.2, -5, -17, 20, 0.007f, -0.009f, -0.021f), Head(32, -7, -18, 15, 0.006f, -0.016f, -0.025f), Head(32.8, -10, -16, 10, -0.001f, -0.02f, -0.028f), Head(33.6, -13, -13, 7, -0.009f, -0.018f, -0.028f), Head(34.32, -16, -8, 5, -0.018f, -0.016f, -0.026f)];

    private void AlexandrOffers(double seconds)
    {
        Play(_speaker, seconds, [(28.9, "closed"), (29.2, "opening"), (29.8, "open"), (30.8, "still open"), (31.8, "offered"), (32.4, "held"), (33.4, "held higher"), (34.3, "closing")], AlexandrTurns);
        Face(_speaker, seconds, AlexandrEyes, AlexandrFace);
    }

    private static readonly Eye[] AlexandrHead = [Head(34.8, -27, 1, -1, 0.005f, -0.011f, -0.025f), Head(35.6, -26, -1, 0, 0.007f, -0.013f, -0.028f), Head(36.4, -22, -1, 5, 0.01f, -0.011f, -0.031f), Head(37, -16, 0, 10, 0.011f, -0.004f, -0.033f), Head(37.4, -12, 2, 12, 0.009f, 0.001f, -0.034f), Head(37.8, -9, 5, 13, 0.005f, 0.003f, -0.034f), Head(38.4, -9, 8, 16, -0.005f, 0.004f, -0.034f), Head(39, -10, 12, 15, -0.012f, 0.002f, -0.033f)];

    private static readonly Eye[] AlexandrEyes = [Look(28.8, 2, 4, 0.35f), Look(34.3, 0, 4, 0.35f), Look(34.4, -8, 0, 0.5f), Look(35.8, -8, 0, 0.45f), Look(36.4, 0, 3, 0.3f, 0, -0.35f), Look(37, 3, 5, 0.05f, 0.05f, -0.2f), Look(37.4, 3, 4, 0.05f, 0.1f, -0.1f), Look(38.4, 4, 4, 0.05f, 0.08f, -0.1f), Look(39.5, 4, 2, 0.05f, 0.06f, -0.15f)];

    private void AlexandrListens(double seconds)
    {
        // The video has less of the chair behind him here.
        _armchair.Position = new Vector3(-0.07f, -0.165f, 0.04f);
        _speaker.Root.Position = AlexandrAt + new Vector3(0.005f, -0.008f, 0.04f);
        Play(_speaker, seconds, [(34.8, "fist"), (36, "fist aside"), (36.7, "by the lapel"), (37.2, "at the lapel"), (37.6, "hand falls"), (38, "down")], AlexandrHead);
        Face(_speaker, seconds, AlexandrEyes, AlexandrFace, UpperLip);
        // The edge of the only lamp with a shadow on his face follows him as he looks up: his neck stays dark and the jaw dimmer.
        SpotLight3D lamp = _lamps.GetChildren().OfType<SpotLight3D>().Last(each => each.LightCullMask == FilmFigure.HeadLayer && each.ShadowEnabled);
        lamp.Basis = Basis.LookingAt(new Vector3(1.28f, -4.54f, 3.84f).Lerp(new(1.25f, -4.42f, 3.84f), Ease(seconds, 37.9, 0.9)) - lamp.Position, Vector3.Up);
    }

    private void PoseBigVlad()
    {
        _speaker.Root.Position = new Vector3(-0.012f, 0.102f, -0.02f);
        _speaker.SoftPasses = 1;
        _poses["still"] = _speaker.Make(rig =>
        {
            Turn(rig, 8, new Vector3(-16, 0, -1));
            Turn(rig, 10, new Vector3(-2, -1, 1));
        });
    }

    private static readonly Eye[] VladHead = [Head(44, 3, 0, 8, 0.01f, -0.004f, -0.016f), Head(44.4, 2, -3, 10, 0.014f, 0.005f, -0.014f), Head(45, 3, -4, 9, 0.013f, 0.01f, -0.018f), Head(45.5, 4, -7, 10, 0.015f, 0.01f, -0.02f), Head(46, 3, -8, 9, 0.012f, 0.007f, -0.015f), Head(46.5, 3, -8, 8, 0.009f, 0.006f, -0.01f), Head(46.8, 1, -9, 9, 0.008f, 0.01f, -0.007f), Head(47, 0, -8, 8, 0.008f, 0.01f, -0.006f), Head(47.5, 3, -5, 7, 0.011f, 0.002f, -0.01f), Head(48, 1, -2, 5, 0.005f, 0.001f, -0.024f), Head(48.3, -2, 4, 4, -0.001f, 0.003f, -0.032f), Head(48.6, -6, 9, 5, 0.003f, 0.003f, -0.034f), Head(49, -9, 15, 4, 0.004f, 0.005f, -0.035f), Head(49.7, -16, 24, 3, 0.007f, 0.002f, -0.037f), Head(50.4, -19, 29, 2, 0.009f, 0.003f, -0.032f)];

    // He rolls his eyes up to his right, then slides them to his left before the head follows.
    private static readonly Eye[] VladEyes = [Look(44, 6, 0, 0.6f), Look(44.8, 7, -1, 0.6f), Look(45.3, 10, -5, 0.62f), Look(45.86, 10, -9, 0.63f), Look(45.94, 1, -7, 1), Look(45.98, 1, -7, 1), Look(46.06, 6, -12, 0.72f), Look(46.12, 10, -11, 0.63f),
        Look(46.6, 9, -9, 0.62f), Look(46.8, 5, -2, 0.53f), Look(47, 2, 12, 0.5f), Look(47.4, 1, 19, 0.5f), Look(48.1, 0, 19, 0.5f), Look(48.6, -5, 3, 0.45f), Look(49.2, 2, 0, 0.3f), Look(49.8, 4, 0, 0.12f), Look(51, 4, 0, 0.12f)];

    private void VladLooks(double seconds)
    {
        (Vector3 shift, Vector3 turn) = Held(VladHead, seconds);
        _speaker.Show(_poses["still"], turn, shift);
        Face(_speaker, seconds, VladEyes, VladFace);
    }

    private void PoseMariaAndGeorg()
    {
        _second.Root.RotationDegrees = new Vector3(0, 61.3f, 0);
        foreach ((string name, float palm, float curl, Vector3 chest, Vector3 upper, Vector3 lower, Vector3 hand) in new (string, float, float, Vector3, Vector3, Vector3, Vector3)[]
        {
            ("at heart", -75, -98, new(-40, 1, -6), new(0.31f, -0.89f, 0.04f), new(-0.41f, 0.42f, -0.43f), new(-0.5f, 0.2f, -0.12f)),
            ("leaving", -75, -52, new(-40, 1, -6), new(0.22f, -0.9f, 0), new(-0.28f, 0.5f, -0.51f), new(-0.4f, 0.21f, -0.15f)),
            ("turning", -45, -34, new(-40, 1, -6), new(0.03f, -0.79f, 0.06f), new(0.08f, 0.47f, -0.51f), new(0.02f, 0.8f, -0.08f)),
            ("raised", -34, 0, new(-40, 1, -6), new(-0.01f, -0.7f, -0.2f), new(0.09f, 0.47f, -0.51f), new(0.42f, 0.44f, -0.2f)),
            ("offering", -30, 0, new(-40, 1, -6), new(0, -0.69f, -0.23f), new(0.18f, 0.44f, -0.42f), new(0.54f, 0.33f, -0.37f)),
            ("showing", -32, 0, new(-40, 1, -6), new(-0.01f, -0.69f, -0.24f), new(0.16f, 0.47f, -0.4f), new(0.54f, 0.38f, -0.36f)),
            ("going", -45, 0, new(-40, 1, -6), new(-0.01f, -0.69f, -0.24f), new(0.14f, 0.49f, -0.38f), new(0.18f, 0.7f, -0.2f))
        })
            _poses[name] = _speaker.Make(rig =>
            {
                Turn(rig, 7, chest);
                Aim(rig, 12, 14, upper);
                Aim(rig, 14, 15, lower);
                Aim(rig, 15, 22, hand);
                Turn(rig, 15, hand.Normalized(), palm);
                // The fingers close about the line of the knuckles.
                Vector3 knuckles = (Pose(rig, 24).Origin - Pose(rig, 17).Origin).Normalized();
                foreach (int joint in MariaFingers) Turn(rig, joint, knuckles, curl);
                Turn(rig, 16, knuckles, curl / 2);
                if (name is "at heart" or "leaving") Turn(rig, 20, knuckles, name == "leaving" ? -50 : -80);
                Aim(rig, 33, 34, new(-0.25f, -1, 0));
                Aim(rig, 34, 35, new(-0.05f, -1, -0.2f));
            });
        _poses["georg"] = _second.Make(rig =>
        {
            Turn(rig, 8, new Vector3(-5, 13, -2));
            Aim(rig, 21, 22, new(0.3f, -1, 0));
            Aim(rig, 22, 23, new(0.1f, -1, -0.2f));
            Aim(rig, 12, 14, new(-0.3f, -1, 0));
            Aim(rig, 14, 15, new(-0.1f, -1, -0.2f));
        });
    }

    private static readonly int[] MariaFingers = [17, 22, 23, 24, 18, 25, 27, 29];

    private static readonly Eye[] MariaHead = [Head(59.8, 16, -11, 8, 0.002f, -0.025f, -0.043f), Head(60.4, 19, -13, 6, 0.002f, -0.021f, -0.041f), Head(60.8, 22, -13, 8, -0.005f, -0.023f, -0.042f), Head(61.2, 22, -15, 9, 0.003f, -0.022f, -0.037f), Head(61.6, 18, -15, 8, 0.001f, -0.025f, -0.032f), Head(62, 18, -15, 8, 0.001f, -0.021f, -0.03f), Head(62.4, 17, -17, 6, -0.001f, -0.02f, -0.031f), Head(62.8, 18, -18, 6, 0, -0.023f, -0.032f), Head(63.2, 21, -17, 7, -0.002f, -0.033f, -0.032f)];

    private static readonly Eye[] MariaStands = [Stand(60.4, new(1.849f, 0.105f, 4.867f), -7.9f), Stand(61.2, new(1.867f, 0.099f, 4.824f), -11),
        Stand(61.6, new(1.888f, 0.099f, 4.812f), -6.3f), Stand(62, new(1.887f, 0.097f, 4.825f), -5.6f), Stand(62.8, new(1.86f, 0.087f, 4.804f), 0.2f), Stand(63.6, new(1.801f, 0.071f, 4.72f), -6.5f)];

    private static readonly Eye[] GeorgHead = [Head(66, -2, 18, -4, -0.012f, 0.014f, -0.005f), Head(66.4, -2, 19, -3, -0.005f, 0.008f, -0.013f), Head(66.8, -1, 19, -3, 0.004f, 0.009f, -0.022f), Head(67.2, 0, 19, -2, 0.012f, 0.012f, -0.029f), Head(67.6, 1, 19, -1, 0.02f, 0.013f, -0.035f), Head(68, 1, 21, -1, 0.023f, 0.015f, -0.037f), Head(68.4, 0, 21, -1, 0.028f, 0.017f, -0.036f), Head(68.8, -1, 23, 0, 0.029f, 0.019f, -0.034f), Head(69.2, -3, 24, 0, 0.03f, 0.021f, -0.032f)];

    // Read from the video frame by frame: Georg looks aside, blinks, looks at the camera, and looks aside again behind a second blink.
    private static readonly Eye[] MariaEyes = [Look(60.16, 0, 0, 0.22f, 0, 0), Look(60.23, 0, 0, 0.7f, 0, 0), Look(60.27, 0, 0, 0.7f, 0, 0), Look(60.38, 0, 0, 0.22f, 0, 0), Look(60.6, 1, -2, 0.22f, 0, 0), Look(61.4, 2, -8, 0.22f, 0, 0), Look(62.2, 1, -10, 0.22f, 0, 0), Look(63.04, 0, -10, 0.22f, 0, 0), Look(63.16, 0, -9, 0.75f, 0, 0), Look(63.24, 0, -9, 0.75f, 0, 0), Look(63.44, 0, -7, 0.15f, 0, 0), Look(63.6, 0, -6, 0.05f, 0, 0)],
        GeorgEyes = [Look(66, -7, 15, 0.2f), Look(67.04, -7, 15, 0.2f), Look(67.08, -7, 12, 0.65f), Look(67.12, -7, 10, 0.82f), Look(67.16, -7, 6, 0.6f), Look(67.2, -7, 3, 0.12f), Look(67.36, -7, -4, 0.12f),
            Look(68.6, -7, -5, 0.12f), Look(69.04, -7, -4, 0.15f), Look(69.09, -7, -2, 0.6f), Look(69.12, -7, 2, 0.6f), Look(69.17, -7, 7, 0.3f), Look(69.3, -7, 12, 0.3f)];

    private void MariaOffers(double seconds)
    {
        (_speaker.Root.Position, _speaker.Root.RotationDegrees) = Held(MariaStands, seconds);
        Play(_speaker, seconds, [(60.7, "at heart"), (61.25, "leaving"), (61.6, "turning"), (62, "raised"), (62.8, "offering"), (63.6, "showing"), (65, "showing"), (66.2, "going")], MariaHead);
        // He leans in as the camera comes to him.
        _second.Root.Position = new Vector3(2.409f, 0.079f, 4.038f) + new Vector3(0.067f, 0, -0.096f) * (1 - Ease(seconds, 65, 1.4));
        (Vector3 rise, Vector3 turn) = Held(GeorgHead, seconds);
        _second.Show(_poses["georg"], turn, rise);
        Face(_speaker, seconds, MariaEyes, MariaFace);
        Face(_second, seconds, GeorgEyes, GeorgFace);
    }

    private static readonly Eye[] BachelorHead = [Head(70.8, 3, 1, -6, -0.029f, -0.008f, 0), Head(71.6, 4, 1, -7, -0.019f, -0.014f, -0.012f), Head(72.4, 5, 4, -6, -0.014f, -0.014f, -0.025f), Head(73.2, 4, 4, -5, -0.003f, -0.01f, -0.035f), Head(74, 3, 3, -4, 0.014f, -0.004f, -0.042f), Head(74.4, 5, 7, -5, 0.011f, -0.003f, -0.04f), Head(74.8, 8, 11, -5, 0.005f, -0.007f, -0.036f), Head(75.2, 10, 11, -3, 0, -0.01f, -0.035f), Head(75.6, 10, 11, -3, -0.006f, -0.013f, -0.03f), Head(76.4, 9, 20, -1, -0.019f, -0.019f, -0.009f), Head(77.2, 10, 25, 2, -0.012f, -0.02f, 0.004f), Head(78, 12, 26, 5, -0.003f, -0.024f, 0.012f)];

    private static readonly Eye[] BachelorStands = [Stand(71.6, new(-144.143f, 14.04f, -6.789f), 165.8f), Stand(73.2, new(-144.175f, 14.021f, -6.759f), 161), Stand(74.8, new(-144.182f, 14.002f, -6.742f), 159.5f),
        Stand(76.4, new(-144.187f, 13.979f, -6.702f), 161), Stand(77.2, new(-144.189f, 13.967f, -6.702f), 160)];

    private static readonly Eye[] BachelorEyes = [Look(71.18, 8, 8, 0.42f), Look(71.24, 1, 8, 1), Look(71.32, 1, 8, 1), Look(71.42, 8, 8, 0.42f), Look(72.28, 8, 8, 0.42f), Look(72.36, 1, 8, 1), Look(72.44, 1, 8, 1), Look(72.54, 8, 8, 0.42f), Look(73.85, 10, 10, 0.42f), Look(74, 1, 10, 1), Look(74.15, 10, 10, 0.42f), Look(75.4, 8, 12, 0.38f), Look(75.6, 2, 8, 0.65f), Look(75.75, -3, 6, 0.27f), Look(76.4, -2, 10, 0.27f), Look(78, -2, 6, 0.27f)];

    private void BachelorLooks(double seconds)
    {
        (_bachelor.Root.Position, _bachelor.Root.RotationDegrees) = Held(BachelorStands, seconds);
        // Ours is a little taller, and the edge of the picture cut its hair.
        if (_bachelor.IsOurs) _bachelor.Root.Position += Vector3.Down * 0.03f;
        (Vector3 shift, Vector3 turn) = Held(BachelorHead, seconds);
        _bachelor.Show(_poses["bachelor"], turn, shift);
        Face(_bachelor, seconds, BachelorEyes, BachelorFace);
    }

    private static readonly Eye[] BachelorAtDoor = [Stand(84.9, new(-148.955f, 15.630f, -2.964f), 154), Stand(86, new(-148.926f, 15.599f, -2.950f), 151.3f), Stand(88, new(-149.025f, 15.573f, -2.945f), 150.6f), Stand(88.8, new(-149.026f, 15.571f, -2.932f), 147.8f)];

    // The hand is up at 87 and swings without a stop. It meets the door with each knock of the soundtrack: 87.78, 88.32, and 88.92, just
    // after the cut. In the video the same slow swings run about 0.3 s ahead of the sound.
    private static readonly (double, string)[] Knocks = [(86.4, "at the door"), (86.95, "about to knock"), (87.4, "about to knock"), (87.78, "knock"), (88.06, "about to knock"), (88.32, "knock"),
        (88.6, "about to knock"), (88.92, "knock")];

    private static readonly Eye[] BachelorAtDoorHead = [Head(86, 1, 2, -3), Head(88, 1, 0, -3)];

    private void BachelorKnocks(double seconds)
    {
        (_bachelor.Root.Position, _bachelor.Root.RotationDegrees) = Held(BachelorAtDoor, seconds);
        Play(_bachelor, seconds, Knocks, BachelorAtDoorHead);
    }

    private void PoseEva()
    {
        _poses["reaching"] = _speaker.Make(rig =>
        {
            Aim(rig, 33, 34, new(0.45f, -0.75f, -0.4f));
            Aim(rig, 34, 35, new(0.25f, 0.9f, -0.4f));
            Aim(rig, 15, 16, new(-0.45f, -0.75f, -0.4f));
            Aim(rig, 16, 17, new(-0.45f, -0.1f, -0.85f));
        });
        _poses["open arms"] = _speaker.Make(rig =>
        {
            Turn(rig, 1, new Vector3(13, -1, -8));
            Turn(rig, 10, new Vector3(-11, 10, 5));
            Aim(rig, 33, 34, new(0.07f, -0.12f, -0.1f));
            Aim(rig, 34, 35, new(0.3f, 0.3f, -1));
            Aim(rig, 15, 16, new(-0.51f, -0.73f, -0.43f));
            Aim(rig, 16, 17, new(0, -0.06f, -1.12f));
        });
        foreach ((string name, Vector3 chest, Vector3 left, Vector3 right) in new (string, Vector3, Vector3, Vector3)[]
        {
            ("welcome", new(4, 9, -2), new(0.5f, -0.64f, 0), new(-0.34f, -0.69f, 0.15f)),
            ("leaning", new(9, 13, -4), new(0.46f, -0.6f, -0.23f), new(-0.41f, -0.74f, 0.09f))
        })
            _poses[name] = _speaker.Make(rig =>
            {
                Turn(rig, 10, chest);
                Aim(rig, 33, 34, left);
                Aim(rig, 34, 35, new(0.75f, -0.35f, -0.45f));
                Aim(rig, 15, 16, right);
                Aim(rig, 16, 17, new(-0.75f, -0.35f, -0.45f));
            });
    }

    private static readonly Eye[] EvaHead = [Head(91.5, -5, -3, 0, -0.006f, 0.004f, 0), Head(92.8, -2, -5, 1, -0.007f, 0.002f, -0.001f), Head(93.2, 0, -5, 1, -0.005f, 0.005f, 0.001f), Head(93.6, 1, -5, 2, -0.005f, 0.002f, 0.001f), Head(94, 2, -5, 3, -0.006f, -0.001f, 0.002f), Head(94.4, 3, -5, 4, -0.006f, 0, 0.003f), Head(94.8, 3, -6, 4, -0.006f, 0.002f, 0.004f), Head(95.6, 4, -7, 5, -0.008f, 0.003f, 0.005f)];

    private static readonly Eye[] EvaEyes = [Look(92, -1, -3, 0.05f, 0, 0.05f), Look(93.6, -1, -4, 0.05f, 0, 0.05f), Look(93.64, -1, -4, 0.35f, 0, 0.05f), Look(93.68, -1, -4, 1, 0, 0.05f), Look(93.74, -1, -4, 1, 0, 0.06f),
        Look(93.8, -1, -4, 0.75f, 0, 0.07f), Look(93.84, -1, -4, 0.5f, 0, 0.08f), Look(93.92, -1, -4, 0.15f, 0, 0.08f), Look(94, -1, -4, 0.05f, 0, 0.1f), Look(95, -1, -4, 0.05f, 0, 0.08f), Look(95.8, -1, -4, 0.05f, 0, 0.02f)];

    // She comes up a little as she leans.
    private static readonly Eye[] EvaStands = [Stand(91.5, new(-3.64f, 0.785f, -1.763f), -49.5f), Stand(91.8, new(-3.64f, 0.785f, -1.763f), -49.5f), Stand(92.8, new(-3.6f, 0.796f, -1.85f), -47), Stand(93.9, new(-3.542f, 0.794f, -1.944f), -44.4f), Stand(95, new(-3.542f, 0.781f, -1.944f), -44.4f)];

    private void EvaWelcomes(double seconds)
    {
        (_speaker.Root.Position, _speaker.Root.RotationDegrees) = Held(EvaStands, seconds);
        Play(_speaker, seconds, [(91, "reaching"), (91.5, "open arms"), (91.8, "open arms"), (92.8, "welcome"), (94, "welcome"), (95, "leaning")], EvaHead);
        Face(_speaker, seconds, EvaEyes, EvaFace);
    }
}
