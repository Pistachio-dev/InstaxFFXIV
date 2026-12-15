using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Config;

namespace Instax;

/// <summary>
/// Finds the file the game wrote for a screenshot. The game names files
/// ffxiv_DDMMYYYY_HHMMSS_mmm.ext (local time of the screenshot timestamp) in the ScreenShotDir folder.
/// </summary>
public static class ScreenshotLocator
{
    private static readonly string DefaultDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "My Games", "FINAL FANTASY XIV - A Realm Reborn", "screenshots");

    public static string ScreenshotDirectory
    {
        get
        {
            if (Plugin.GameConfig.TryGet(SystemConfigOption.ScreenShotDir, out string dir) && !string.IsNullOrWhiteSpace(dir))
                return dir.Trim('"');
            return DefaultDir;
        }
    }

    /// <summary>
    /// Waits for the screenshot file to exist and to be fully written.
    /// </summary>
    /// <param name="timestampMs">ScreenShot.ScreenShotTimestamp (Unix milliseconds).</param>
    /// <param name="requestedAt">When we pressed the shutter; used as a fallback match.</param>
    public static async Task<string?> WaitForFileAsync(long timestampMs, DateTime requestedAt, CancellationToken ct)
    {
        var dir = ScreenshotDirectory;
        var local = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).LocalDateTime;
        var expectedStem = $"ffxiv_{local:ddMMyyyy}_{local:HHmmss}_{local:fff}";

        for (var attempt = 0; attempt < 75; attempt++) // ~15 s
        {
            ct.ThrowIfCancellationRequested();

            var path = Find(dir, expectedStem, requestedAt);
            if (path != null && IsReadable(path))
                return path;

            await Task.Delay(200, ct);
        }

        Plugin.Log.Warning($"Screenshot file not found in {dir} (expected {expectedStem}.*).");
        return null;
    }

    private static string? Find(string dir, string expectedStem, DateTime requestedAt)
    {
        if (!Directory.Exists(dir))
            return null;

        var exact = Directory.EnumerateFiles(dir, expectedStem + ".*").FirstOrDefault();
        if (exact != null)
            return exact;

        // Fallback: newest game screenshot written after we pressed the shutter.
        return new DirectoryInfo(dir)
            .EnumerateFiles("ffxiv_*.*")
            .Where(f => f.LastWriteTime >= requestedAt.AddSeconds(-2))
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => f.FullName)
            .FirstOrDefault();
    }

    private static bool IsReadable(string path)
    {
        try
        {
            using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return new FileInfo(path).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
