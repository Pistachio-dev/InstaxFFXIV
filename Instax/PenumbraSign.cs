using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Plugin.Ipc;

namespace Instax;

/// <summary>
/// Puts photos into the "/photograph" option of the "Sign Holding [Hum] [Mittens]" mod
/// (https://www.xivmodarchive.com/modid/104016).
///
/// Each photo is written as a new texture file in the mod's folder, the option's file mapping in meta.json is pointed
/// at it, and Penumbra is asked to reload the mod. A new file name each time stops the game from serving a cached
/// copy of the previous photo. If the option doesn't exist yet it is added to the mod's sign group.
/// </summary>
public sealed class PenumbraSign
{
    public const string SignModFolderName = "Sign Holding [Hum] [Mittens]";
    public const string SignModName = "Sign Holding [Hum] [Mittens]";
    public const string SignModUrl = "https://www.xivmodarchive.com/modid/104016";
    public const string OptionName = "/photograph";

    private const string SignGamePath = "vfx/signmod_df.atex";
    private const string PhotoFolder = @"sign\photograph\vfx";
    private const string FilePrefix = "instax_";
    private const string BackupName = "meta.json.instax.bak";
    private const int Success = 0; // PenumbraApiEc.Success

    // Used by earlier instax builds; removed on load so it can't override the option.
    private const string LegacyTempModTag = "instax";
    private const int LegacyTempModPriority = 999;

    private readonly ICallGateSubscriber<string> getModDirectory;
    private readonly ICallGateSubscriber<string, string, int> reloadMod;
    private readonly ICallGateSubscriber<string, int, int> removeTemporaryModAll;

    private DateTime statusCheckedAt = DateTime.MinValue;
    private bool penumbraAvailable;
    private string? modRoot;

    public PenumbraSign()
    {
        var pi = Plugin.PluginInterface;
        getModDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        reloadMod = pi.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5");
        removeTemporaryModAll = pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5");
    }

    /// <summary>Whether Penumbra answers IPC calls (checked at most every 2 s).</summary>
    public bool PenumbraAvailable
    {
        get
        {
            RefreshStatus();
            return penumbraAvailable;
        }
    }

    /// <summary>Whether the sign mod's folder exists; null when Penumbra can't be asked.</summary>
    public bool? SignModInstalled
    {
        get
        {
            RefreshStatus();
            return penumbraAvailable ? modRoot != null : null;
        }
    }

