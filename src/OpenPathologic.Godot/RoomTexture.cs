using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Textures;

namespace OpenPathologic.Godot;

internal static class RoomTexture
{
    internal static StandardMaterial3D Material((ImageTexture Texture, bool HasTransparentTexels)? texture)
    {
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
            TextureRepeat = true,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            AlbedoTexture = texture?.Texture
        };
        if (texture is { HasTransparentTexels: true })
        {
            // Without the test, transparent DXT1 texels render black and opaque.
            material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
            material.AlphaScissorThreshold = 0.5f;
        }
        return material;
    }

    // Same 2D policy as GodotTextureCheck. Partial compressed chains cannot
    // be uploaded as complete mipmaps, so keep only the original top level.
    // HasTransparentTexels: the decoded top level has alpha below one. In DXT1 that means
    // punch-through texels, which ENG-31b found only in alpha-tested "#" textures.
    internal static (ImageTexture Texture, bool HasTransparentTexels) Load(ReadOnlySpan<byte> bytes)
    {
        (Image image, bool hasTransparentTexels) = Decode(bytes);
        using (image) return (Upload(image), hasTransparentTexels);
    }

    internal static ImageTexture Upload(Image image) => ImageTexture.CreateFromImage(image)
        ?? throw new UnsupportedFormatException("Godot could not create the texture.");

    /// <summary>Reads a picture without giving it to the graphics card, so any thread can do it. The caller disposes the image.</summary>
    internal static (Image Image, bool HasTransparentTexels) Decode(ReadOnlySpan<byte> bytes)
    {
        DdsInfo info = DdsHeader.Inspect(bytes, bytes.Length);
        if (info.FaceCount != 1 || info.TrailingSize != 0)
            throw new UnsupportedFormatException("Expected an exact 2D DDS payload.");
        Image image = LoadImage(bytes, info);
        try
        {
            if (image.GetWidth() != info.Width || image.GetHeight() != info.Height ||
                image.GetMipmapCount() + 1 != (info.HasPartialMipChain ? 1 : info.MipLevelCount))
                throw new UnsupportedFormatException("Godot rejected the DDS image layout.");
            // Godot reports no alpha for compressed data, so inspect a decoded copy.
            using var decoded = (Image)image.Duplicate();
            decoded.ClearMipmaps();
            if (decoded.IsCompressed() && decoded.Decompress() != Error.Ok)
                throw new UnsupportedFormatException("Godot could not decode the texture.");
            return (image, decoded.DetectAlpha() != Image.AlphaMode.None);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static Image LoadImage(ReadOnlySpan<byte> bytes, DdsInfo info)
    {
        if (info.FourCC == null)
        {
            var image = new Image();
            if (image.LoadDdsFromBuffer(bytes) == Error.Ok) return image;
            image.Dispose();
            throw new UnsupportedFormatException("Godot rejected the DDS buffer.");
        }
        Image.Format format = info.FourCC switch
        {
            "DXT1" => Image.Format.Dxt1,
            "DXT3" => Image.Format.Dxt3,
            "DXT5" => Image.Format.Dxt5,
            _ => throw new UnsupportedFormatException("Unsupported DDS compression.")
        };
        ReadOnlySpan<byte> data = bytes[DdsHeader.HeaderSize..];
        if (info.HasPartialMipChain) data = data[..(int)info.TopLevelSize];
        return Image.CreateFromData((int)info.Width, (int)info.Height,
            !info.HasPartialMipChain && info.MipLevelCount > 1, format, data);
    }
}
