using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace Instax;

/// <summary>Your prints. Click one to show it on the sign; right-click for more.</summary>
public sealed class GalleryWindow : Window
{
    private const float ThumbWidth = 220f;

    private readonly PhotoPipeline pipeline;
    private readonly PenumbraSign sign;
    private readonly PrintSlideWindow slide;

    private List<string> prints = [];
    private int listedVersion = -1;
    private string? pendingDelete;

    public GalleryWindow(PhotoPipeline pipeline, PenumbraSign sign, PrintSlideWindow slide)
        : base("Instax Photos###InstaxGallery")
    {
        this.pipeline = pipeline;
        this.sign = sign;
        this.slide = slide;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(4000, 4000) };
        Size = new Vector2(760, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => listedVersion = -1;

    public override void Draw()
    {
        if (listedVersion != PhotoLibrary.Version)
        {
            listedVersion = PhotoLibrary.Version;
            prints = PhotoLibrary.ListPrints();
        }

        DrawToolbar();
        ImGui.Separator();

        if (prints.Count == 0)
        {
            ImGui.TextWrapped("No photos yet. Use /instax (or /instax snap) to take one.");
            return;
        }

        using (var child = ImRaiiChild("##prints"))
        {
            if (child)
                DrawGrid();
        }

        DrawDeleteConfirm();
    }

    private void DrawToolbar()
    {
        if (ImGui.Button("Open prints folder"))
            OpenInShell(PhotoLibrary.PrintsDirectory);

        ImGui.SameLine();
        if (pipeline.SignBusy)
            ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1f), "Updating the sign...");
        else if (!sign.PenumbraAvailable)
            ImGui.TextColored(new Vector4(1f, 0.5f, 0.5f, 1f), "Penumbra isn't loaded: photos can't go on the sign.");
        else if (sign.SignModInstalled == false)
            ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1f), $"Install \"{PenumbraSign.SignModFolderName}\" to show photos on a sign.");
        else
            ImGui.TextDisabled($"Click a photo to put it in the sign's \"{PenumbraSign.OptionName}\" option. Hold the sign again to see it.");
    }

    private void DrawGrid()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var thumb = new Vector2(ThumbWidth, ThumbWidth * PhotoLibrary.PrintHeight / PhotoLibrary.PrintWidth) * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (thumb.X + spacing)));

        for (var i = 0; i < prints.Count; i++)
        {
            var path = prints[i];
            if (i % columns != 0)
                ImGui.SameLine();

            ImGui.PushID(i);
            var cursor = ImGui.GetCursorScreenPos();

            // Only load textures for thumbnails that are on screen.
            if (ImGui.IsRectVisible(cursor, cursor + thumb) && Plugin.Textures.GetFromFile(path).GetWrapOrDefault() is { } wrap)
                ImGui.Image(wrap.Handle, thumb);
            else
                ImGui.Dummy(thumb);

            var onSign = string.Equals(path, Plugin.Config.SignPrintPath, StringComparison.OrdinalIgnoreCase);
            if (onSign)
                ImGui.GetWindowDrawList().AddRect(cursor - new Vector2(2), cursor + thumb + new Vector2(2),
                    ImGui.GetColorU32(new Vector4(0.4f, 0.8f, 1f, 1f)), 4f, ImDrawFlags.None, 3f * scale);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{Path.GetFileNameWithoutExtension(path)}{(onSign ? "\nOn the sign" : string.Empty)}\nClick: show on sign · Right-click: more");

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && !pipeline.SignBusy)
                _ = pipeline.ShowOnSignAsync(path);

            if (ImGui.BeginPopupContextItem("##ctx"))
            {
                if (ImGui.MenuItem("Show on sign", enabled: !pipeline.SignBusy))
                    _ = pipeline.ShowOnSignAsync(path);
                if (ImGui.MenuItem("Slide it in again"))
                    slide.Show(path);
                if (ImGui.MenuItem("Open image"))
                    OpenInShell(path);
                ImGui.Separator();
                if (ImGui.MenuItem("Delete (to Recycle Bin)..."))
                    pendingDelete = path;
                ImGui.EndPopup();
            }

            ImGui.PopID();
        }
    }

    private void DrawDeleteConfirm()
    {
        if (pendingDelete != null)
            ImGui.OpenPopup("Delete photo?###InstaxDelete");

        if (!ImGui.BeginPopupModal("Delete photo?###InstaxDelete", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        ImGui.TextUnformatted($"Move {Path.GetFileName(pendingDelete)} to the Recycle Bin?");
        ImGui.TextDisabled("The original screenshot in your screenshots folder is kept.");

        if (ImGui.Button("Delete"))
        {
            try
            {
                PhotoLibrary.Delete(pendingDelete!);
            }
            catch (Exception ex)
            {
                Plugin.Log.Error(ex, "Could not delete print.");
            }
            pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private static void OpenInShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"Could not open {path}");
        }
    }

    // Small RAII helpers so Begin/End pairs can't get out of step.
    private static ChildScope ImRaiiChild(string id) => new(ImGui.BeginChild(id, Vector2.Zero, false));
    private static DisabledScope ImRaiiDisabled(bool disabled) => new(disabled);

    private readonly struct ChildScope : IDisposable
    {
        private readonly bool open;
        public ChildScope(bool open) => this.open = open;
        public static implicit operator bool(ChildScope s) => s.open;
        public void Dispose() => ImGui.EndChild();
    }

    private readonly struct DisabledScope : IDisposable
    {
        private readonly bool disabled;
        public DisabledScope(bool disabled)
        {
            this.disabled = disabled;
            if (disabled)
                ImGui.BeginDisabled();
        }
        public void Dispose()
        {
            if (disabled)
                ImGui.EndDisabled();
        }
    }
}
