using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Instax;

/// <summary>
/// Turns screenshots into instant-photo prints (white frame, thicker bottom edge) and keeps them in the plugin's config folder.
/// </summary>
public static class PhotoLibrary
{
    // Print size matches the photo area of the sign texture (1920 wide minus the 425 px wooden edge).
    public const int PrintWidth = 1495;
    public const int PrintHeight = 1236;
    public const int SideBorderPx = 55;
    public const int TopBorderPx = 55;
    public const int BottomBorderPx = 170;
    private const int SideBorder = SideBorderPx;
    private const int TopBorder = TopBorderPx;
    private const int BottomBorder = BottomBorderPx;

    /// <summary>Bumped whenever prints are added or removed, so the gallery knows to re-list.</summary>
    public static int Version;

    private static readonly Rgba32 PaperColor = new(250, 249, 244);

    public static string PrintsDirectory => Directory.CreateDirectory(
        Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "Prints")).FullName;

    /// <summary>All prints, newest first.</summary>
    public static List<string> ListPrints()
        => new DirectoryInfo(PrintsDirectory)
            .EnumerateFiles("photo_*.png")
            .OrderByDescending(f => f.Name, StringComparer.Ordinal) // names are sortable timestamps
            .Select(f => f.FullName)
            .ToList();

    /// <summary>Builds a print from a screenshot file and saves it. Returns the print's path.</summary>
    public static async Task<string> CreatePrintAsync(string screenshotPath, DateTime takenAt, Configuration config,CancellationToken ct)
    {
        using var photo = await Image.LoadAsync<Rgba32>(screenshotPath, ct);

        var inner = new Size(PrintWidth - SideBorder * 2, PrintHeight - TopBorder - BottomBorder);
        photo.Mutate(x => x.Resize(new ResizeOptions
        {
            Size = inner,
            Mode = ResizeMode.Crop, // fill the frame, cropping the sides of wide screenshots
            Position = AnchorPositionMode.Center,
        }));
        photo.Mutate(x => x.Brightness(config.BrightnessFactor));

        using var print = new Image<Rgba32>(PrintWidth, PrintHeight, PaperColor);
        print.Mutate(x => x.DrawImage(photo, new Point(SideBorder, TopBorder), 1f));

        var path = Path.Combine(PrintsDirectory, $"photo_{takenAt:yyyyMMdd_HHmmss_fff}.png");
        await print.SaveAsPngAsync(path, ct);
        Interlocked.Increment(ref Version);
        return path;
    }

    /// <summary>Sends a print to the Recycle Bin.</summary>
    public static void Delete(string printPath)
    {
        if (!File.Exists(printPath))
            return;

        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            printPath,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        Interlocked.Increment(ref Version);
    }
}
