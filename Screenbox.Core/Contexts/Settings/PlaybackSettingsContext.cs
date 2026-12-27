using System.Collections.Generic;
using Screenbox.Core.Helpers;
using Screenbox.Core.Services;
using Windows.Media;

namespace Screenbox.Core.Contexts;

/// <summary>
/// Observable state holder for audio and media stream playback state, volume and volume boost,
/// repeat mode, subtitle language preferences, playback speed presets, and playback position persistence and resume.
/// </summary>
public sealed partial class PlaybackSettingsContext : SettingsContextBase<PlaybackSettingsContext>
{
    private const string PersistentVolumeKey = "Values/Volume";
    private const string MaxVolumeKey = "Values/MaxVolume";
    private const string PersistentRepeatModeKey = "Values/RepeatMode";
    private const string PersistentSubtitleLanguageKey = "Values/SubtitleLanguage";
    private const string PersistPlaybackPositionKey = "Privacy/PersistPlaybackPosition";
    private const string RestorePlaybackPositionKey = "General/RestorePlaybackPosition";
    private const string PlaybackSpeedPresetsKey = "Playback/SpeedPresets";
    private const string RememberPlaybackSpeedKey = "Playback/RememberSpeed";
    private const string LastPlaybackRateKey = "Playback/LastSpeed";
    private const string StepSpeedByPresetsKey = "Playback/StepSpeedByPresets";
    private const string EnableTimelinePreviewKey = "Playback/EnableTimelinePreview";
    private const string EqualizerEnabledKey = "Audio/EqualizerEnabled";
    private const string EqualizerPresetIndexKey = "Audio/EqualizerPresetIndex";
    private const string EqualizerPreAmpKey = "Audio/EqualizerPreAmp";
    private const string EqualizerBandsKey = "Audio/EqualizerBands";
    private const string PreferredAudioDeviceIdKey = "Audio/PreferredDeviceId";
    private const string SubtitleScaleKey = "Subtitles/Scale";
    private const string VideoBrightnessKey = "Video/Brightness";
    private const string VideoContrastKey = "Video/Contrast";
    private const string VideoSaturationKey = "Video/Saturation";
    private const string VideoHueKey = "Video/Hue";
    private const string VideoGammaKey = "Video/Gamma";

    public int Volume
    {
        get => Get(PersistentVolumeKey, 100);
        set => Set(PersistentVolumeKey, value);
    }

    public int MaxVolume
    {
        get => Get(MaxVolumeKey, 100);
        set => Set(MaxVolumeKey, value);
    }

    public MediaPlaybackAutoRepeatMode RepeatMode
    {
        get => Get(PersistentRepeatModeKey, MediaPlaybackAutoRepeatMode.None);
        set => Set(PersistentRepeatModeKey, value);
    }

    public string SubtitleLanguage
    {
        get => Get(PersistentSubtitleLanguageKey, string.Empty);
        set => Set(PersistentSubtitleLanguageKey, value);
    }

    public bool PersistPlaybackPosition
    {
        get => Get(PersistPlaybackPositionKey, true);
        set => Set(PersistPlaybackPositionKey, value);
    }

    public bool RestorePlaybackPosition
    {
        get => Get(RestorePlaybackPositionKey, false);
        set => Set(RestorePlaybackPositionKey, value);
    }

    public string PlaybackSpeedPresets
    {
        get => Get(PlaybackSpeedPresetsKey, PlaybackSpeedHelper.DefaultPresetsSerialized);
        set => Set(PlaybackSpeedPresetsKey, value);
    }

    public bool RememberPlaybackSpeed
    {
        get => Get(RememberPlaybackSpeedKey, false);
        set => Set(RememberPlaybackSpeedKey, value);
    }

    public double LastPlaybackRate
    {
        get => Get(LastPlaybackRateKey, PlaybackSpeedHelper.DefaultSpeed);
        set => Set(LastPlaybackRateKey, PlaybackSpeedHelper.Normalize(value));
    }

    public bool StepSpeedByPresets
    {
        get => Get(StepSpeedByPresetsKey, false);
        set => Set(StepSpeedByPresetsKey, value);
    }

    public bool EnableTimelinePreview
    {
        get => Get(EnableTimelinePreviewKey, true);
        set => Set(EnableTimelinePreviewKey, value);
    }

    public bool EqualizerEnabled
    {
        get => Get(EqualizerEnabledKey, false);
        set => Set(EqualizerEnabledKey, value);
    }

    public int EqualizerPresetIndex
    {
        get => Get(EqualizerPresetIndexKey, -1);
        set => Set(EqualizerPresetIndexKey, value);
    }

    public double EqualizerPreAmp
    {
        get => Get(EqualizerPreAmpKey, 0.0);
        set => Set(EqualizerPreAmpKey, value);
    }

    public string EqualizerBands
    {
        get => Get(EqualizerBandsKey, EqualizerHelper.DefaultBandsSerialized);
        set => Set(EqualizerBandsKey, value);
    }

    public string PreferredAudioDeviceId
    {
        get => Get(PreferredAudioDeviceIdKey, string.Empty);
        set => Set(PreferredAudioDeviceIdKey, value);
    }

    public double SubtitleScale
    {
        get => Get(SubtitleScaleKey, 1.0);
        set => Set(SubtitleScaleKey, System.Math.Clamp(value, 0.5, 2.0));
    }

    public double VideoBrightness
    {
        get => Get(VideoBrightnessKey, 1.0);
        set => Set(VideoBrightnessKey, System.Math.Clamp(value, 0.0, 2.0));
    }

    public double VideoContrast
    {
        get => Get(VideoContrastKey, 1.0);
        set => Set(VideoContrastKey, System.Math.Clamp(value, 0.0, 2.0));
    }

    public double VideoSaturation
    {
        get => Get(VideoSaturationKey, 1.0);
        set => Set(VideoSaturationKey, System.Math.Clamp(value, 0.0, 3.0));
    }

    public double VideoHue
    {
        get => Get(VideoHueKey, 0.0);
        set => Set(VideoHueKey, System.Math.Clamp(value, -180.0, 180.0));
    }

    public double VideoGamma
    {
        get => Get(VideoGammaKey, 1.0);
        set => Set(VideoGammaKey, System.Math.Clamp(value, 0.01, 10.0));
    }

    /// <summary>
    /// Parses and validates the persisted quick-access playback speed presets.
    /// </summary>
    public IReadOnlyList<double> GetPlaybackSpeedPresets()
    {
        return PlaybackSpeedHelper.ParsePresets(PlaybackSpeedPresets);
    }

    /// <summary>
    /// Sanitizes and persists the quick-access playback speed presets while preserving order and 1×.
    /// </summary>
    public void SetPlaybackSpeedPresets(IEnumerable<double> presets)
    {
        PlaybackSpeedPresets = PlaybackSpeedHelper.SerializePresets(presets);
    }

    public PlaybackSettingsContext(ISettingsStorage storage) : base(storage)
    {
    }
}
