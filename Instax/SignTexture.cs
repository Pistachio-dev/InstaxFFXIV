using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Instax;

/// <summary>
/// Builds the texture for the "Sign Holding [Hum] [Mittens]" mod: the wooden left edge plus a print,
/// encoded the same way as the mod's own signs (1920x1236, BC3/DXT5, 9 mip levels) in the game's .tex format.
/// </summary>
public static class SignTexture
{
    private const uint TextureType2D = 0x00800000;
    private const uint FormatBc3 = 0x3431;
    private const int MipLevels = 9;

    public static string WoodPath => Path.Combine(Plugin.PluginInterface.AssemblyLocation.DirectoryName!, "Assets", "sign_wood.png");

    /// <summary>Writes the sign texture for a print to <paramref name="outputPath"/>.</summary>
    public static async Task BuildAsync(string printPath, string outputPath, CancellationToken ct)
    {
        using var wood = await Image.LoadAsync<Rgba32>(WoodPath, ct);
        using var print = await Image.LoadAsync<Rgba32>(printPath, ct);

        if (print.Height != wood.Height)
            print.Mutate(x => x.Resize(0, wood.Height));

        using var sign = new Image<Rgba32>(wood.Width + print.Width, wood.Height);
        sign.Mutate(x => x.DrawImage(wood, new Point(0, 0), 1f).DrawImage(print, new Point(wood.Width, 0), 1f));

        var pixels = new byte[sign.Width * sign.Height * 4];
        sign.CopyPixelDataTo(pixels);

        var encoder = new BcEncoder(CompressionFormat.Bc3);
        encoder.OutputOptions.GenerateMipMaps = true;
        encoder.OutputOptions.MaxMipMapLevel = MipLevels;
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.Options.IsParallel = true;

        var width = sign.Width;
        var height = sign.Height;
        var mips = await Task.Run(() => encoder.EncodeToRawBytes(pixels, width, height, PixelFormat.Rgba32), ct);

        await using var fs = File.Create(outputPath);
        WriteTex(fs, width, height, mips);
    }

    /// <summary>Game .tex/.atex: 80-byte header, then the surfaces of every mip level.</summary>
    private static void WriteTex(Stream stream, int width, int height, byte[][] mips)
    {
        var mipCount = Math.Min(mips.Length, 13);
        using var w = new BinaryWriter(stream);

        w.Write(TextureType2D);
        w.Write(FormatBc3);
        w.Write((ushort)width);
        w.Write((ushort)height);
        w.Write((ushort)1); // depth
        w.Write((byte)mipCount);
        w.Write((byte)0); // array size, as Penumbra writes it
        w.Write(0u); w.Write(1u); w.Write(2u); // LOD offsets

        var offset = 80u;
        for (var i = 0; i < 13; i++)
        {
            if (i < mipCount)
            {
                w.Write(offset);
                offset += (uint)mips[i].Length;
            }
            else
            {
                w.Write(0u);
            }
        }

        for (var i = 0; i < mipCount; i++)
            w.Write(mips[i]);
    }
}
