using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Screenbox.Core.Helpers;

/// <summary>
/// Provides constants and pure helper methods for validating, normalizing, formatting,
/// and persisting playback speed values and presets.
/// </summary>
public static class PlaybackSpeedHelper
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 4.0;
    public const double DefaultSpeed = 1.0;
    public const double Step = 0.05;
    public const double Tolerance = 0.0001;

    /// <summary>
    /// Gets the default ascending list of quick-access playback speed presets.
    /// </summary>
    public static IReadOnlyList<double> DefaultPresets { get; } = new[]
    {
        0.25,
        0.5,
        0.75,
        1.0,
        1.25,
        1.5,
        1.75,
        2.0,
        2.25,
        2.5,
        3.0,
    };

    /// <summary>
    /// Gets the serialized representation of <see cref="DefaultPresets"/> for settings storage.
    /// </summary>
    public static string DefaultPresetsSerialized { get; } = SerializePresets(DefaultPresets);

    /// <summary>
    /// Determines whether two playback speed values are equivalent within <see cref="Tolerance"/>.
    /// </summary>
    public static bool AreClose(double a, double b)
    {
        return Math.Abs(a - b) <= Tolerance;
    }

    /// <summary>
    /// Determines whether <paramref name="rate"/> is a finite value within
    /// [<see cref="MinSpeed"/>, <see cref="MaxSpeed"/>].
    /// </summary>
    public static bool IsValid(double rate)
    {
        return !double.IsNaN(rate) && !double.IsInfinity(rate) && rate >= MinSpeed && rate <= MaxSpeed;
    }

    /// <summary>
    /// Clamps <paramref name="rate"/> to [<see cref="MinSpeed"/>, <see cref="MaxSpeed"/>]
    /// and rounds it to two decimal places. Non-finite values fall back to <see cref="DefaultSpeed"/>.
    /// </summary>
    public static double Normalize(double rate)
    {
        if (double.IsNaN(rate) || double.IsInfinity(rate))
        {
            return DefaultSpeed;
        }

        double clamped = Math.Clamp(rate, MinSpeed, MaxSpeed);
        return Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Normalizes a sequence of presets by validating range, rounding, removing duplicates,
    /// preserving order, and ensuring <see cref="DefaultSpeed"/> is always present.
    /// </summary>
    public static IReadOnlyList<double> SanitizePresets(IEnumerable<double> presets)
    {
        List<double> result = new();
        bool hasDefault = false;

        foreach (double raw in presets)
        {
            if (!IsValid(raw))
            {
                continue;
            }

            double normalized = Math.Round(raw, 2, MidpointRounding.AwayFromZero);
            if (!IsValid(normalized))
            {
                continue;
            }

            if (result.Any(existing => AreClose(existing, normalized)))
            {
                continue;
            }

            result.Add(normalized);
            if (AreClose(normalized, DefaultSpeed))
            {
                hasDefault = true;
            }
        }

        if (result.Count == 0)
        {
            return DefaultPresets;
        }

        if (!hasDefault)
        {
            int insertIndex = result.FindIndex(v => v > DefaultSpeed);
            if (insertIndex >= 0)
            {
                result.Insert(insertIndex, DefaultSpeed);
            }
            else
            {
                result.Add(DefaultSpeed);
            }
        }

        return result;
    }

    /// <summary>
    /// Parses a comma-separated invariant-culture preset string stored in settings.
    /// Invalid or empty input falls back to <see cref="DefaultPresets"/>.
    /// </summary>
    public static IReadOnlyList<double> ParsePresets(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultPresets;
        }

        string[] parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<double> parsed = new(parts.Length);

        foreach (string part in parts)
        {
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                parsed.Add(value);
            }
        }

        return SanitizePresets(parsed);
    }

    /// <summary>
    /// Serializes presets to a comma-separated invariant-culture string without reflection.
    /// </summary>
    public static string SerializePresets(IEnumerable<double> presets)
    {
        IReadOnlyList<double> sanitized = SanitizePresets(presets);
        return string.Join(',', sanitized.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// Formats a playback speed for display using the specified or current culture (e.g., <c>1.25 ×</c>).
    /// </summary>
    public static string FormatSpeed(double rate, CultureInfo? culture = null, bool includeSpace = true)
    {
        double normalized = Normalize(rate);
        string number = normalized.ToString("0.##", culture ?? CultureInfo.CurrentCulture);
        return includeSpace ? $"{number} ×" : $"{number}×";
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="rate"/> matches any preset within tolerance.
    /// </summary>
    public static bool MatchesPreset(double rate, IEnumerable<double> presets)
    {
        return presets.Any(preset => AreClose(rate, preset));
    }

    /// <summary>
    /// Attempts to parse a user-entered speed string (optionally trailing <c>x</c> or <c>×</c>)
    /// using the provided or current culture, falling back to invariant culture.
    /// </summary>
    public static bool TryParseUserSpeed(string? input, out double speed, CultureInfo? culture = null)
    {
        speed = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim().TrimEnd('×', 'x', 'X').Trim();
        CultureInfo activeCulture = culture ?? CultureInfo.CurrentCulture;
        if (double.TryParse(trimmed, NumberStyles.Float, activeCulture, out double parsed) ||
            double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            if (IsValid(parsed))
            {
                speed = Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
                return IsValid(speed);
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the next or previous playback speed preset relative to <paramref name="currentRate"/>
    /// after ordering the available presets ascending. Clamps to the lowest/highest preset.
    /// </summary>
    public static double GetAdjacentPreset(double currentRate, IEnumerable<double> presets, bool increase)
    {
        double[] ordered = SanitizePresets(presets).OrderBy(static x => x).ToArray();
        if (ordered.Length == 0)
        {
            return DefaultSpeed;
        }

        double current = Normalize(currentRate);
        if (increase)
        {
            foreach (double value in ordered)
            {
                if (value > current + Tolerance)
                {
                    return value;
                }
            }

            return ordered[^1];
        }

        for (int i = ordered.Length - 1; i >= 0; i--)
        {
            if (ordered[i] < current - Tolerance)
            {
                return ordered[i];
            }
        }

        return ordered[0];
    }
}
