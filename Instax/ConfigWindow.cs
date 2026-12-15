using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Instax;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;

    public ConfigWindow(Plugin plugin) : base("Instax###InstaxConfig", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 0) };
    }

    public override void Draw()
    {
        var cfg = Plugin.Config;
        var changed = false;

        var enabled = cfg.Enabled;
        if (ImGui.Checkbox("Take a photo when I use /photograph", ref enabled)) { cfg.Enabled = enabled; changed = true; }

        if (plugin.PhotographEmoteIds.Length == 0)
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "The /photograph emote was not found in game data.");

        ImGui.Separator();

        var delay = cfg.ShutterDelay;
        if (ImGui.SliderFloat("Shutter delay (s)", ref delay, 0f, 8f, "%.3f")) { cfg.ShutterDelay = delay; changed = true; }
        ImGui.SameLine();
        if (ImGui.SmallButton("Reset")) { cfg.ShutterDelay = Configuration.PhotographClickDelay; changed = true; }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{Configuration.PhotographClickDelay:0.000} s: when the /photograph emote's camera clicks.");

        var hideUi = cfg.HideUi;
        if (ImGui.Checkbox("Hide the game UI", ref hideUi)) { cfg.HideUi = hideUi; changed = true; }

        var hideSelf = cfg.HideSelf;
        if (ImGui.Checkbox("Hide my character (so hands and camera don't block the view)", ref hideSelf)) { cfg.HideSelf = hideSelf; changed = true; }

        var follow = cfg.FollowHeadRotation;
        if (ImGui.Checkbox("Look where my head points (off: straight ahead)", ref follow)) { cfg.FollowHeadRotation = follow; changed = true; }

        var pitch = cfg.PitchOffset;
        if (ImGui.SliderFloat("Pitch adjust (deg)", ref pitch, -45f, 45f, "%.0f")) { cfg.PitchOffset = pitch; changed = true; }

        var forward = cfg.ForwardOffset;
        if (ImGui.SliderFloat("Lens forward offset (yalms)", ref forward, 0f, 25f, "%.2f")) { cfg.ForwardOffset = forward; changed = true; }

        var frames = cfg.SettleFrames;
        if (ImGui.SliderInt("Settle frames", ref frames, 1, 30)) { cfg.SettleFrames = frames; changed = true; }

        var brightnessFactor = cfg.BrightnessFactor;
        if (ImGui.SliderFloat("Brightness factor", ref brightnessFactor, 0.1f, 5.0f, "%.2f")) { cfg.BrightnessFactor = brightnessFactor; changed = true; }

        ImGui.Separator();
        ImGui.TextUnformatted("After the photo");

        var slide = cfg.ShowSlideIn;
        if (ImGui.Checkbox("Slide the print in from the top of the screen", ref slide)) { cfg.ShowSlideIn = slide; changed = true; }

        var slideHeight = cfg.SlideInHeight;
        if (ImGui.SliderFloat("Print height (px)", ref slideHeight, 150f, 900f, "%.0f")) { cfg.SlideInHeight = slideHeight; changed = true; }

        var onSign = cfg.PutOnSign;
        if (ImGui.Checkbox($"Put the newest photo in the \"{PenumbraSign.OptionName}\" option of \"{PenumbraSign.SignModName}\"", ref onSign)) { cfg.PutOnSign = onSign; changed = true; }

        if (changed)
            cfg.Save();

        ImGui.Separator();
        if (ImGui.Button("Take a test photo now"))
            plugin.SnapNow();
        ImGui.SameLine();
        ImGui.TextDisabled("(/instax snap)");
        ImGui.SameLine();
        if (ImGui.Button("Photos"))
            plugin.ToggleGallery();
    }
}
