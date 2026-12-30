using Godot;

namespace OpenPathologic.Godot;

// The shots of the introduction, in the times of intro_danko.wmv.
internal sealed partial class IntroScene
{
    private static readonly Color Dusk = new(0.3f, 0.25f, 0.24f), Shade = new(0.2f, 0.18f, 0.17f), Night = Colors.Black, Warm = new(1, 0.72f, 0.45f), Cool = new(1, 0.85f, 0.72f), Peach = new(1, 0.78f, 0.58f), Ember = new(1, 0.65f, 0.42f), Skin = new(1, 0.76f, 0.6f), Pale = new(1, 0.9f, 0.8f);

    private static readonly Lamp[] AtHisLamp =
    [
        new(new(-2.35f, 2.3f, -3.1f), Warm, 1, 2, new(-2.55f, 1, -3.25f), 46), new(new(-2.05f, 1.45f, -2.7f), Warm, 0.35f, 0.5f, HasShadow: false),
        new(new(-1.7f, 1.9f, -0.6f), new Color(0.8f, 1, 0.8f), 0.05f, 1.8f, HasShadow: false),
        new(new(-2.6f, 1.8f, -3), new Color(0.8f, 1, 0.8f), 0.2f, 2.8f, new(-3.9f, 1.6f, -4.7f), 38, HasShadow: false, ReachesHeads: false)
    ];

    // His lamp from his left on the face, one on the arm he shows, one down on the hands, the papers, and the cabinet behind him.
    private static readonly Lamp[] AroundViktor = [new(new(-4.6f, 2, -3.9f), Peach, 0.65f, 2.4f, new(-3.4f, 1.2f, -3.3f), 26, ReachesHeads: false),
            new(new(-3.95f, 1.75f, -2.7f), Peach, 0.3f, 1.8f, new(-3.2f, 1.15f, -3.25f), 11, HasShadow: false, ReachesHeads: false),
            new(new(-2.6f, 2.2f, -3.2f), Peach, 0.6f, 2, new(-2.8f, 1.15f, -3.4f), 34, ReachesHeads: false, Blur: 1, Bias: 0.01f),
            new(new(-2.2f, 1.9f, -3.4f), Peach, 0.4f, 1.3f, new(-2.02f, 1.17f, -3.67f), 32, ReachesHeads: false, Blur: 1, Bias: 0.01f),
            new(new(-2.5f, 2.2f, -4.1f), Cool, 0.05f, 1.4f, HasShadow: false, ReachesHeads: false)],
        // Asleep his face is in the shade, and the back of the chair shows behind him.
        OnViktorWaking = [new(new(-3.95f, 1.6f, -2.95f), Peach, 0.17f, 2, new(-3.25f, 1.27f, -3.52f), 13, HasShadow: false), new(new(-2.79f, 1.92f, -2.96f), Peach, 0.65f, 2.4f, new(-3.25f, 1.6f, -3.7f), 15, Blur: 1, Bias: 0.006f),
            new(new(-4.1f, 1.75f, -3.2f), Peach, 0.012f, 1.7f, HasShadow: false), new(new(-4, 1.8f, -3.4f), Peach, 0.1f, 2, new(-3.2f, 1.3f, -4.35f), 22, HasShadow: false, ReachesHeads: false), .. AroundViktor],
        OnViktorTurning = [new(new(-2.95f, 1.85f, -2.65f), Peach, 0.75f, 2.4f, new(-3.28f, 1.55f, -3.52f), 13, Blur: 1, Bias: 0.006f), new(new(-3.2f, 2.1f, -2.7f), Peach, 0.22f, 2.4f, new(-3.4f, 1.56f, -3.58f), 10, HasShadow: false),
            // The side of the head that stays in the shade. Without it only the ear showed there.
            new(new(-4.2f, 1.75f, -3.4f), Peach, 0.03f, 2, new(-3.28f, 1.55f, -3.52f), 14, HasShadow: false, OnlyHeads: true), .. AroundViktor];

