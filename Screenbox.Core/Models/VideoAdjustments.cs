using System;

namespace Screenbox.Core.Models;

/// <summary>
/// Engine-neutral video color adjustment values compatible with LibVLC's adjust filter.
/// </summary>
public readonly record struct VideoAdjustments(
    bool IsEnabled,
    float Brightness,
    float Contrast,
    float Saturation,
    float Hue,
    float Gamma)
{
    public const float DefaultBrightness = 1.0f;
    public const float DefaultContrast = 1.0f;
    public const float DefaultSaturation = 1.0f;
    public const float DefaultHue = 0.0f;
    public const float DefaultGamma = 1.0f;

    public static VideoAdjustments Default { get; } = new(
        IsEnabled: false,
        Brightness: DefaultBrightness,
        Contrast: DefaultContrast,
        Saturation: DefaultSaturation,
        Hue: DefaultHue,
        Gamma: DefaultGamma);

    /// <summary>
    /// Returns <see langword="true"/> when all adjustment values are at their neutral defaults.
    /// </summary>
    public bool IsDefault =>
        Math.Abs(Brightness - DefaultBrightness) < 0.001f &&
        Math.Abs(Contrast - DefaultContrast) < 0.001f &&
        Math.Abs(Saturation - DefaultSaturation) < 0.001f &&
        Math.Abs(Hue - DefaultHue) < 0.01f &&
        Math.Abs(Gamma - DefaultGamma) < 0.001f;

    /// <summary>
    /// Returns a clamped copy with every parameter constrained to its valid range.
    /// </summary>
    public VideoAdjustments Clamped() => new(
        IsEnabled: IsEnabled,
        Brightness: Math.Clamp(Brightness, 0f, 2f),
        Contrast: Math.Clamp(Contrast, 0f, 2f),
        Saturation: Math.Clamp(Saturation, 0f, 3f),
        Hue: Math.Clamp(Hue, -180f, 180f),
        Gamma: Math.Clamp(Gamma, 0.01f, 10f));
}
