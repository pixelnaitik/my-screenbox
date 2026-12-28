using System;
using Screenbox.Core.Helpers;

namespace Screenbox.Core.Tests.Helpers;

public class TimelinePreviewHelperTests
{
    [Test]
    public async Task ComputeBucketInterval_ScalesWithVideoDuration()
    {
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromSeconds(45))).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromMinutes(8))).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromMinutes(25))).IsEqualTo(TimeSpan.FromSeconds(3));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromMinutes(90))).IsEqualTo(TimeSpan.FromSeconds(5));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromHours(5))).IsEqualTo(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task QuantizePosition_FloorsWithinBucketNeverAheadAndClampsEnd()
    {
        var duration = TimeSpan.FromMinutes(20); // 2 s bucket
        var q1 = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromSeconds(634.2), duration);
        var q2 = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromSeconds(635.9), duration);
        var qEnd = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromMinutes(25), duration);

        await Assert.That(q1.BucketIndex).IsEqualTo(q2.BucketIndex);
        await Assert.That(q2.BucketTime).IsLessThanOrEqualTo(TimeSpan.FromSeconds(635.9));
        await Assert.That(qEnd.BucketTime).IsLessThanOrEqualTo(duration - TimeSpan.FromMilliseconds(100));

        // Regression for long movie (2:14:46): hovering 1:03:52 must never round ahead to 1:04:00.
        var movieDuration = new TimeSpan(2, 14, 46);
        var hoverTime = new TimeSpan(1, 3, 52);
        var movieQuantized = TimelinePreviewHelper.QuantizePosition(hoverTime, movieDuration);
        await Assert.That(movieQuantized.BucketTime).IsEqualTo(new TimeSpan(1, 3, 50));
        await Assert.That(movieQuantized.BucketTime).IsLessThanOrEqualTo(hoverTime);
    }

    [Test]
    public async Task ComputePreviewSize_PreservesAspectRatioAcrossOrientations()
    {
        var landscape = TimelinePreviewHelper.ComputePreviewSize(1920, 1080, 200, 140);
        await Assert.That(landscape.Width).IsEqualTo(200u);
        await Assert.That(landscape.Height).IsEqualTo(112u);

        var portrait = TimelinePreviewHelper.ComputePreviewSize(1080, 1920, 200, 140);
        await Assert.That(portrait.Height).IsEqualTo(140u);
        await Assert.That(portrait.Width).IsEqualTo(78u);

        var ultrawide = TimelinePreviewHelper.ComputePreviewSize(2560, 1080, 200, 140);
        await Assert.That(ultrawide.Width).IsEqualTo(200u);
        await Assert.That(ultrawide.Height).IsEqualTo(84u);

        var unknown = TimelinePreviewHelper.ComputePreviewSize(0, 0, 200, 140);
        await Assert.That(unknown.Width).IsEqualTo(200u);
        await Assert.That(unknown.Height).IsEqualTo(112u);
    }

    [Test]
    public async Task ComputeClampedLeft_PreventsOverflowAtTrackEdges()
    {
        double leftEdge = TimelinePreviewHelper.ComputeClampedLeft(pointerX: 5, trackWidth: 800, previewWidth: 200, 10, 10);
        double rightEdge = TimelinePreviewHelper.ComputeClampedLeft(pointerX: 795, trackWidth: 800, previewWidth: 200, 10, 10);
        double center = TimelinePreviewHelper.ComputeClampedLeft(pointerX: 400, trackWidth: 800, previewWidth: 200, 10, 10);

        await Assert.That(leftEdge).IsEqualTo(-10);
        await Assert.That(rightEdge).IsEqualTo(610);
        await Assert.That(center).IsEqualTo(300);
    }

    [Test]
    public async Task ComputeNormalizedPosition_HandlesZeroWidthAndClamps()
    {
        await Assert.That(TimelinePreviewHelper.ComputeNormalizedPosition(50, 0, 16)).IsEqualTo(0);
        await Assert.That(TimelinePreviewHelper.ComputeNormalizedPosition(-10, 200, 0)).IsEqualTo(0);
        await Assert.That(TimelinePreviewHelper.ComputeNormalizedPosition(250, 200, 0)).IsEqualTo(1);
        await Assert.That(TimelinePreviewHelper.ComputeNormalizedPosition(100, 200, 16)).IsEqualTo(0.5);
    }

    [Test]
    public async Task PreviewMatchesSliderAtFifteenMinutesFiveSeconds()
    {
        const double duration = 3600000;
        const double target = 905000;
        foreach (double width in new[] { 420d, 1080d, 1920d })
        {
            double pointer = 8 + target / duration * (width - 16);
            double position = TimelinePreviewHelper.ComputeNormalizedPosition(pointer, width, 16);
            await Assert.That(Math.Round(position * duration)).IsEqualTo(target);
        }
    }

    [Test]
    public async Task ComputeDiskCacheKey_IsStableAndChangesWithMetadata()
    {
        string key1 = TimelinePreviewHelper.ComputeDiskCacheKey(@"C:\videos\a.mp4", 1024, 123456);
        string key2 = TimelinePreviewHelper.ComputeDiskCacheKey(@"C:\VIDEOS\A.MP4", 1024, 123456);
        string keyDiffSize = TimelinePreviewHelper.ComputeDiskCacheKey(@"C:\videos\a.mp4", 2048, 123456);

        await Assert.That(key1).IsNotEmpty();
        await Assert.That(key1).IsEqualTo(key2);
        await Assert.That(key1).IsNotEqualTo(keyDiffSize);
    }

    [Test]
    public async Task FindChapterTitle_ResolvesMatchingChapterAtPosition()
    {
        Windows.Media.Core.ChapterCue[] chapters =
        [
            new() { Title = "Intro", StartTime = TimeSpan.Zero },
            new() { Title = "Act 1", StartTime = TimeSpan.FromMinutes(2) },
            new() { Title = "Credits", StartTime = TimeSpan.FromMinutes(10) },
        ];

        await Assert.That(TimelinePreviewHelper.FindChapterTitle(chapters, TimeSpan.FromSeconds(30))).IsEqualTo("Intro");
        await Assert.That(TimelinePreviewHelper.FindChapterTitle(chapters, TimeSpan.FromMinutes(5))).IsEqualTo("Act 1");
        await Assert.That(TimelinePreviewHelper.FindChapterTitle(chapters, TimeSpan.FromMinutes(12))).IsEqualTo("Credits");
        await Assert.That(TimelinePreviewHelper.FindChapterTitle(Array.Empty<Windows.Media.Core.ChapterCue>(), TimeSpan.FromMinutes(1))).IsNull();
    }

    [Test]
    public async Task IsSolidBlackBgra_DetectsSolidBlackAndIgnoresAlpha()
    {
        byte[] allBlackWithOpaqueAlpha = [0, 0, 0, 255, 4, 2, 8, 255];
        byte[] withVisiblePixel = [0, 0, 0, 255, 0, 0, 25, 255];

        await Assert.That(TimelinePreviewHelper.IsSolidBlackBgra(ReadOnlySpan<byte>.Empty)).IsTrue();
        await Assert.That(TimelinePreviewHelper.IsSolidBlackBgra(allBlackWithOpaqueAlpha)).IsTrue();
        await Assert.That(TimelinePreviewHelper.IsSolidBlackBgra(withVisiblePixel)).IsFalse();
    }
}
