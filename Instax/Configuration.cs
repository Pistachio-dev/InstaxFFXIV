using System;
using Dalamud.Configuration;

namespace Instax;

public sealed class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 3;

    /// <summary>Time from triggering the /photograph emote to the camera's "click", tuned in-game.</summary>
    public const float PhotographClickDelay = 5.773f;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Take a photo whenever the local player uses /photograph.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds between the emote starting and the shutter; defaults to the moment the emote's camera clicks.</summary>
    public float ShutterDelay { get; set; } = PhotographClickDelay;

    /// <summary>Hide the game UI for the shot.</summary>
    public bool HideUi { get; set; } = true;

    /// <summary>Hide your own character (and the camera prop) so it doesn't block the view.</summary>
    public bool HideSelf { get; set; } = true;

    /// <summary>Follow the head bone's rotation; otherwise look straight ahead along the body.</summary>
    public bool FollowHeadRotation { get; set; } = true;

    /// <summary>Extra pitch in degrees, positive looks up.</summary>
    public float PitchOffset { get; set; } = 0f;

    /// <summary>Move the lens this far forward from the eyes, in yalms.</summary>
    public float ForwardOffset { get; set; } = 0.05f;

    /// <summary>Frames to render with the eye camera before the shutter fires.</summary>
    public int SettleFrames { get; set; } = 3;

    public float BrightnessFactor { get; set; } = 1.75f;

    /// <summary>Slide the print in from the top of the screen after a photo.</summary>
    public bool ShowSlideIn { get; set; } = true;

    /// <summary>Height of the slide-in print, in pixels (before global UI scale).</summary>
    public float SlideInHeight { get; set; } = 380f;

    /// <summary>Put each new photo into the "/photograph" option of the "Sign Holding [Hum] [Mittens]" mod.</summary>
    public bool PutOnSign { get; set; } = true;

    /// <summary>Print currently shown on the sign.</summary>
    public string? SignPrintPath { get; set; }

    /// <summary>Upgrades settings saved by older versions.</summary>
    public void Migrate()
    {
        if (Version != CurrentVersion)
        {
            Version = CurrentVersion;
            Save();
        }
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
