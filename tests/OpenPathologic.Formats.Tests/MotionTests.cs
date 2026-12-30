using System.Numerics;
using OpenPathologic.Formats.Motion;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class MotionTests
{
    internal static void Run(TestRunner runner)
    {
        runner.Test("hands: placement, weapons, clips and the tracks of the parts", () =>
        {
            HandModel hands = HandModel.Parse(Hands());
            Check(hands.GeometryName == "arms.mesh" && hands.Placement.Position == new Vector3(1, 2, 3) && hands.Weapons.Count == 2);
            Check(hands.Weapons[0] is { Name: "empty", Clips: ["idle"], Parts.Count: 0 });
            HandPart part = hands.Weapons[1].Parts.Single();
            Check(part.GeometryName == "gun.mesh" && part.Tracks.Count == 2 && part.Tracks["idle"].Count == 0);
            Check(part.Tracks["shot"] is [{ TimeSeconds: 0 }, { TimeSeconds: 0.5f }]);
        });
        runner.Test("hands: truncation, trailing bytes, key order and the unknown flag", () =>
        {
            byte[] data = Hands();
            for (int length = 0; length < data.Length; length++)
            {
                byte[] cut = data[..length];
                Throws<MalformedDataException>(() => HandModel.Parse(cut));
            }
            Throws<MalformedDataException>(() => HandModel.Parse([.. data, 0]));
            Throws<MalformedDataException>(() => HandModel.Parse(Hands(second: 0)));
            Throws<UnsupportedFormatException>(() => HandModel.Parse(Hands(flag: 1)));
        });
        runner.Test("skeleton: trajectory, displacement and ordinal bone tracks", () =>
        {
            byte[] data = Skeleton(false);
            SkeletalMotion motion = SkeletalMotion.Parse(data, out var actor);
            Check(actor.GeometryName == "body.mesh" && motion.Trajectory.Count == 2);
            Check(motion.Displacement == Vector3.UnitX && motion.Tracks.Count == 2);
            Check(motion.Tracks[0].BoneIndex == 0 && motion.Tracks[1].BoneIndex == 1);
            Check(motion.Tracks[1].Keys[1] == new BoneKey(2, new Quaternion(0, 0, 1, 0), new Vector3(2, 4, 6)));
        });
        runner.Test("skeleton: a figure with a separate head keeps where it goes", () =>
        {
            SkeletalMotion motion = SkeletalMotion.Parse(Skeleton(false, headBone: 1), out var actor);
            Check(motion.Trajectory.Count == 2 && motion.Tracks.Count == 2 && motion.Displacement == Vector3.UnitX);
            Check(actor.RecordType == 17 && actor.HeadTransform is { Scale: 1.25f, Bone: 1 } head && head.Affine == Matrix4x4.Identity);
            SkeletalMotion.Parse(Skeleton(false, headBone: 2), out actor);
            Check(actor.HeadTransform is { Bone: null });
        });
        runner.Test("skeleton: invalid later quaternion, translation, timing and count", () =>
        {
            ReadOnlySpan<int> offsets = [68, 32, 20, 4];
            foreach (int offset in offsets)
            {
                byte[] data = Skeleton(false);
                Array.Clear(data, data.Length - offset, 4);
                if (offset == 4) BitConverter.GetBytes(float.NaN).CopyTo(data, data.Length - offset);
                Throws<MalformedDataException>(() => SkeletalMotion.Parse(data, out _));
            }
            Throws<MalformedDataException>(() => SkeletalMotion.Parse([.. Skeleton(false), 0], out _));
        });
        runner.Test("skeleton: sparse idle group, reordered indices and optional triples", () =>
        {
            byte[] data = Skeleton(true);
            SkeletalMotion motion = SkeletalMotion.ParseIdle(data, 4)!;
            Check(motion.Trajectory.Count == 0 && motion.Tracks.Count == 2);
            Check(motion.Tracks[0].BoneIndex == 3 && motion.Tracks[1].BoneIndex == 1);
            Check(motion.Tracks[0].Keys[1].TimeSeconds == 1 && motion.Tracks[1].Keys[1].TimeSeconds == 2);
            data[5] = (byte)'x';
            Check(SkeletalMotion.ParseIdle(data, 4) == null);
        });
        runner.Test("skeleton: script group and clip names select mesh clips", () =>
        {
            byte[] data = Skeleton(true);
            var clips = SkeletalMotion.ParseClips(data, 4, "all");
            Check(clips.Count == 2 && clips["walk"].Tracks[1].BoneIndex == 1 && clips["idle"].Displacement == Vector3.UnitX);
            Check(clips["walk"].Tracks[0].Keys[1].TimeSeconds == 1 && clips["idle"].Tracks[1].Keys[1].TimeSeconds == 2);
            Check(SkeletalMotion.ParseClips(data, 4, "head").Count == 0 && SkeletalMotion.ParseClips([], 4, "all").Count == 0);
            // Rename idle to walk: name, flag, displacement and two 2-key tracks end the block.
            "walk"u8.CopyTo(data.AsSpan(data.Length - 2 * (4 + 64) - 12 - 1 - 4));
            Throws<MalformedDataException>(() => SkeletalMotion.ParseClips(data, 4, "all"));
        });
        runner.Test("skeleton: bounds, duplicate and invalid group members", () =>
        {
            byte[] data = Skeleton(true);
            for (int length = 1; length < data.Length; length++)
                Throws<MalformedDataException>(() => SkeletalMotion.ParseIdle(data.AsSpan(0, length), 4));
            Throws<MalformedDataException>(() => SkeletalMotion.ParseIdle([.. data, 0], 4));
            Throws<MalformedDataException>(() => SkeletalMotion.ParseIdle(data, 3));
            data[12] = 1;
            Throws<MalformedDataException>(() => SkeletalMotion.ParseIdle(data, 4));
            data[12] = 3;
            data[29] = 2;
            Throws<UnsupportedFormatException>(() => SkeletalMotion.ParseIdle(data, 4));
        });
        runner.Test("actor root: absolute time, interpolation and bounds", () =>
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(16);
            writer.Write("body.mesh");
            writer.Write(1);
            writer.Write(3);
            ReadOnlySpan<float> times = [0, 1, 3];
            foreach (float time in times)
                foreach (float value in new[] { time, 0, 0, 0, 1, time, -2, 4 }) writer.Write(value);
            writer.Write(new byte[12]);
            writer.Write(1);
            writer.Write(new byte[32]);
            byte[] bytes = stream.ToArray();
            RootMotion track = RootMotion.Parse(bytes, out var actor);
            Check(actor.RecordType == 16 && track.PositionAt(2) == new Vector3(2, -2, 4));
            Check(track.PositionAt(-1).X == 0 && track.PositionAt(5).X == 3);
            Throws<MalformedDataException>(() => RootMotion.Parse(bytes.AsSpan()[..^1], out _));
            Array.Clear(bytes, 4 + 10 + 8 + 32, 4);
            Throws<MalformedDataException>(() => RootMotion.Parse(bytes, out _));
        });
        runner.Test("camera: little-endian XYZ and XYZW, cumulative intervals", () =>
        {
            CameraMotion motion = CameraMotion.Parse(Keys(0, 0.25f, 0.125f));
            Check(motion.Keys.Count == 3 && motion.Keys[0].TimeSeconds == 0 && motion.Keys[2].TimeSeconds == 0.375);
            Check(motion.Keys[1].Position == new Vector3(-5, 2, 7) && motion.Keys[1].Rotation == new Quaternion(0, 1, 0, 0));
        });
        runner.Test("camera: empty, truncated, over limit and invalid times", () =>
        {
            Throws<MalformedDataException>(() => CameraMotion.Parse([]));
            Throws<MalformedDataException>(() => CameraMotion.Parse(Keys(0).AsSpan()[..^1]));
            Throws<UnsupportedFormatException>(() => CameraMotion.Parse(new byte[CameraMotion.MaxSize + 32]));
            Throws<MalformedDataException>(() => CameraMotion.Parse(Keys(1)));
            Throws<MalformedDataException>(() => CameraMotion.Parse(Keys(0, 0)));
            Throws<MalformedDataException>(() => CameraMotion.Parse(Keys(0, -1)));
        });
        runner.Test("camera: non-finite fields and non-unit rotation", () =>
        {
            ReadOnlySpan<int> offsets = [0, 4, 28];
            foreach (int offset in offsets)
            {
                byte[] bytes = Keys(0);
                BitConverter.GetBytes(float.NaN).CopyTo(bytes, offset);
                Throws<MalformedDataException>(() => CameraMotion.Parse(bytes));
            }
            Throws<MalformedDataException>(() => CameraMotion.Parse(new byte[32]));
        });
    }

    private static byte[] Skeleton(bool embedded, int? headBone = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        if (embedded)
        {
            writer.Write(1);
            writer.Write("all");
            writer.Write(2);
            writer.Write(3);
            writer.Write(1);
            writer.Write(2);
            writer.Write("walk");
            writer.Write((byte)1);
            writer.Write(new byte[12]);
            Track(1);
            Track(1);
            writer.Write(1);
            writer.Write(new byte[12]);
            writer.Write("idle");
            writer.Write((byte)0);
        }
        else
        {
            writer.Write(headBone == null ? 16 : 17);
            writer.Write("body.mesh");
            writer.Write(2);
            if (headBone is { } bone)
            {
                foreach (float value in new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1.25f }) writer.Write(value);
                writer.Write(bone);
            }
            Track(1);
        }
        writer.Write(1f);
        writer.Write(0f);
        writer.Write(0f);
        Track(1);
        Track(2);
        return stream.ToArray();

        void Track(float end)
        {
            writer.Write(2);
            foreach (float value in new[] { 0f, 0, 0, 0, 1, 0, 0, 0, end, 0, 0, 1, 0, end, 4, 6 })
                writer.Write(value);
        }
    }

    private static byte[] Hands(float second = 0.5f, byte flag = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        Pose();
        writer.Write("arms.mesh");
        writer.Write(2);
        writer.Write("empty");
        writer.Write(1);
        writer.Write("idle");
        writer.Write(0);
        writer.Write("gun");
        writer.Write(2);
        writer.Write("idle");
        writer.Write("shot");
        writer.Write(1);
        writer.Write("gun.mesh");
        Pose();
        writer.Write(0);
        writer.Write((byte)0);
        writer.Write(2);
        writer.Write(0f);
        Pose();
        writer.Write(second);
        Pose();
        writer.Write(flag);
        return stream.ToArray();

        void Pose()
        {
            foreach (float value in new[] { 0f, 0, 0, 1, 1, 2, 3 }) writer.Write(value);
        }
    }

    private static byte[] Keys(params float[] intervals)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (float delta in intervals)
            foreach (float value in new[] { delta, -5, 2, 7, 0, 1, 0, 0 }) writer.Write(value);
        return stream.ToArray();
    }
}
