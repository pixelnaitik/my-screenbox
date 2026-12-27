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
