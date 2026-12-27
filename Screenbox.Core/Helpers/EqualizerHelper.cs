using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Screenbox.Core.Helpers;

/// <summary>
/// Pure helper constants and serialization utilities for the 10-band audio equalizer.
/// </summary>
public static class EqualizerHelper
{
    public const int BandCount = 10;
    public const float MinGain = -20f;
    public const float MaxGain = 20f;

    public static IReadOnlyList<string> BandLabels { get; } = (string[])
    [
        "31",
        "63",
        "125",
        "250",
        "500",
        "1k",
        "2k",
        "4k",
        "8k",
        "16k",
    ];

    public static string DefaultBandsSerialized { get; } = "0,0,0,0,0,0,0,0,0,0";

    /// <summary>
    /// Parses persisted comma-separated dB gains into a clamped 10-band array.
    /// </summary>
    public static float[] ParseBands(string? raw)
    {
        float[] bands = new float[BandCount];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return bands;
        }

        string[] parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int count = Math.Min(parts.Length, BandCount);
        for (int i = 0; i < count; i++)
        {
            if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float gain)
                && !float.IsNaN(gain) && !float.IsInfinity(gain))
            {
                bands[i] = Math.Clamp(gain, MinGain, MaxGain);
            }
        }

        return bands;
    }

    /// <summary>
    /// Serializes a sequence of band gains into an invariant-culture comma-separated string.
    /// </summary>
    public static string SerializeBands(IEnumerable<float> bands)
    {
        float[] normalized = new float[BandCount];
        int i = 0;
        foreach (float gain in bands)
        {
            if (i >= BandCount)
            {
                break;
            }

            normalized[i++] = float.IsNaN(gain) || float.IsInfinity(gain) ? 0f : Math.Clamp(gain, MinGain, MaxGain);
        }

        return string.Join(',', normalized.Select(v => v.ToString("0.#", CultureInfo.InvariantCulture)));
    }
}
