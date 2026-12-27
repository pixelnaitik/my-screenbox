namespace Screenbox.Core.Enums;

/// <summary>
/// Describes validation errors when modifying playback speed presets or custom speed values.
/// </summary>
public enum PlaybackSpeedPresetError
{
    None = 0,
    InvalidRange,
    Duplicate,
    CannotRemoveDefault,
    CannotEditDefault,
}
