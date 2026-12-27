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
    /// Returns a fresh stream backed by cached image bytes when available, or decodes the frame off
    /// the UI thread using an independent preview pipeline. Caller owns the returned stream.
    /// </summary>
    Task<IRandomAccessStream?> GetFrameStreamAsync(
        TimeSpan position,
        uint maxWidth = 200,
        uint maxHeight = 140,
        CancellationToken cancellationToken = default);
}
