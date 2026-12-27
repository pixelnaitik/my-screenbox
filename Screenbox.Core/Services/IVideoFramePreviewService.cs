using System;
using System.Threading;
using System.Threading.Tasks;
using Screenbox.Core.MediaSources;
using Windows.Storage.Streams;

namespace Screenbox.Core.Services;

/// <summary>
/// Generates and caches video frame thumbnail previews for arbitrary timeline positions
/// without disturbing the active playback pipeline.
/// </summary>
public interface IVideoFramePreviewService : IDisposable
{
    /// <summary>
    /// Prepares the preview service for the specified media source and video metadata.
    /// Clears cached thumbnails when the active media source changes.
    /// </summary>
    void Prepare(IMediaSource? source, TimeSpan duration, uint videoWidth, uint videoHeight);

    /// <summary>
    /// Updates cached source video metadata (such as dimensions or duration) without invalidating
    /// compatible frames for the current media item.
    /// </summary>
    void UpdateMetadata(TimeSpan duration, uint videoWidth, uint videoHeight);

    /// <summary>
    /// Attempts to retrieve a cached thumbnail stream synchronously without triggering decoding.
    /// Caller owns the returned stream and must dispose it.
    /// </summary>
    IRandomAccessStream? TryGetCachedFrameStream(TimeSpan position);

    /// <summary>
    /// Retrieves a thumbnail frame stream representing the video near <paramref name="position"/>.
    /// When <paramref name="exactFrame"/> is <see langword="false"/>, uses fast bucketed keyframe
    /// decoding backed by the memory and disk caches. When <see langword="true"/>, decodes the
    /// exact timestamp using frame-accurate seeking (memory-only cache). Caller owns the returned stream.
    /// </summary>
    Task<IRandomAccessStream?> GetFrameStreamAsync(
        TimeSpan position,
        uint maxWidth = 200,
        uint maxHeight = 140,
        bool exactFrame = false,
        CancellationToken cancellationToken = default);
}
