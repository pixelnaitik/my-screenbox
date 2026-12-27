using System;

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
    /// Short clips get fine granularity (1 s) while feature-length videos use coarser buckets
    /// to avoid redundant frame decodes when scrubbing small pixel distances.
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
            <= 120 => 1,
            <= 600 => 2,
            <= 1800 => 5,
            <= 5400 => 10,
            _ => 15,
        };

        return TimeSpan.FromSeconds(bucketSeconds);
    }

    /// <summary>
    /// Maps a playback position to its quantized bucket index and representative timestamp.
    /// </summary>
    public static (long BucketIndex, TimeSpan BucketTime) QuantizePosition(TimeSpan position, TimeSpan duration)
    {
        TimeSpan interval = ComputeBucketInterval(duration);
        TimeSpan clamped = ClampPosition(position, duration);
        long bucketIndex = (long)Math.Round(clamped.TotalMilliseconds / interval.TotalMilliseconds, MidpointRounding.AwayFromZero);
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

        double relative = pointerX / trackWidth;
        double thumbOffset = thumbWidth > 0 ? thumbWidth * (relative - 0.5) : 0;
        return Math.Clamp((pointerX + thumbOffset) / trackWidth, 0, 1);
    }
}