    private void RefreshStatus()
    {
        if (DateTime.UtcNow - statusCheckedAt < TimeSpan.FromSeconds(2))
            return;
        statusCheckedAt = DateTime.UtcNow;

        try
        {
            var dir = getModDirectory.InvokeFunc();
            penumbraAvailable = true;
            var root = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, SignModFolderName);
            modRoot = root != null && File.Exists(Path.Combine(root, "meta.json")) ? root : null;
        }
        catch (Exception)
        {
            penumbraAvailable = false;
            modRoot = null;
        }
    }

    /// <summary>Removes the temporary mod earlier builds used. Framework thread.</summary>
    public void RemoveLegacyTemporaryMod()
    {
        try { removeTemporaryModAll.InvokeFunc(LegacyTempModTag, LegacyTempModPriority); }
        catch (Exception) { /* Penumbra not loaded */ }
    }

    /// <summary>
    /// Where the next photo texture should be written, or null (with the reason) if the mod isn't available.
    /// Framework thread (asks Penumbra for its mod folder).
    /// </summary>
    public string? NextTexturePath(out string? problem)
    {
        statusCheckedAt = DateTime.MinValue;
        RefreshStatus();

        if (!penumbraAvailable)
        {
            problem = "Penumbra isn't loaded.";
            return null;
        }

        if (modRoot == null)
        {
            problem = $"Install the \"{SignModName}\" mod to hold your photos up on a sign: {SignModUrl}";
            return null;
        }

        problem = null;
        var dir = Directory.CreateDirectory(Path.Combine(modRoot, PhotoFolder)).FullName;
        return Path.Combine(dir, $"{FilePrefix}{DateTime.Now:yyyyMMdd_HHmmss_fff}.atex");
    }

    /// <summary>
    /// Points the "/photograph" option at <paramref name="texturePath"/> (a file inside the mod folder), adding the
    /// option if needed. Returns whether the option had to be added. Any thread (file work only).
    /// </summary>
    public bool PointOptionAt(string texturePath)
    {
        var root = modRoot ?? throw new InvalidOperationException("Sign mod not found.");
        var metaPath = Path.Combine(root, "meta.json");
        var relative = Path.GetRelativePath(root, texturePath);

        var text = File.ReadAllText(metaPath);
        var meta = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                   ?? throw new InvalidDataException("meta.json is empty.");

        var backup = Path.Combine(root, BackupName);
        if (!File.Exists(backup))
            File.Copy(metaPath, backup);

        var groups = meta["Groups"]?.AsArray() ?? throw new InvalidDataException("meta.json has no option groups.");

        // The group that switches the sign texture.
        var signGroup = groups.OfType<JsonObject>().FirstOrDefault(g =>
            g["Options"] is JsonArray opts && opts.OfType<JsonObject>().Any(o => o["Files"]?[SignGamePath] != null))
            ?? throw new InvalidDataException($"No option group in the mod replaces {SignGamePath}.");

        var options = signGroup["Options"]!.AsArray();
        var option = options.OfType<JsonObject>().FirstOrDefault(o => (string?)o["Name"] == OptionName);

        if (option?["Files"] is JsonObject files && files[SignGamePath] is JsonValue oldValue)
        {
            // Replace just this one string in the file, so everything else stays exactly as Penumbra wrote it.
            var oldJson = JsonSerializer.Serialize((string)oldValue!, JsonOptions);
            var newJson = JsonSerializer.Serialize(relative, JsonOptions);
            var first = text.IndexOf(oldJson, StringComparison.Ordinal);
            if (first >= 0 && text.IndexOf(oldJson, first + oldJson.Length, StringComparison.Ordinal) < 0)
            {
                WriteAtomically(metaPath, text.Remove(first, oldJson.Length).Insert(first, newJson));
                return false;
            }

            // Ambiguous text match: edit through the JSON model instead.
            files[SignGamePath] = relative;
            WriteAtomically(metaPath, meta.ToJsonString(JsonOptions));
            return false;
        }

        if (option != null)
        {
            option["Files"] = new JsonObject { [SignGamePath] = relative };
        }
        else
        {
            options.Add(new JsonObject
            {
                ["Id"] = Guid.NewGuid().ToString(),
                ["Name"] = OptionName,
                ["Description"] = "Shows your latest /photograph (from the instax plugin). Use the sign emote again after a new photo for it to show up.",
                ["Files"] = new JsonObject { [SignGamePath] = relative },
            });
        }

        WriteAtomically(metaPath, meta.ToJsonString(JsonOptions));
        return true;
    }

    /// <summary>Asks Penumbra to re-read the mod from disk. Framework thread.</summary>
    public bool Reload()
    {
        try
        {
            var result = reloadMod.InvokeFunc(SignModFolderName, SignModName);
            if (result != Success)
                Plugin.Log.Warning($"Penumbra could not reload the sign mod (error {result}).");
            return result == Success;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not reach Penumbra to reload the sign mod: {ex.Message}");
            return false;
        }
    }

    /// <summary>Deletes photo textures this plugin wrote earlier, except <paramref name="keep"/>. Polaroid's files are left alone.</summary>
    public void DeleteOldTextures(string keep)
    {
        var dir = Path.GetDirectoryName(keep);
        if (dir == null || !Directory.Exists(dir))
            return;

        foreach (var file in Directory.EnumerateFiles(dir, FilePrefix + "*.atex"))
        {
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
                continue;
            try { File.Delete(file); }
            catch (IOException) { /* still in use; next photo cleans it up */ }
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IndentCharacter = '\t', // Penumbra writes tabs
        IndentSize = 1,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void WriteAtomically(string path, string contents)
    {
        var temp = path + ".instax.tmp";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, overwrite: true);
    }
}