    private static readonly Lamp[] Outside = [new(new(-120, 30, 20), new Color(1, 0.6f, 0.55f), 0.2f, 200, HasShadow: false)];

    // The front of her house, and the shade under its roof and its arch.
    private static readonly Lamp[] OnHerHouse = [new(new(-122, 26, -30), new Color(1, 0.75f, 0.7f), 0.7f, 80, HasShadow: false)];

    // Ours (2026-12-27): the lamps of the video leave the face of our Bachelor flat and his eyes in the dark. One from
    // the bright side of the sky, a weak one for the shade, two from behind on the hair and the jaw, and less on the coat than on the face.
    private static readonly Vector3 HisFace = new(-144.18f, 15.66f, -6.75f), BySky = new(-143.749f, 16.26f, -5.386f);
    private static readonly Lamp[] OnOurBachelor =
    [
        // High and before him, and wide: from the side the nose laid a hard spot on the cheek. With less bias the hair combs his forehead.
        new(new(-144.522f, 16.71f, -5.515f), new(1, 0.86f, 0.77f), 0.55f, 12, HisFace, 40, 0.01f, Blur: 3, ReachesSet: false, OnlyHeads: true, Size: 0.15f, Bias: 0.014f),
        new(new(-145.856f, 15.76f, -6.485f), new(1, 0.74f, 0.68f), 0.12f, 12, HisFace, 40, 0.01f, HasShadow: false, ReachesSet: false, OnlyHeads: true),
        new(new(-144.203f, 16.46f, -8.25f), new(1, 0.74f, 0.68f), 2.2f, 12, HisFace, 32, 0.01f, Blur: 3, ReachesSet: false, Size: 0.05f, Bias: 0.01f),
        new(new(-142.665f, 16.36f, -7.133f), new(1, 0.93f, 0.8f), 2, 12, HisFace, 32, 0.01f, Blur: 3, ReachesSet: false, Size: 0.05f, Bias: 0.01f),
        new(BySky, new(1, 0.79f, 0.68f), 0.12f, 12, HisFace, 40, 0.01f, ReachesHeads: false, Blur: 3, ReachesSet: false),
        new(new(-145.856f, 16.26f, -6.485f), new(1, 0.74f, 0.68f), 0.1f, 12, HisFace, 40, 0.01f, HasShadow: false, ReachesHeads: false, ReachesSet: false),
        // The house keeps its own.
        new(new(-137, 21, -14), new Color(0.88f, 0.78f, 0.8f), 0.85f, 26, HasShadow: false, ReachesHeads: false)
    ];

