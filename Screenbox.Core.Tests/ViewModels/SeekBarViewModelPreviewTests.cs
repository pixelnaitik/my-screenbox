using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Screenbox.Core.Contexts;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Screenbox.Core.Tests.Helpers;
using Screenbox.Core.ViewModels;
using Windows.Media.Core;
using Windows.Storage.Streams;
using AudioTrack = Screenbox.Core.Playback.AudioTrack;
using IMediaSource = Screenbox.Core.MediaSources.IMediaSource;
using VideoTrack = Screenbox.Core.Playback.VideoTrack;

namespace Screenbox.Core.Tests.ViewModels;

public partial class SeekBarViewModelPreviewTests
{
    private sealed partial class FakePlaybackItem : IPlaybackItem
    {
        public IMediaSource Source { get; init; } = null!;
        public TimeSpan? Duration => null;
        public ISingleSelectMediaTrackList<AudioTrack> AudioTracks => throw new NotImplementedException();
        public ISingleSelectMediaTrackList<VideoTrack> VideoTracks => throw new NotImplementedException();
        public ISubtitleTrackList SubtitleTracks => throw new NotImplementedException();
        public IReadOnlyList<ChapterCue> Chapters => Array.Empty<ChapterCue>();
        public Task WaitForParsedAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ExpandedMediaItem>> ExpandSubItemsAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ExpandedMediaItem>>(Array.Empty<ExpandedMediaItem>());
        public void Dispose() { }
    }

    private sealed partial class FakeVideoFramePreviewService : IVideoFramePreviewService
    {
        public int PrepareCalls { get; private set; }
        public int RequestCalls { get; private set; }
        public IMediaSource? LastPreparedSource { get; private set; }
        public TimeSpan LastRequestedPosition { get; private set; }
        public bool LastExactFrame { get; private set; }

        public void Prepare(IMediaSource? source, TimeSpan duration, uint videoWidth, uint videoHeight)
        {
            PrepareCalls++;
            LastPreparedSource = source;
        }

        public void UpdateMetadata(TimeSpan duration, uint videoWidth, uint videoHeight)
        {
        }

        public IRandomAccessStream? TryGetCachedFrameStream(TimeSpan position) => null;

        public Task<IRandomAccessStream?> GetFrameStreamAsync(
            TimeSpan position,
            uint maxWidth = 200,
            uint maxHeight = 140,
            bool exactFrame = false,
            CancellationToken cancellationToken = default)
        {
            RequestCalls++;
            LastRequestedPosition = position;
            LastExactFrame = exactFrame;
            return Task.FromResult<IRandomAccessStream?>(new InMemoryRandomAccessStream());
        }

        public void Dispose() { }
    }

    [Test]
    public async Task SeekBarViewModel_PreparesAndDelegatesPreviewRequestsForLocalVideos()
    {
        var storage = new MemorySettingsStorage();
        var previewService = new FakeVideoFramePreviewService();
        ServiceCollection services = new();
        ServiceHelpers.PopulateCoreServices(services);
        services.AddLogging();
        services.AddSingleton<ISettingsStorage>(storage);
        services.AddSingleton<IVideoFramePreviewService>(previewService);

        using var provider = services.BuildServiceProvider();
        var playerContext = provider.GetRequiredService<PlayerContext>();
        var testPlayer = new TestMediaPlayer
        {
            NaturalDuration = TimeSpan.FromMinutes(20),
            NaturalVideoWidth = 1920,
            NaturalVideoHeight = 1080,
            PlaybackItem = new FakePlaybackItem { Source = new FileMediaSource(@"C:\videos\sample.mp4") },
        };
        playerContext.MediaPlayer = testPlayer;

        var seekBarVm = provider.GetRequiredService<SeekBarViewModel>();
        await Task.Delay(50);

        await Assert.That(previewService.PrepareCalls).IsGreaterThanOrEqualTo(1);
        await Assert.That(previewService.LastPreparedSource).IsNotNull();

        seekBarVm.HasVideoPreview = true;
        seekBarVm.Length = TimeSpan.FromMinutes(20).TotalMilliseconds;
        seekBarVm.UpdatePreviewTime(0.5);
        await Assert.That(seekBarVm.PreviewTime).IsEqualTo(TimeSpan.FromMinutes(10).TotalMilliseconds);

        using var stream = await seekBarVm.RequestPreviewFrameAsync(TimeSpan.FromSeconds(635));
        await Assert.That(stream).IsNotNull();
        await Assert.That(previewService.RequestCalls).IsEqualTo(1);
        await Assert.That(previewService.LastRequestedPosition).IsEqualTo(TimeSpan.FromSeconds(635));
        await Assert.That(previewService.LastExactFrame).IsFalse();

        using var exactStream = await seekBarVm.RequestPreviewFrameAsync(TimeSpan.FromSeconds(635.75), exactFrame: true);
        await Assert.That(exactStream).IsNotNull();
        await Assert.That(previewService.RequestCalls).IsEqualTo(2);
        await Assert.That(previewService.LastExactFrame).IsTrue();

        seekBarVm.IsSeekable = true;
        testPlayer.Position = TimeSpan.FromMilliseconds(904970);
        seekBarVm.CommitPointerSeek(905000);
        await Assert.That(testPlayer.Position).IsEqualTo(TimeSpan.FromSeconds(905));
    }
}
