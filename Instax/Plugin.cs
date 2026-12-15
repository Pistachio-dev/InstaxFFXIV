using System;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel.Sheets;

namespace Instax;

public sealed unsafe class Plugin : IDalamudPlugin
{
    private const string CommandName = "/instax";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Interop { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;

    internal static Configuration Config { get; private set; } = null!;

    // Native bools are 1 byte (only AL is meaningful); a managed bool would be marshalled as a 4-byte BOOL
    // and read garbage from the upper bits of EAX. Use byte for every native bool return.
    private delegate byte ExecuteEmoteDelegate(EmoteManager* manager, ushort emoteId, nint playEmoteOption);

    private readonly Hook<ExecuteEmoteDelegate> executeEmoteHook;
    private readonly EyeCamera eyeCamera;
    private readonly ScreenshotKey screenshotKey;
    private readonly PhotoSession session;
    private readonly WindowSystem windows = new("instax");
    private readonly ConfigWindow configWindow;
    private readonly GalleryWindow galleryWindow;
    private readonly PrintSlideWindow slideWindow;
    private readonly PenumbraSign penumbraSign;
    private readonly PhotoPipeline pipeline;

    /// <summary>Row ids of the emotes whose command is /photograph.</summary>
    internal readonly ushort[] PhotographEmoteIds;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Migrate();

        PhotographEmoteIds = FindPhotographEmotes();
        if (PhotographEmoteIds.Length == 0)
            Log.Warning("Could not find the /photograph emote in the Emote sheet.");
        else
            Log.Debug($"/photograph emote ids: {string.Join(", ", PhotographEmoteIds)}");

        eyeCamera = new EyeCamera();
        screenshotKey = new ScreenshotKey();
        session = new PhotoSession(eyeCamera, screenshotKey);

        penumbraSign = new PenumbraSign();
        slideWindow = new PrintSlideWindow();
        pipeline = new PhotoPipeline(penumbraSign, slideWindow);
        session.PhotoCaptured += pipeline.OnPhotoCaptured;

        executeEmoteHook = Interop.HookFromAddress<ExecuteEmoteDelegate>(
            (nint)EmoteManager.MemberFunctionPointers.ExecuteEmote, ExecuteEmoteDetour);
        executeEmoteHook.Enable();

        configWindow = new ConfigWindow(this);
        galleryWindow = new GalleryWindow(pipeline, penumbraSign, slideWindow);
        windows.AddWindow(configWindow);
        windows.AddWindow(galleryWindow);
        windows.AddWindow(slideWindow);
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfig;
        PluginInterface.UiBuilder.OpenMainUi += ToggleGallery;

        Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open settings. \"/instax snap\" takes an eye-level photo now, \"/instax photos\" opens your photos.",
        });

        Framework.Update += session.Update;

        // Earlier builds used a Penumbra temporary mod that overrode every sign option; make sure it's gone.
        Framework.RunOnFrameworkThread(penumbraSign.RemoveLegacyTemporaryMod);
    }

    public void Dispose()
    {
        Framework.Update -= session.Update;
        Commands.RemoveHandler(CommandName);
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfig;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleGallery;
        windows.RemoveAllWindows();

        executeEmoteHook.Dispose();
        session.PhotoCaptured -= pipeline.OnPhotoCaptured;
        pipeline.Dispose();
        session.Dispose();
        screenshotKey.Dispose();
        eyeCamera.Dispose();
    }

    internal void ToggleConfig() => configWindow.Toggle();

    internal void ToggleGallery() => galleryWindow.Toggle();

    internal void SnapNow() => session.Start(0f);

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "snap":
                SnapNow();
                break;
            case "photos":
            case "gallery":
                ToggleGallery();
                break;
            default:
                ToggleConfig();
                break;
        }
    }

    private byte ExecuteEmoteDetour(EmoteManager* manager, ushort emoteId, nint playEmoteOption)
    {
        var ok = executeEmoteHook.Original(manager, emoteId, playEmoteOption);

        try
        {
            if (ok != 0 && Config.Enabled && PhotographEmoteIds.Contains(emoteId))
                session.Start(Config.ShutterDelay);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start photo.");
        }

        return ok;
    }

    private static ushort[] FindPhotographEmotes()
    {
        // TextCommand strings are localized, so look them up in English.
        var sheet = Data.GetExcelSheet<Emote>(ClientLanguage.English);
        return sheet
            .Where(e =>
            {
                if (!e.TextCommand.IsValid)
                    return false;
                var tc = e.TextCommand.Value;
                return IsPhotograph(tc.Command.ExtractText()) || IsPhotograph(tc.Alias.ExtractText())
                    || IsPhotograph(tc.ShortCommand.ExtractText()) || IsPhotograph(tc.ShortAlias.ExtractText());
            })
            .Select(e => (ushort)e.RowId)
            .ToArray();

        static bool IsPhotograph(string s) => s.Equals("/photograph", StringComparison.OrdinalIgnoreCase);
    }
}
