using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Instax;

/// <summary>
/// What happens after the game has saved a photo: find the file, make the print, slide it in, put it on the sign.
/// Heavy work runs on the thread pool; anything touching the game or Penumbra goes back to the framework thread.
/// </summary>
public sealed class PhotoPipeline : IDisposable
{
    private readonly PenumbraSign sign;
    private readonly PrintSlideWindow slide;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim signLock = new(1, 1);

    /// <summary>Set while a sign texture is being built.</summary>
    public bool SignBusy { get; private set; }

    public PhotoPipeline(PenumbraSign sign, PrintSlideWindow slide)
    {
        this.sign = sign;
        this.slide = slide;
    }

    /// <summary>Called on the framework thread right after the game captured the frame.</summary>
    public void OnPhotoCaptured(long timestampMs, DateTime pressedAt)
        => _ = Task.Run(() => ProcessAsync(timestampMs, pressedAt, cts.Token));

    private async Task ProcessAsync(long timestampMs, DateTime pressedAt, CancellationToken ct)
    {
        try
        {
            var screenshot = await ScreenshotLocator.WaitForFileAsync(timestampMs, pressedAt, ct);
            if (screenshot == null)
            {
                Plugin.Chat.PrintError("[instax] Couldn't find the saved screenshot, so no print was made.");
                return;
            }

            var takenAt = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).LocalDateTime;
            var print = await PhotoLibrary.CreatePrintAsync(screenshot, takenAt, Plugin.Config,ct);
            Plugin.Log.Info($"Print saved: {print} (from {screenshot})");

            if (Plugin.Config.ShowSlideIn)
                await Plugin.Framework.RunOnFrameworkThread(() => slide.Show(print));

            if (Plugin.Config.PutOnSign)
                await ShowOnSignAsync(print, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Processing the photo failed.");
            Plugin.Chat.PrintError("[instax] Something went wrong making the print. See /xllog.");
        }
    }

    /// <summary>Puts a print into the sign mod's "/photograph" option.</summary>
    public Task ShowOnSignAsync(string printPath) => ShowOnSignAsync(printPath, cts.Token);

    private async Task ShowOnSignAsync(string printPath, CancellationToken ct)
    {
        await signLock.WaitAsync(ct);
        SignBusy = true;
        try
        {
            string? problem = null;
            var texture = await Plugin.Framework.RunOnFrameworkThread(() => sign.NextTexturePath(out problem));
            if (texture == null)
            {
                if (!warnedSignUnavailable)
                {
                    warnedSignUnavailable = true;
                    Plugin.Chat.Print($"[instax] {problem}");
                }
                return;
            }

            await SignTexture.BuildAsync(printPath, texture, ct);
            var added = sign.PointOptionAt(texture);
            if (!await Plugin.Framework.RunOnFrameworkThread(sign.Reload))
            {
                Plugin.Chat.PrintError("[instax] Penumbra didn't reload the sign mod; the photo will show after you reload it in Penumbra.");
                return;
            }

            sign.DeleteOldTextures(texture);
            Plugin.Config.SignPrintPath = printPath;
            Plugin.Config.Save();

            if (added)
                Plugin.Chat.Print($"[instax] Added a \"{PenumbraSign.OptionName}\" option to \"{PenumbraSign.SignModName}\". Pick it in Penumbra to hold your photos up.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Plugin.Log.Error(ex, "Updating the sign mod failed.");
            Plugin.Chat.PrintError("[instax] Couldn't update the sign mod. See /xllog.");
        }
        finally
        {
            SignBusy = false;
            signLock.Release();
        }
    }

    private bool warnedSignUnavailable;

    public void Dispose()
    {
        cts.Cancel();
        cts.Dispose();
    }
}
