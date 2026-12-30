using System.Runtime.InteropServices;
using Godot;

namespace OpenPathologic.Godot;

/// <summary>Reads the sound of a video of the original (WMV) with the Media Foundation of Windows, which every desktop edition but N
/// carries. Elsewhere there is no sound. Thread-safe.</summary>
internal static class WindowsAudio
{
    private const uint AllStreams = 0xFFFFFFFE, FirstAudioStream = 0xFFFFFFFD, EndOfStream = 2, Version = 0x00020070;
    private const int MaxBytes = 64 * 1024 * 1024;
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
        BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");

    /// <summary>The whole sound of the file, or null when this system cannot read it.</summary>
    internal static AudioStreamWav? Load(string path)
    {
        string video = Path.GetDirectoryName(path)!;
        if (!OperatingSystem.IsWindows() || !Formats.Vfs.ResourceLog.FileExists(Path.GetDirectoryName(video)!, $"Video/{Path.GetFileName(path)}")) return null;
        try
        {
            Check(MFStartup(Version, 0));
            try { return Read(path); }
            finally { _ = MFShutdown(); }
        }
        catch (Exception error) when (error is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            GD.Print($"video_sound file={Path.GetFileName(path)} failed={error.GetType().Name} {error.HResult:X8}");
            return null;
        }
    }

    // The interfaces are called by their place in the table of each object (mfobjects.h, mfreadwrite.h).
    private static AudioStreamWav Read(string path)
    {
        IntPtr reader = IntPtr.Zero, wanted = IntPtr.Zero, given = IntPtr.Zero;
        try
        {
            Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader));
            Check(MFCreateMediaType(out wanted));
            Check(Method<SetGuid>(wanted, 24)(wanted, MajorType, Audio));
            Check(Method<SetGuid>(wanted, 24)(wanted, Subtype, Pcm));
            Check(Method<SetNumber>(wanted, 21)(wanted, BitsPerSample, 16));
            Check(Method<SelectStream>(reader, 4)(reader, AllStreams, 0));
            Check(Method<SelectStream>(reader, 4)(reader, FirstAudioStream, 1));
            Check(Method<SetMediaType>(reader, 7)(reader, FirstAudioStream, IntPtr.Zero, wanted));
            Check(Method<GetMediaType>(reader, 6)(reader, FirstAudioStream, out given));
            Check(Method<GetNumber>(given, 7)(given, Rate, out uint rate));
            Check(Method<GetNumber>(given, 7)(given, Channels, out uint channels));
            using var data = new MemoryStream();
            var read = Method<ReadSample>(reader, 9);
            while (true)
            {
                Check(read(reader, FirstAudioStream, 0, out _, out uint flags, out _, out IntPtr sample));
                if (sample != IntPtr.Zero)
                {
                    try { Append(sample, data); }
                    finally { Marshal.Release(sample); }
                }
                if ((flags & EndOfStream) != 0 || data.Length > MaxBytes) break;
            }
            return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = (int)rate, Stereo = channels == 2, Data = data.ToArray() };
        }
        finally
        {
            foreach (IntPtr each in new[] { given, wanted, reader })
                if (each != IntPtr.Zero) Marshal.Release(each);
        }
    }

    private static void Append(IntPtr sample, MemoryStream data)
    {
        Check(Method<GetBuffer>(sample, 41)(sample, out IntPtr buffer));
        try
        {
            Check(Method<Lock>(buffer, 3)(buffer, out IntPtr bytes, out _, out uint length));
            var part = new byte[length];
            Marshal.Copy(bytes, part, 0, part.Length);
            Check(Method<Unlock>(buffer, 4)(buffer));
            data.Write(part);
        }
        finally { Marshal.Release(buffer); }
    }

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private delegate int SetGuid(IntPtr self, in Guid key, in Guid value);
    private delegate int SetNumber(IntPtr self, in Guid key, uint value);
    private delegate int GetNumber(IntPtr self, in Guid key, out uint value);
    private delegate int SelectStream(IntPtr self, uint stream, int selected);
    private delegate int SetMediaType(IntPtr self, uint stream, IntPtr reserved, IntPtr type);
    private delegate int GetMediaType(IntPtr self, uint stream, out IntPtr type);
    private delegate int ReadSample(IntPtr self, uint stream, uint control, out uint actual, out uint flags, out long time, out IntPtr sample);
    private delegate int GetBuffer(IntPtr self, out IntPtr buffer);
    private delegate int Lock(IntPtr self, out IntPtr bytes, out uint max, out uint length);
    private delegate int Unlock(IntPtr self);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);
}
