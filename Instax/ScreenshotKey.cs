using System;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.Input;

namespace Instax;

/// <summary>
/// Makes the game believe its own screenshot keybind was pressed, so the game takes the screenshot
/// through its normal path (cooldown, file naming, folder, format, "screenshot saved" message).
///
/// The game's UI update checks InputData.IsInputIdPressed(KEY_SCREENSHOT) every frame and, when true,
/// calls ScreenShot.ScheduleScreenShot with its own completion callback.
/// </summary>
public sealed unsafe class ScreenshotKey : IDisposable
{
    // Native bools are 1 byte (only AL is meaningful); a managed bool would be marshalled as a 4-byte BOOL
    // and read garbage from the upper bits of EAX. Use byte for every native bool return.
    private delegate byte IsInputIdPressedDelegate(InputData* inputData, int inputId);

    private readonly Hook<IsInputIdPressedDelegate> hook;

    /// <summary>While true, KEY_SCREENSHOT reads as pressed.</summary>
    public bool Pressing { get; set; }

    public ScreenshotKey()
    {
        hook = Plugin.Interop.HookFromAddress<IsInputIdPressedDelegate>(
            (nint)InputData.MemberFunctionPointers.IsInputIdPressed, Detour);
        hook.Enable();
    }

    private byte Detour(InputData* inputData, int inputId)
    {
        if (Pressing && inputId == (int)InputId.KEY_SCREENSHOT)
            return 1;

        return hook.Original(inputData, inputId);
    }

    public void Dispose()
    {
        Pressing = false;
        hook.Dispose();
    }
}
