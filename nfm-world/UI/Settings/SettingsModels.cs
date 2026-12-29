using NFMWorldLibrary.Util;
using NFMWorldLibrary.Hud;
using NFMWorld.UI.Hud;

namespace NFMWorld.UI.Settings;

/// <summary>
/// Complete snapshot of all current settings.
/// </summary>
public sealed class SettingsSnapshot
{
    // Video
    public int SelectedRenderer { get; set; }
    public int SelectedResolution { get; set; }
    public string BorderlessResolution { get; set; } = "";
    public int SelectedDisplayMode { get; set; }
    public bool Vsync { get; set; }
    public int FpsLimit { get; set; }
    public int Antialias { get; set; }
    public int AppliedAntialias { get; set; }
    public bool AntialiasRequiresRestart { get; set; }
    public int ShadowCascadeLevel { get; set; }
    public int ShadowResolution { get; set; }
    public int RenderDistance { get; set; }
    public bool LowLatency { get; set; }
    public bool PixelOutlines { get; set; }
    public bool TransparentGlass { get; set; } = true;
    public bool WeatherEffects { get; set; } = true;
    public float LineWidth { get; set; }
    public int DistantOutlineBehavior { get; set; }

    // Audio
    public float MasterVolume { get; set; }
    public float MusicVolume { get; set; }
    public float EffectsVolume { get; set; }
    public bool MuteAll { get; set; }
    public bool RemasteredMusic { get; set; }
    public bool VoiceEnabled { get; set; } = true;
    public int VoiceMode { get; set; }
    public string VoiceDevice { get; set; } = "Default microphone";
    public float VoiceGain { get; set; } = 1.0f;
    public float VoiceVolume { get; set; } = 1.0f;
    public bool VoiceDenoise { get; set; } = true;
    public float VoiceVadThreshold { get; set; } = 0.03f;

    // Game (Camera)
    public bool LockMouseInGame { get; set; } = true;
    public string HudSkin { get; set; } = HudSkinId.Default;
    public float HudScale { get; set; } = HudScaleSettings.Default;
    public float HudSafeZoneHorizontal { get; set; } = HudSafeZoneSettings.Default;
    public float HudSafeZoneVertical { get; set; } = HudSafeZoneSettings.Default;
    public bool HudClassicMeters { get; set; } = true;
    public bool HudRadar { get; set; } = true;
    public bool HudOpponents { get; set; } = true;
    public bool HudNameTags { get; set; } = true;
    public bool ShowOtherCosmetics { get; set; } = true;
    public bool HudFlash { get; set; } = true;
    public bool RecordOnlineRaces { get; set; } = true;
    public bool DiscordRichPresence { get; set; } = true;
    public WorldMeterStyle WorldMeters { get; set; }
    public float Fov { get; set; }
    public int FollowY { get; set; }
    public int FollowZ { get; set; }
    public bool SmoothFov { get; set; }
    public IReadOnlyList<CameraPreset> CameraPresets { get; set; } = [];
    public CameraPreset? ModifiedCameraPreset { get; set; }
    public string CameraPresetName { get; set; } = "";
    public int SelectedCameraPreset { get; set; } = -1;

    public string MenuStage { get; set; } = MenuPreferences.LastPlayedStage;
    public string MenuMusic { get; set; } = MenuPreferences.StageSoundtrack;

    // Key bindings
    public IReadOnlyList<KeyBindingData> KeyBindings { get; set; } = [];
}

/// <summary>A single key binding.</summary>
public sealed class KeyBindingData
{
    /// <summary>Property name on <c>SettingsMenu.KeyBindings</c> (e.g. "Accelerate").</summary>
    public string Action { get; set; } = "";

    /// <summary>Display name, shown in the settings list.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>SDL <c>Key</c> enum value.</summary>
    public int KeyCode { get; set; }

    /// <summary><c>GamepadInput</c> enum value bound alongside <see cref="KeyCode"/>.</summary>
    public int GamepadCode { get; set; }

    /// <summary>Short label for the bound gamepad input (e.g. "RT"), or "None".</summary>
    public string GamepadName { get; set; } = "None";
}

/// <summary>Valid choices for each dropdown, for the current platform.</summary>
public sealed class AvailableOptions
{
    public IReadOnlyList<HudSkinInfo> HudSkins { get; set; } = [];
    public IReadOnlyList<string> MenuStages { get; set; } = [];
    public IReadOnlyList<string> MenuTracks { get; set; } = [];
    public IReadOnlyList<string> Renderers { get; set; } = [];
    public IReadOnlyList<string> Resolutions { get; set; } = [];
    public IReadOnlyList<string> DisplayModes { get; set; } = [];
    public IReadOnlyList<string> AntialiasModes { get; set; } = [];
    public IReadOnlyList<string> ShadowCascadeLevels { get; set; } = [];
    public IReadOnlyList<string> ShadowResolutions { get; set; } = [];
    public IReadOnlyList<string> RenderDistanceNames { get; set; } = [];
    public IReadOnlyList<string> VoiceDevices { get; set; } = [];
}
