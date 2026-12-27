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
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromMinutes(25))).IsEqualTo(TimeSpan.FromSeconds(5));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromMinutes(90))).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(TimelinePreviewHelper.ComputeBucketInterval(TimeSpan.FromHours(5))).IsEqualTo(TimeSpan.FromSeconds(15));
    }

    [Test]
    public async Task QuantizePosition_GroupsNearbyTimestampsAndClampsEnd()
    {
        var duration = TimeSpan.FromMinutes(20);
        var q1 = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromSeconds(634), duration);
        var q2 = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromSeconds(636), duration);
        var qEnd = TimelinePreviewHelper.QuantizePosition(TimeSpan.FromMinutes(25), duration);

        await Assert.That(q1.BucketIndex).IsEqualTo(q2.BucketIndex);
        await Assert.That(qEnd.BucketTime).IsEqualTo(duration - TimeSpan.FromMilliseconds(100));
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
}
