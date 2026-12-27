using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Screenbox.Core.Models;

/// <summary>
/// Engine-agnostic container and per-track technical metadata extracted from a media item.
/// </summary>
public sealed class MediaTechnicalDetails
{
    public string ContainerFormat { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string Rating { get; init; } = string.Empty;
    public string Copyright { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string EncodedBy { get; init; } = string.Empty;
    public string Setting { get; init; } = string.Empty;
    public string Director { get; init; } = string.Empty;
    public string Actors { get; init; } = string.Empty;
    public uint TrackTotal { get; init; }
    public uint DiscNumber { get; init; }
    public uint DiscTotal { get; init; }
    public bool HasEmbeddedArtwork { get; init; }

    public IReadOnlyList<VideoTrackDetails> VideoTracks { get; init; } = Array.Empty<VideoTrackDetails>();
    public IReadOnlyList<AudioTrackDetails> AudioTracks { get; init; } = Array.Empty<AudioTrackDetails>();
    public IReadOnlyList<SubtitleTrackDetails> SubtitleTracks { get; init; } = Array.Empty<SubtitleTrackDetails>();

    /// <summary>
    /// Converts a 32-bit little-endian FourCC integer (as reported by LibVLC) to a printable ASCII code.
    /// </summary>
    public static string FormatFourCc(uint fourCc)
    {
        if (fourCc == 0)
        {
            return string.Empty;
        }

        Span<byte> bytes =
        [
            (byte)(fourCc & 0xFF),
            (byte)((fourCc >> 8) & 0xFF),
            (byte)((fourCc >> 16) & 0xFF),
            (byte)((fourCc >> 24) & 0xFF),
        ];

        StringBuilder sb = new(4);
        for (int i = 0; i < 4; i++)
        {
            byte b = bytes[i];
            if (b is >= 0x20 and <= 0x7E)
            {
                sb.Append((char)b);
            }
            else
            {
                return string.Empty;
            }
        }

        return sb.ToString().Trim();
    }

    public static string FormatBitrate(uint bitsPerSecond)
    {
        if (bitsPerSecond == 0)
        {
            return string.Empty;
        }

        if (bitsPerSecond >= 1_000_000)
        {
            return $"{bitsPerSecond / 1_000_000.0:0.##} Mbps";
        }

        return $"{Math.Round(bitsPerSecond / 1000.0):0} kbps";
    }

    public static string FormatFrameRate(uint numerator, uint denominator)
    {
        if (numerator == 0 || denominator == 0)
        {
            return string.Empty;
        }

        double fps = numerator / (double)denominator;
        if (fps is <= 0 or > 1000 || double.IsNaN(fps) || double.IsInfinity(fps))
        {
            return string.Empty;
        }

        return $"{fps.ToString("0.###", CultureInfo.CurrentCulture)} fps";
    }

    public static string FormatRatio(uint numerator, uint denominator)
    {
        if (numerator == 0 || denominator == 0)
        {
            return string.Empty;
        }

        return $"{numerator}:{denominator}";
    }

    public static string FormatChannelLayout(uint channels) => channels switch
    {
        0 => string.Empty,
        1 => "1 (Mono)",
        2 => "2 (Stereo)",
        3 => "3 (2.1)",
        4 => "4 (Quad)",
        5 => "5 (4.1)",
        6 => "6 (5.1)",
        7 => "7 (6.1)",
        8 => "8 (7.1)",
        _ => channels.ToString(CultureInfo.CurrentCulture),
    };
}

public sealed record VideoTrackDetails(
    int Id,
    string Codec,
    string FourCc,
    int Profile,
    int Level,
    uint Width,
    uint Height,
    uint SarNum,
    uint SarDen,
    uint FrameRateNum,
    uint FrameRateDen,
    uint Bitrate,
    string Orientation,
    string Projection,
    string Language,
    string Description);

public sealed record AudioTrackDetails(
    int Id,
    string Codec,
    string FourCc,
    int Profile,
    int Level,
    uint Channels,
    uint SampleRate,
    uint Bitrate,
    string Language,
    string Description);

public sealed record SubtitleTrackDetails(
    int Id,
    string Codec,
    string FourCc,
    string Encoding,
    string Language,
    string Description);

public sealed record TrackPropertyGroup(
    int Index,
    string Subtitle,
    IReadOnlyList<MediaMetadata> Properties);
