using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Textures;
using System.IO;

namespace GodotTextureCheck;

internal static class DdsImage
{
    // The one observed cube stores six single-level BGRX faces. Keep DDS order.
    internal static Cubemap LoadCube(ReadOnlySpan<byte> bytes, DdsInfo info)
    {
        if (info.FaceCount != 6 || info.PixelFormat != "BGRX8" || info.MipLevelCount != 1 ||
            info.TrailingSize != 0 || bytes.Length != info.RequiredSize)
            throw new UnsupportedFormatException("Unsupported cube layout.");

        var faces = new Godot.Collections.Array<Image>();
        try
        {
            int faceSize = checked((int)info.TopLevelSize);
            byte[] rgba = new byte[faceSize];
            for (int face = 0; face < 6; face++)
            {
                ReadOnlySpan<byte> data = bytes.Slice(DdsHeader.HeaderSize + face * faceSize, faceSize);
                for (int i = 0; i < faceSize; i += 4)
                {
                    rgba[i] = data[i + 2];
                    rgba[i + 1] = data[i + 1];
                    rgba[i + 2] = data[i];
                    rgba[i + 3] = 255;
                }
                faces.Add(Image.CreateFromData((int)info.Width, (int)info.Height, false,
                    Image.Format.Rgba8, rgba));
            }
            var cube = new Cubemap();
            if (cube.CreateFromImages(faces) == Error.Ok) return cube;
            cube.Dispose();
            throw new InvalidOperationException("Godot rejected the cube faces.");
        }
        finally
        {
            foreach (Image face in faces) face.Dispose();
        }
    }

    // Return a caller-owned image. Use only on the local diagnostic samples.
    internal static Image Load(ReadOnlySpan<byte> bytes, out DdsInfo info)
    {
        info = DdsHeader.Inspect(bytes, bytes.Length);
        if (info.FaceCount != 1 || info.TrailingSize != 0)
            throw new UnsupportedFormatException("Expected a single, exact 2D DDS payload.");
        Image image;
        if (info.FourCC != null)
        {
            // Godot expects all mips down to 1x1. Preserve the top level without
            // inventing missing data or editing the original DDS header.
            Image.Format format = info.FourCC switch
            {
                "DXT1" => Image.Format.Dxt1,
                "DXT3" => Image.Format.Dxt3,
                "DXT5" => Image.Format.Dxt5,
                _ => throw new UnsupportedFormatException("Unsupported compressed layout.")
            };
            ReadOnlySpan<byte> data = bytes[DdsHeader.HeaderSize..];
            if (info.HasPartialMipChain)
                data = data[..checked((int)info.TopLevelSize)];
            image = Image.CreateFromData((int)info.Width, (int)info.Height,
                !info.HasPartialMipChain && info.MipLevelCount > 1, format, data);
        }
        else
        {
            image = new Image();
            if (image.LoadDdsFromBuffer(bytes) != Error.Ok)
            {
                image.Dispose();
                throw new InvalidOperationException("Godot rejected the DDS buffer.");
            }
        }
        if (image == null || image.GetWidth() != info.Width || image.GetHeight() != info.Height ||
            image.GetMipmapCount() + 1 != (info.HasPartialMipChain ? 1 : info.MipLevelCount))
        {
            image?.Dispose();
            throw new InvalidOperationException("Godot size or mip count mismatch.");
        }
        return image;
    }
}
