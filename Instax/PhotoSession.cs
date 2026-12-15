using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Photo;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Instax;

/// <summary>
/// One photo: wait for the pose, move the camera to the eyes, hide UI, take the game's own screenshot, restore.
/// Driven from Framework.Update.
/// </summary>
public sealed unsafe class PhotoSession : IDisposable
{
    private const UiFlags HiddenUi =
        UiFlags.Hud | UiFlags.Nameplates | UiFlags.Chat |
        UiFlags.ActionBars | UiFlags.TargetInfo;

    private const double ShotTimeoutSeconds = 5;
    private const double SettleTimeoutSeconds = 2;
    private const double AcceptTimeoutSeconds = 1;

    private enum State { Idle, WaitingForPose, Settling, Pressing, Shooting, Restoring }

    /// <summary>Raised on the framework thread once the game has captured a photo: (screenshot timestamp ms, when we pressed).</summary>
    public event Action<long, DateTime>? PhotoCaptured;

    private DateTime pressedAt;

    private readonly EyeCamera eyeCamera;
    private readonly ScreenshotKey screenshotKey;
    private State state = State.Idle;
    private double timer;
    private bool uiHiddenByUs;

    // The server info bar ("_DTR", where Dalamud's entries live) isn't covered by the game's UI toggle.
    private const string ServerInfoBarAddon = "_DTR";
    private bool dtrHiddenByUs;
    private int restoreFrames;

    public PhotoSession(EyeCamera eyeCamera, ScreenshotKey screenshotKey)
    {
        this.eyeCamera = eyeCamera;
        this.screenshotKey = screenshotKey;
    }

    public bool Busy => state != State.Idle;

    public void Start(float delaySeconds)
    {
        if (Busy)
            return;

        if (ScreenShotPending)
        {
            Plugin.Chat.PrintError("[instax] The game still has an unfinished screenshot queued. Restart the game if this keeps happening.");
            return;
        }

        timer = Math.Max(0, delaySeconds);
        state = State.WaitingForPose;
    }

    public void Update(IFramework framework)
    {
        if (state == State.Idle)
            return;

        try
        {
            Step(framework.UpdateDelta.TotalSeconds);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Photo failed.");
            Finish();
        }
    }

    private void Step(double dt)
    {
        // Something (e.g. Dalamud's bar update) may make it visible again mid-shot: keep it hidden.
        if (dtrHiddenByUs)
            SetServerInfoBarVisible(false);

        switch (state)
        {
            case State.WaitingForPose:
                timer -= dt;
                if (timer > 0)
                    return;

                if (!EyeCamera.TryGetEyePose(out var eye, out var dir))
                {
                    Plugin.Chat.PrintError("[instax] Could not find your character's eyes; no photo taken.");
                    Finish();
                    return;
                }

                Plugin.Log.Info($"Eye camera: eye={eye} dir={dir} player={Plugin.Objects.LocalPlayer?.Position}");

                HideUi();
                eyeCamera.ResetFrameCount();
                eyeCamera.Active = true;
                timer = SettleTimeoutSeconds;
                state = State.Settling;
                return;

            case State.Settling:
                // Let a few frames render from the eyes (and the UI disappear) before the shutter.
                if (eyeCamera.AppliedFrames < Math.Max(1, Plugin.Config.SettleFrames))
                {
                    timer -= dt;
                    if (!eyeCamera.Active || timer <= 0)
                    {
                        Plugin.Chat.PrintError("[instax] Could not move the camera to your eyes; no photo taken. See /xllog.");
                        Finish();
                    }
                    return;
                }

                // Press the game's own screenshot key; the game schedules the shot itself.
                screenshotKey.Pressing = true;
                pressedAt = DateTime.Now;
                timer = AcceptTimeoutSeconds;
                state = State.Pressing;
                return;

            case State.Pressing:
                timer -= dt;
                if (ScreenShotPending)
                {
                    // The game accepted the key press and queued the screenshot.
                    screenshotKey.Pressing = false;
                    timer = ShotTimeoutSeconds;
                    state = State.Shooting;
                    return;
                }

                if (timer <= 0)
                {
                    Plugin.Chat.PrintError("[instax] The game did not take a screenshot (it may not allow screenshots right now).");
                    Finish();
                }
                return;

            case State.Shooting:
                // ScreenShotRequested drops back to false once the frame has been captured.
                timer -= dt;
                if (ScreenShotPending)
                {
                    if (timer <= 0)
                    {
                        Plugin.Log.Warning("Screenshot did not finish in time.");
                        Finish();
                    }
                    return;
                }

                eyeCamera.Active = false;
                restoreFrames = 1;
                state = State.Restoring;

                var shot = ScreenShot.Instance();
                if (shot != null && shot->ScreenShotResult == ScreenShot.ScreenShotResultCode.Success)
                    PhotoCaptured?.Invoke(shot->ScreenShotTimestamp, pressedAt);
                return;

            case State.Restoring:
                // Give the normal camera a frame before the UI comes back, so it doesn't flash at the eye view.
                if (restoreFrames-- > 0)
                    return;
                Finish();
                return;
        }
    }

    private static bool ScreenShotPending
    {
        get
        {
            var shot = ScreenShot.Instance();
            return shot != null && shot->ScreenShotRequested;
        }
    }

    private void HideUi()
    {
        if (!Plugin.Config.HideUi)
            return;

        if (SetServerInfoBarVisible(false))
            dtrHiddenByUs = true;

        if (Plugin.GameGui.GameUiHidden)
            return;

        var ui = UIModule.Instance();
        if (ui == null)
            return;

        ui->ToggleUi(HiddenUi, false);
        uiHiddenByUs = true;
    }

    private void RestoreUi()
    {
        if (dtrHiddenByUs)
        {
            dtrHiddenByUs = false;
            SetServerInfoBarVisible(true);
        }

        if (!uiHiddenByUs)
            return;

        uiHiddenByUs = false;
        var ui = UIModule.Instance();
        if (ui != null)
            ui->ToggleUi(HiddenUi, true);
    }

    private void Finish()
    {
        screenshotKey.Pressing = false;
        eyeCamera.Active = false;
        RestoreUi();
        state = State.Idle;
    }

    public void Dispose() => Finish();

    /// <summary>Shows or hides the server info bar. Returns true if it was visible before hiding (i.e. we changed it).</summary>
    private static bool SetServerInfoBarVisible(bool visible)
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(ServerInfoBarAddon, 1).Address;
        if (addon == null)
            return false;

        var wasVisible = addon->IsVisible;
        if (wasVisible != visible)
            addon->IsVisible = visible;
        return !visible && wasVisible;
    }
}
