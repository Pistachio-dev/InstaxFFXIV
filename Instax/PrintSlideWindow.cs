using System;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Serilog;

namespace Instax;

/// <summary>
/// The fresh print slides down from the top of the screen and "develops" (the photo fades in from white),
/// stays for a few seconds, then slides back up.
/// </summary>
public sealed class PrintSlideWindow : Window
{
    private const float SlideInDelayInSeconds = 0.9f; // seconds after the emote before the slide starts
    private const float SlideInSeconds = 3.5f;
    private const float DevelopSeconds = 2.8f;
    private const float HoldSeconds = 4.0f;
    private const float SlideOutSeconds = 0.6f;
    private const float LeftMargin = 40f;

    private readonly Stopwatch clock = new();
    private string? printPath;

    public PrintSlideWindow() : base("###instaxPrint",
        ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav, true)
    {
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        IsOpen = false;
    }

    public void Show(string path)
    {
        printPath = path;
        clock.Reset(); // starts once the texture is loaded
        IsOpen = true;
    }

    public override void PreDraw()
    {
        var size = PrintSize();
        var t = (float)clock.Elapsed.TotalSeconds;

        float visible; // 0 = hidden above the screen, 1 = fully down
        if (t < SlideInDelayInSeconds)
        {
            visible = -1f;
        }
        else if (t < SlideInSeconds + SlideInDelayInSeconds)
            visible = EaseOut((t - SlideInDelayInSeconds) / SlideInSeconds);
        else if (t < SlideInDelayInSeconds + SlideInSeconds + DevelopSeconds + HoldSeconds)
            visible = 1f;
        else            
            visible = 1f - EaseIn(Math.Min(1f, (t - SlideInDelayInSeconds - SlideInSeconds - DevelopSeconds - HoldSeconds) / SlideOutSeconds));

        var viewport = ImGui.GetMainViewport();
        Position = viewport.Pos + new Vector2(LeftMargin * ImGuiHelpers.GlobalScale, -size.Y + size.Y * visible);
        PositionCondition = ImGuiCond.Always;
        Size = size + ImGui.GetStyle().WindowPadding * 2;
        SizeCondition = ImGuiCond.Always;
    }

    public override void Draw()
    {
        if (printPath == null)
        {
            IsOpen = false;
            return;
        }

        var wrap = Plugin.Textures.GetFromFile(printPath).GetWrapOrDefault();
        if (wrap == null)
            return; // still loading

        if (!clock.IsRunning)
            clock.Start();

        var t = (float)clock.Elapsed.TotalSeconds;
        if (t > SlideInDelayInSeconds + SlideInSeconds + DevelopSeconds + HoldSeconds + SlideOutSeconds)
        {
            IsOpen = false;
            clock.Reset();
            return;
        }

        var size = PrintSize();
        var topLeft = ImGui.GetCursorScreenPos();
        ImGui.Image(wrap.Handle, size);

        // Developing: a white veil over the photo area that fades away.
        var develop = Math.Clamp((t - SlideInSeconds * 0.5f) / DevelopSeconds, 0f, 1f);
        var veil = 1f - develop * develop * (3 - 2 * develop);
        if (veil > 0.001f)
        {
            var scale = size.X / PhotoLibrary.PrintWidth;
            var min = topLeft + new Vector2(PhotoLibrary.SideBorderPx, PhotoLibrary.TopBorderPx) * scale;
            var max = topLeft + new Vector2(PhotoLibrary.PrintWidth - PhotoLibrary.SideBorderPx, PhotoLibrary.PrintHeight - PhotoLibrary.BottomBorderPx) * scale;
            var color = ImGui.GetColorU32(new Vector4(0.98f, 0.98f, 0.96f, veil));
            ImGui.GetWindowDrawList().AddRectFilled(min, max, color);
        }
    }

    private static Vector2 PrintSize()
    {
        var height = Plugin.Config.SlideInHeight * ImGuiHelpers.GlobalScale;
        return new Vector2(height * PhotoLibrary.PrintWidth / PhotoLibrary.PrintHeight, height);
    }

    private static float EaseOut(float x) => 1f - MathF.Pow(1f - Math.Clamp(x, 0f, 1f), 3);
    private static float EaseIn(float x) => MathF.Pow(Math.Clamp(x, 0f, 1f), 3);
}
