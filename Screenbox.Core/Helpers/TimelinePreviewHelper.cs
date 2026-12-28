using System;
using System.Security.Cryptography;
using System.Text;

namespace Screenbox.Core.Helpers;

/// <summary>
/// Pure math helpers for timeline hover thumbnail previews (bucket quantization,
/// aspect-ratio-preserving frame sizing, and edge-clamped overlay positioning).
/// </summary>
public static class TimelinePreviewHelper
{
    public const uint DefaultMaxWidth = 200;
    public const uint DefaultMaxHeight = 140;
    public const double DefaultAspectRatio = 16.0 / 9.0;

    /// <summary>
    /// Computes an adaptive cache bucket interval for a media item of the given <paramref name="duration"/>.
    /// Short clips get fine granularity (1 s) while feature-length videos use tighter buckets (up to 5 s)
    /// to stay responsive without large timestamp drift.
    /// </summary>
    public static TimeSpan ComputeBucketInterval(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return TimeSpan.FromSeconds(1);
        }

        double seconds = duration.TotalSeconds;
        double bucketSeconds = seconds switch
        {
            <= 300 => 1,
            <= 1200 => 2,
            <= 3600 => 3,
            _ => 5,
        };

        return TimeSpan.FromSeconds(bucketSeconds);
    }

    /// <summary>
    /// Maps a playback position to its floored bucket index and representative timestamp
    /// so bucketed preview thumbnails never jump ahead of the hovered timestamp.
    /// </summary>
    public static (long BucketIndex, TimeSpan BucketTime) QuantizePosition(TimeSpan position, TimeSpan duration)
    {
        TimeSpan interval = ComputeBucketInterval(duration);
        TimeSpan clamped = ClampPosition(position, duration);
        long bucketIndex = (long)Math.Floor(clamped.TotalMilliseconds / interval.TotalMilliseconds);
        TimeSpan bucketTime = ClampPosition(TimeSpan.FromMilliseconds(bucketIndex * interval.TotalMilliseconds), duration);
        return (bucketIndex, bucketTime);
    }

    /// <summary>
    /// Clamps a requested preview timestamp to a safe seekable range inside the video duration.
    /// </summary>
    public static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
    {
        if (position <= TimeSpan.Zero || duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        TimeSpan maxSeek = duration > TimeSpan.FromMilliseconds(100)
            ? duration - TimeSpan.FromMilliseconds(100)
            : duration;

        return position > maxSeek ? maxSeek : position;
    }

    /// <summary>
    /// Computes preview thumbnail dimensions that fit within [<paramref name="maxWidth"/>, <paramref name="maxHeight"/>]
    /// while preserving the source video's aspect ratio. Falls back to 16:9 if dimensions are unknown.
    /// </summary>
    public static (uint Width, uint Height) ComputePreviewSize(
        uint sourceWidth,
        uint sourceHeight,
        uint maxWidth = DefaultMaxWidth,
        uint maxHeight = DefaultMaxHeight)
    {
        uint safeMaxWidth = Math.Max(2u, maxWidth);
        uint safeMaxHeight = Math.Max(2u, maxHeight);
        double aspect = sourceWidth > 0 && sourceHeight > 0
            ? sourceWidth / (double)sourceHeight
            : DefaultAspectRatio;

        double width = safeMaxWidth;
        double height = width / aspect;

        if (height > safeMaxHeight)
        {
            height = safeMaxHeight;
            width = height * aspect;
        }

        // Align to even pixel dimensions for codec/scaler compatibility.
        uint roundedWidth = Math.Max(2u, (uint)(Math.Round(width / 2.0) * 2.0));
        uint roundedHeight = Math.Max(2u, (uint)(Math.Round(height / 2.0) * 2.0));
        return (Math.Min(roundedWidth, safeMaxWidth), Math.Min(roundedHeight, safeMaxHeight));
    }

    /// <summary>
    /// Computes the horizontal left offset of a floating preview card relative to a timeline track
    /// so that the card centers over <paramref name="pointerX"/> without overflowing either edge.
    /// </summary>
    public static double ComputeClampedLeft(
        double pointerX,
        double trackWidth,
        double previewWidth,
        double leftOverflowAllowance = 0,
        double rightOverflowAllowance = 0)
    {
        if (trackWidth <= 0 || double.IsNaN(trackWidth) || double.IsNaN(pointerX) || double.IsNaN(previewWidth))
        {
            return 0;
        }

        double minLeft = -Math.Max(0, leftOverflowAllowance);
        double maxLeft = trackWidth + Math.Max(0, rightOverflowAllowance) - previewWidth;
        if (maxLeft < minLeft)
        {
            // Preview is wider than the available container; center it.
            return (minLeft + maxLeft) / 2.0;
        }

        double desiredLeft = pointerX - (previewWidth / 2.0);
        return Math.Clamp(desiredLeft, minLeft, maxLeft);
    }

    /// <summary>
    /// Computes a normalized timeline position in [0, 1] accounting for slider thumb width offset.
    /// </summary>
    public static double ComputeNormalizedPosition(double pointerX, double trackWidth, double thumbWidth = 0)
    {
        if (trackWidth <= 0 || double.IsNaN(trackWidth) || double.IsNaN(pointerX))
        {
            return 0;
        }

        // The thumb centre travels between the two half-thumb insets.
        double inset = thumbWidth > 0 && thumbWidth < trackWidth ? thumbWidth / 2 : 0;
        return Math.Clamp((pointerX - inset) / (trackWidth - 2 * inset), 0, 1);
    }

    /// <summary>
    /// Computes a deterministic, filesystem-safe disk cache key for a video source.
    /// Incorporates file size and last-modified timestamp so replaced files invalidate stale thumbnails.
    /// </summary>
    public static string ComputeDiskCacheKey(string location, ulong fileSize, long modifiedTicks)
    {
        // Version prefix invalidates stale entries (e.g., older buckets or cached blank frames).
        string raw = $"v3|{location.ToLowerInvariant()}|{fileSize}|{modifiedTicks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    /// <summary>
    /// Returns <see langword="true"/> when every pixel in the tightly packed BGRA buffer is
    /// effectively black (each RGB channel at or below <paramref name="maxChannelThreshold"/>).
    /// Alpha bytes are ignored.
    /// </summary>
    public static bool IsSolidBlackBgra(ReadOnlySpan<byte> bgraBytes, byte maxChannelThreshold = 8)
    {
        if (bgraBytes.Length < 4)
        {
            return true;
        }

        int pixelLimit = bgraBytes.Length - (bgraBytes.Length % 4);
        for (int i = 0; i < pixelLimit; i += 4)
        {
            if (bgraBytes[i] > maxChannelThreshold ||
                bgraBytes[i + 1] > maxChannelThreshold ||
                bgraBytes[i + 2] > maxChannelThreshold)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Finds the chapter title active at <paramref name="position"/>, if any.
    /// </summary>
    public static string? FindChapterTitle(
        System.Collections.Generic.IReadOnlyList<Windows.Media.Core.ChapterCue>? chapters,
        TimeSpan position)
    {
        if (chapters is null || chapters.Count == 0)
        {
            return null;
        }

        Windows.Media.Core.ChapterCue? bestMatch = null;
        for (int i = 0; i < chapters.Count; i++)
        {
            Windows.Media.Core.ChapterCue cue = chapters[i];
            if (position < cue.StartTime)
            {
                continue;
            }

            if (cue.Duration > TimeSpan.Zero)
            {
                if (position < cue.StartTime + cue.Duration)
                {
                    return string.IsNullOrWhiteSpace(cue.Title) ? null : cue.Title;
                }

                continue;
            }

            if (bestMatch is null || cue.StartTime >= bestMatch.StartTime)
            {
                bestMatch = cue;
            }
        }

        return bestMatch is null || string.IsNullOrWhiteSpace(bestMatch.Title) ? null : bestMatch.Title;
    }
}