    private static readonly Shot[] Shots =
    [
        new(0.32, 1.2, 3.0, Place.Town, [new(1.2, new(-134.07f, 15.25f, -5.12f), new(19.1f, 105.3f, 0)), new(2.2, new(-134.44f, 15.1f, -5.45f), new(19.8f, 107.4f, 0)),
            new(3.4, new(-134.8f, 15.0f, -5.95f), new(20.4f, 110.3f, 0)), new(4.16, new(-135.0f, 14.95f, -6.2f), new(20.7f, 111.8f, 0))], OnHerHouse, Shade, Fence: new(-1, 0.5f, 0.1f)),
        new(4.16, 1.2, 6.76, Place.Viktor, [new(4.2, new(-1.65f, 1.41f, 0.1f), new(2.1f, 25.6f, 0)), new(7.8, new(-1.6f, 1.41f, 0.1f), new(2.1f, 25.6f, 0))],
            AtHisLamp, Night, (film, t) => film.ViktorSleeps(t)),
        new(7.8, 1.2, 11.84, Place.Viktor, [new(7.8, new(-4.183f, 1.471f, -3.067f), new(-6.5f, -54, 0)), new(10.9, new(-4.183f, 1.471f, -3.067f), new(-6.5f, -54, 0)),
            new(12.7, new(-4.183f, 1.471f, -3.067f), new(-6.5f, -52.95f, 0))],
            OnViktorWaking, Night, (film, t) => film.ViktorWakes(t)),
        new(12.76, 1.15, 15.12, Place.Town, [new(12.8, new(-128.0f, 14.3f, -0.55f), new(26, 83.5f, 0)), new(13.9, new(-128.7f, 14.3f, -1.2f), new(26, 85, 0)),
            new(15.4, new(-129.75f, 14.3f, -2.1f), new(26.2f, 87.9f, 0)), new(16.28, new(-130.4f, 14.3f, -2.65f), new(26.2f, 89.5f, 0))], Outside, Shade,
            (film, t) => film.Walk(t, 14.1, film._camera.Position + new Vector3(-1.88f, -0.29f, 0.2f), 54)),
        new(16.28, 1.15, 19.48, Place.Viktor, [new(17.4, new(-4.07f, 1.471f, -2.79f), new(-5.8f, -42.1f, 0)), new(19.4, new(-4.07f, 1.471f, -2.79f), new(-5.8f, -41.1f, 0))],
            OnViktorTurning, Night, (film, t) => film.ViktorTurns(t)),
        new(20.84, 1.25, 23.5, Place.Alexandr, [new(20.9, new(-0.32f, -4.08f, -0.86f), new(-5.2f, 54.8f, 0)), new(24.4, new(-0.32f, -4.08f, -0.86f), new(-5.2f, 54.8f, 0))],
            [new(new(-0.05f, -3.7f, -1.15f), new Color(1, 0.84f, 0.76f), 1, 3.2f, new(-1.35f, -4.4f, -1.9f), 25)], Night, (film, t) => film.AlexandrSits(t)),
        new(24.4, 1.4, Never, Place.Alexandr, [new(24.4, new(2.176f, -5.07f, -2.276f), new(-1.49f, 171.5f, 0)), new(28.8, new(2.176f, -5.07f, -2.276f), new(-1.49f, 171.5f, 0))],
            [new(new(0.7f, -3, 2.3f), new Color(1, 0.84f, 0.68f), 1.45f, 6.5f, new(1.5f, -6.3f, 4.1f), 30), new(new(-1.2f, -3.6f, 0.6f), Pale, 0.05f, 5.5f, new(0.1f, -5, 4), 34, HasShadow: false)], Night, (film, t) => film.AlexandrSits(t)),
        new(28.76, 0, Never, Place.Alexandr, [new(28.8, new(0.566f, -5.405f, 1.662f), new(14.7f, 212.4f, 0)), new(34.4, new(0.392f, -5.405f, 1.773f), new(14.7f, 212.4f, 0))],
            [new(new(0.1f, -4.3f, 1.7f), new Color(1, 0.8f, 0.64f), 0.72f, 3.2f, new(1, -5.15f, 3.45f), 22, ReachesHeads: false),
            new(new(1.05f, -3.2f, 1.7f), new Color(1, 0.8f, 0.64f), 1.4f, 3.4f, new(1.5f, -4.57f, 3.65f), 8, Blur: 1, Bias: 0.02f),
            new(new(2.7f, -5.2f, 2.6f), Pale, 0.24f, 2.8f, new(3.15f, -5.65f, 4.4f), 25, HasShadow: false),
            new(new(1, -4.6f, 4.7f), Cool, 0.35f, 2, new(0.8f, -5.7f, 5.8f), 40, HasShadow: false)], Night, (film, t) => film.AlexandrOffers(t)),
        new(34.4, 0, 38.9, Place.Alexandr, [new(34.4, new(1.768f, -4.734f, 2.666f), new(0.25f, 155.4f, 0)), new(40, new(1.768f, -4.734f, 2.666f), new(0.25f, 154.3f, 0))],
            [new(new(0.47f, -4.05f, 3.05f), Skin, 0.8f, 2.2f, new(1.45f, -4.65f, 3.6f), 24, ReachesHeads: false, ReachesSet: false, Blur: 1, Bias: 0.006f),
            // His face: more from the front, with the edge of the light down his temple. The ear and the back of the jaw stay in the shade.
            new(new(1, -3.95f, 2.5f), Skin, 0.8f, 2.2f, new(1.28f, -4.54f, 3.84f), 14, 0.05f, Blur: 1, Bias: 0.006f, OnlyHeads: true),
            new(new(1.1f, -4, 2.4f), new Color(1, 0.82f, 0.68f), 0.45f, 2.2f, new(1.15f, -5.05f, 3.6f), 26, ReachesHeads: false, ReachesSet: false),
            new(new(1.05f, -4.25f, 2.5f), Skin, 0.22f, 2.2f, new(1.4f, -4.42f, 3.65f), 9, HasShadow: false, ReachesHeads: false),
            // The shaded half of his face and the shoulder on that side.
            new(new(2.2f, -4.35f, 2.75f), Skin, 0.04f, 2.2f, new(1.4f, -4.42f, 3.65f), 12, HasShadow: false, OnlyHeads: true),
            new(new(2.3f, -4.1f, 2.6f), new Color(1, 0.82f, 0.68f), 0.16f, 2.4f, new(1.75f, -4.85f, 3.7f), 16, HasShadow: false, ReachesHeads: false, ReachesSet: false),
            new(new(0.9f, -4.7f, 2.9f), Pale, 0.03f, 3, new(0, -4.9f, 4.6f), 40, HasShadow: false),
            new(new(2.3f, -4.9f, 4.8f), Cool, 0.4f, 2, new(2.5f, -5.6f, 5.8f), 28, HasShadow: false)], Night, (film, t) => film.AlexandrListens(t)),
        new(40.04, 1.2, 42.36, Place.Town, [new(40, new(-130.1f, 14.25f, -3.2f), new(26.5f, 90.5f, 0)), new(41.2, new(-130.8f, 14.25f, -3.9f), new(26.5f, 92.6f, 0)),
            new(42.2, new(-131.4f, 14.25f, -4.45f), new(26.6f, 94.4f, 0)), new(43.5, new(-132.2f, 14.25f, -5.15f), new(26.6f, 96.5f, 0))], Outside, Shade,
            (film, t) => film.Walk(t, 41.05, film._camera.Position + new Vector3(-1.93f, -0.24f, 0.5f), 58)),
        new(43.54, 1.2, 49.8, Place.Nowhere, [new(43.5, new(0, 1.76f, -0.74f), new(4, 180, 0)), new(51, new(0, 1.76f, -0.74f), new(4, 180, 0))],
            // Fitted to the video: from above on his left. The nose casts no shadow there, but the head leaves the neck black, and three
            // lamps close to each other soften the edge of that shadow.
            [new(new(-0.337f, 2.861f, -1.201f), new(1, 0.77f, 0.58f), 0.15f, 12, new(0, 1.75f, -0.1f), 20, 0.01f, ReachesHeads: false, Size: 0.1f),
            new(new(-0.424f, 2.881f, -1.149f), new(1, 0.77f, 0.58f), 0.15f, 12, new(0, 1.75f, -0.1f), 20, 0.01f, ReachesHeads: false, Size: 0.1f),
            new(new(-0.505f, 2.901f, -1.09f), new(1, 0.77f, 0.58f), 0.15f, 12, new(0, 1.75f, -0.1f), 20, 0.01f, ReachesHeads: false, Size: 0.1f),
            // The fur by his jaw shows inside that shadow.
            new(new(0.6f, 2.3f, -1.1f), new(1, 0.77f, 0.58f), 0.09f, 12, new(0.2f, 1.57f, -0.1f), 11, 0.01f, HasShadow: false, ReachesHeads: false),
            new(new(-0.405f, 2.881f, -1.156f), new(1, 0.77f, 0.58f), 0.46f, 12, new(0, 1.75f, -0.1f), 20, 0.01f, HasShadow: false, OnlyHeads: true),
            new(new(-0.41f, 1.973f, -1.63f), new(1, 0.9f, 0.85f), 0.018f, 12, new(0, 1.75f, -0.1f), 20, 0.01f, HasShadow: false, OnlyHeads: true)], Night, (film, t) => film.VladLooks(t)),
        new(51.08, 1.2, 53.3, Place.Town, [new(51, new(-133.0f, 14.2f, -6.0f), new(26.8f, 97, 0)), new(52.4, new(-134.0f, 14.2f, -6.9f), new(26.8f, 99.3f, 0)),
            new(53.4, new(-134.65f, 14.2f, -7.5f), new(27, 101.3f, 0)), new(54.6, new(-135.4f, 14.2f, -8.2f), new(27, 103.5f, 0))], Outside, Shade,
            (film, t) => film.Walk(t, 52.9, film._camera.Position + new Vector3(-2.09f, -0.17f, 0.82f), 57)),
        new(54.58, 1.25, 57.8, Place.Georg, [new(54.6, new(-1.27f, 2.82f, 3.6f), new(-50.4f, -22.1f, -15)), new(55, new(-1.17f, 2.8f, 3.59f), new(-50.8f, -20.1f, -15)),
            new(56, new(-0.927f, 2.848f, 3.566f), new(-52.1f, -15.2f, -15)), new(57, new(-0.7f, 2.761f, 3.566f), new(-51.1f, -10.8f, -15)),
            new(58, new(-0.479f, 2.689f, 3.56f), new(-50.5f, -6.1f, -15)), new(59, new(-0.28f, 2.63f, 3.555f), new(-50, -1.8f, -15))],
            [new(new(0.6f, 2.5f, 3.1f), Warm, 0.5f, 2.6f, new(0.05f, 1.2f, 2.45f), 27), new(new(-0.2f, 2.6f, 3.4f), Warm, 0.09f, 3, HasShadow: false)], Night, (film, t) => film.MariaOffers(t)),
        new(59.05, 1.25, 68.6, Place.Georg, [new(59, new(1.794f, 1.404f, 4.06f), new(19.3f, 198.8f, 0)),
            new(60.4, new(1.794f, 1.404f, 4.06f), new(19.3f, 198.8f, 0)), new(61.2, new(1.769f, 1.426f, 4.045f), new(17.3f, 202.2f, 0)),
            new(61.8, new(1.757f, 1.428f, 4.028f), new(16.7f, 205.2f, 0)), new(63, new(1.681f, 1.446f, 4.006f), new(14.2f, 216.3f, 0)),
            new(64, new(1.67f, 1.46f, 3.97f), new(11.4f, 226, 0)), new(65.2, new(1.7f, 1.49f, 3.96f), new(9.2f, 239.5f, 0)),
            new(66, new(1.76f, 1.52f, 4.03f), new(9, 249.7f, 0)), new(66.4, new(1.768f, 1.51f, 4.04f), new(9.7f, 253.3f, 0)),
            new(66.8, new(1.77f, 1.504f, 4.038f), new(10, 257.3f, 0)), new(67.2, new(1.77f, 1.502f, 4.035f), new(10, 261, 0)),
            new(67.6, new(1.77f, 1.5f, 4.032f), new(10, 264.3f, 0)), new(68, new(1.77f, 1.5f, 4.03f), new(10, 266.6f, 0)),
            new(68.4, new(1.77f, 1.5f, 4.03f), new(10, 269, 0)), new(68.8, new(1.77f, 1.5f, 4.03f), new(10, 270.2f, 0)),
            new(69.9, new(1.77f, 1.5f, 4.03f), new(10, 272.6f, 0))],
            // Fitted to the video: hers comes from the right of the camera, so that her hair cuts it off down the cheek, with a weaker one from the
            // left and two more on her body. His comes from the side and leaves the nose and the cheek dark. The seventh lights the bookcase.
            [new(new(1.087f, 1.773f, 3.832f), new(1, 0.62f, 0.36f), 0.85f, 12, new(1.9f, 1.66f, 4.84f), 11, 0.01f, Blur: 0.4f, ReachesSet: false),
            new(new(1.654f, 1.66f, 3.563f), new(1, 0.55f, 0.33f), 0.32f, 12, new(1.9f, 1.66f, 4.84f), 11, 0.01f, Blur: 0.4f, ReachesSet: false),
            new(new(2.056f, 2.578f, 3.539f), new(1, 0.556f, 0.354f), 0.4f, 12, new(1.9f, 1.5f, 4.84f), 20, 0.01f, ReachesHeads: false, Blur: 0.4f, ReachesSet: false),
            new(new(1.299f, 2.46f, 3.591f), new(1, 0.708f, 0.391f), 0.37f, 12, new(1.9f, 1.5f, 4.84f), 20, 0.01f, HasShadow: false, ReachesHeads: false, ReachesSet: false),
            new(new(1.235f, 1.8f, 3.093f), new(1, 0.657f, 0.429f), 0.52f, 12, new(2.45f, 1.62f, 4.08f), 17, 0.01f, Blur: 0.4f, ReachesSet: false),
            new(new(1.302f, 2.648f, 4.509f), new(1, 0.747f, 0.545f), 0.04f, 12, new(2.45f, 1.62f, 4.08f), 16, 0.01f, HasShadow: false, ReachesSet: false),
            new(new(2.2f, 1.9f, 5.1f), new(1, 0.747f, 0.545f), 0.3f, 12, new(2.45f, 1.62f, 4.08f), 16, 0.01f, HasShadow: false, ReachesSet: false),
            new(new(1.5f, 1.6f, 3.9f), Ember, 0.85f, 2.2f, new(2.55f, 1.3f, 4.95f), 21, HasShadow: false, ReachesHeads: false),
            new(new(2.75f, 0.8f, 4.55f), new Color(1, 0.76f, 0.58f), 0.75f, 2.6f, new(3.6f, 0.85f, 5), 50, HasShadow: false, ReachesHeads: false)], Night, (film, t) => film.MariaOffers(t)),
        new(69.9, 1.25, 77.95, Place.Town, [new(71.6, new(-144.46f, 15.37f, -6.16f), new(14.24f, -37f, 0)), new(73.2, new(-144.46f, 15.37f, -6.16f), new(12.94f, -36.2f, 0)),
            new(74.8, new(-144.46f, 15.37f, -6.16f), new(11.23f, -34.5f, 0)), new(76.4, new(-144.46f, 15.37f, -6.16f), new(9.34f, -32.6f, 0)),
            new(77.2, new(-144.46f, 15.37f, -6.16f), new(8.41f, -32f, 0)), new(78, new(-144.46f, 15.37f, -6.16f), new(8.1f, -31.5f, 0))],
            // Fitted to the video: from the camera, a little to his right, and one from behind. The house has a light of its own.
            [new(new(-144.977f, 15.722f, -5.663f), new(1, 0.62f, 0.52f), 0.2f, 12, new(-144, 16, -6.9f), 40, 0.01f, Blur: 0.4f, ReachesSet: false),
            new(new(-142.94f, 16.414f, -8.025f), new(0.8f, 1, 0.93f), 0.6f, 12, new(-144, 16, -6.9f), 40, 0.01f, HasShadow: false, ReachesSet: false),
            new(new(-137, 21, -14), new Color(0.88f, 0.78f, 0.8f), 0.85f, 26, HasShadow: false, ReachesHeads: false)], new Color(0.195f, 0.19f, 0.205f),
            (film, t) => film.BachelorLooks(t), HasSmoke: true, Fence: new(1.38f, -0.42f, -5.13f), FenceTurn: -61, OwnLamps: OnOurBachelor),
        new(79.2, 1.2, 83.2, Place.Town, [new(79.2, new(-135.05f, 14.95f, -5.8f), new(20.9f, 110.5f, 0)), new(80.4, new(-135.35f, 14.87f, -6.33f), new(21.1f, 112.7f, 0)),
            new(82, new(-135.95f, 14.8f, -7.17f), new(21.4f, 117, 0)), new(83.4, new(-136.28f, 14.75f, -7.75f), new(21.5f, 119.5f, 0)),
            new(84.35, new(-136.5f, 14.7f, -8.1f), new(21.6f, 121, 0))], OnHerHouse, Shade, Fence: new(-0.95f, 0.5f, 0.55f)),
        new(84.35, 1.2, Never, Place.Town, [new(84.9, new(-148.251f, 16.635f, -3.679f), new(22.3f, 144.9f, 0)), new(86, new(-148.247f, 16.576f, -3.624f), new(25.3f, 142.7f, 0)),
            new(88, new(-148.254f, 16.464f, -3.537f), new(32.2f, 137.5f, 0)), new(88.8, new(-148.236f, 16.438f, -3.509f), new(33.5f, 135.6f, 0))],
            // From behind on his right: his own shadow falls on the arm that knocks, and not on the door.
            [new(new(-149.4f, 18, -4.6f), new Color(1, 0.78f, 0.7f), 0.5f, 6, new(-148.9f, 15.9f, -2.3f), 42, Blur: 8, ReachesSet: false),
            new(new(-149.4f, 18, -4.6f), new Color(0.92f, 0.8f, 0.72f), 0.55f, 6, new(-148.9f, 15.9f, -2.3f), 42, HasShadow: false, ReachesHeads: false, ReachesBodies: false)], new Color(0.13f, 0.115f, 0.115f),
            (film, t) => film.BachelorKnocks(t)),
        new(88.88, 0, 94.6, Place.Eva, [new(88.9, new(-2.53f, 1.1f, -1.97f), new(2, 98.5f, 0)), new(89.4, new(-2.56f, 1.22f, -1.98f), new(2.8f, 100, 0)),
            new(90, new(-2.726f, 1.384f, -1.989f), new(4.8f, 103.6f, 0)), new(90.6, new(-2.824f, 1.613f, -2.022f), new(4.9f, 108.9f, 0)),
            new(91.3, new(-3, 1.86f, -2.1f), new(4.3f, 118, 0)), new(92, new(-3.118f, 2.101f, -2.166f), new(3, 126.4f, 0)), new(92.6, new(-3.13f, 2.193f, -2.262f), new(4, 131.8f, 0)), new(93, new(-3.13f, 2.24f, -2.33f), new(1.7f, 134.5f, 0)), new(93.92, new(-3.126f, 2.317f, -2.439f), new(-5.4f, 137.6f, 0)),
            new(95, new(-3.16f, 2.375f, -2.44f), new(-11, 138.2f, 0)), new(96.6, new(-3.16f, 2.38f, -2.44f), new(-11.3f, 138.2f, 0))],
            // Fitted to the video: the body from her right and above, which leaves the forearms dark, and the face from the front.
            [new(new(-3.127f, 2.524f, -2.419f), new(1, 0.76f, 0.46f), 0.56f, 12, new(-3.64f, 1.95f, -1.78f), 27, 0.01f, ReachesHeads: false, Bias: 0.06f, Blur: 0.4f, ReachesSet: false),
            new(new(-2.2f, 1.536f, -2.341f), new(1, 0.8f, 0.45f), 0.11f, 12, new(-3.64f, 1.95f, -1.78f), 40, 0.01f, HasShadow: false, ReachesHeads: false, ReachesSet: false),
            new(new(-2.6f, 2.85f, -3f), new(1, 0.72f, 0.56f), 0.5f, 12, new(-3.55f, 2.42f, -1.93f), 11, 0.01f, HasShadow: false, ReachesSet: false),
            new(new(-3.74f, 2.15f, -2.67f), new Color(1, 0.6f, 0.75f), 0.14f, 2.2f, new(-3.7f, 1.95f, -1.75f), 40, HasShadow: false),
            // The cloth and the wall behind her, which the video shows in the dark.
            new(new(-2.3f, 1.7f, -0.2f), new Color(1, 0.6f, 0.75f), 0.035f, 5, HasShadow: false, ReachesHeads: false, ReachesBodies: false),
            new(new(-3.6f, 2.3f, -2.6f), new Color(0.85f, 0.6f, 0.62f), 0.09f, 3.2f, HasShadow: false, ReachesHeads: false)], new Color(0.03f, 0.018f, 0.03f), (film, t) => film.EvaWelcomes(t))
    ];
}
