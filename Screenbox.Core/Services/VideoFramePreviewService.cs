using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using Microsoft.Extensions.Logging;
using Screenbox.Core.Helpers;
using Screenbox.Core.MediaSources;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Streams;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Screenbox.Core.Services;

/// <summary>
/// Extracts and caches real video frame thumbnails for timeline hover scrubbing without
/// interrupting or seeking the main playback pipeline.
/// Uses Windows Media Foundation (<see cref="MediaComposition"/>) as the fast hardware-accelerated
/// primary backend and falls back to an isolated headless LibVLC memory-buffer decoder for formats
/// Media Foundation cannot open (e.g., certain MKV, WebM, or FLV files).
/// </summary>
public sealed partial class VideoFramePreviewService : IVideoFramePreviewService
{
    private const int MaxCachedFrames = 120;
    private const string PreviewFalMetadata = "preview";
    private const uint DefaultTargetWidth = TimelinePreviewHelper.DefaultMaxWidth;
    private const uint DefaultTargetHeight = TimelinePreviewHelper.DefaultMaxHeight;

    private readonly IFilesService _filesService;
    private readonly ILogger<VideoFramePreviewService> _logger;
    private readonly SemaphoreSlim _decodeGate = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<long, LinkedListNode<CacheEntry>> _cacheMap = new();
    private readonly LinkedList<CacheEntry> _cacheOrder = new();

    private IMediaSource? _currentSource;
    private TimeSpan _duration;
    private uint _videoWidth;
    private uint _videoHeight;
    private int _generation;
    private bool _disposed;

    // MediaComposition backend state (lazily created on first hover)
    private MediaComposition? _composition;
    private MediaClip? _clip;
    private bool _mediaCompositionFailed;

    // Isolated headless LibVLC fallback state (lazily created only if MediaComposition fails)
    private LibVLC? _previewLibVlc;
    private MediaPlayer? _previewPlayer;
    private Media? _previewMedia;
    private string? _previewFalToken;
    private bool _vlcFallbackFailed;
    private uint _vlcBufferWidth;
    private uint _vlcBufferHeight;
    private uint _vlcBufferPitch;
    private unsafe void* _vlcBufferPtr;
    private readonly object _vlcFrameLock = new();
    private byte[]? _vlcLatestFrameBytes;
    private bool _vlcAcceptFrame;
    private TaskCompletionSource<bool>? _vlcFrameReadyTcs;
    private MediaPlayer.LibVLCVideoLockCb? _lockCallback;
    private MediaPlayer.LibVLCVideoDisplayCb? _displayCallback;

    private readonly record struct CacheEntry(long BucketIndex, byte[] Bytes);

    public VideoFramePreviewService(IFilesService filesService, ILogger<VideoFramePreviewService> logger)
    {
        _filesService = filesService;
        _logger = logger;
    }

    /// <inheritdoc />
    public void Prepare(IMediaSource? source, TimeSpan duration, uint videoWidth, uint videoHeight)
    {
        if (_disposed)
        {
            return;
        }

        string? currentLocation = _currentSource?.Location;
        string? newLocation = source?.Location;
        bool sameSource = currentLocation is not null &&
                          newLocation is not null &&
                          string.Equals(currentLocation, newLocation, StringComparison.OrdinalIgnoreCase);

        if (sameSource)
        {
            UpdateMetadata(duration, videoWidth, videoHeight);
            return;
        }

        Interlocked.Increment(ref _generation);
        _currentSource = source;
        _duration = duration;
        _videoWidth = videoWidth;
        _videoHeight = videoHeight;
        _mediaCompositionFailed = false;
        _vlcFallbackFailed = false;

        ClearCache();

        // Tear down per-media native handles off-thread if any exist.
        MediaClip? oldClip = _clip;
        MediaComposition? oldComposition = _composition;
        Media? oldPreviewMedia = _previewMedia;
        string? oldFalToken = _previewFalToken;
        _clip = null;
        _composition = null;
        _previewMedia = null;
        _previewFalToken = null;

        if (oldClip is not null || oldComposition is not null || oldPreviewMedia is not null || oldFalToken is not null)
        {
            _ = Task.Run(async () =>
            {
                await _decodeGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ReleaseMediaCompositionResources(oldComposition, oldClip);
                    ReleaseVlcMediaResources(oldPreviewMedia, oldFalToken);
                }
                finally
                {
                    _decodeGate.Release();
                }
            });
        }
    }

    /// <inheritdoc />
    public void UpdateMetadata(TimeSpan duration, uint videoWidth, uint videoHeight)
    {
        if (duration > TimeSpan.Zero)
        {
            _duration = duration;
        }

        if (videoWidth > 0 && videoHeight > 0)
        {
            bool sizeChanged = _videoWidth != videoWidth || _videoHeight != videoHeight;
            _videoWidth = videoWidth;
            _videoHeight = videoHeight;
            if (sizeChanged && HasVlcBuffer())
            {
                // Dimension changed after initial open; keep cache consistent on next decode.
                ClearCache();
            }
        }
    }

    /// <inheritdoc />
    public IRandomAccessStream? TryGetCachedFrameStream(TimeSpan position)
    {
        if (_disposed || _currentSource is null || _duration <= TimeSpan.Zero)
        {
            return null;
        }

        (long bucketIndex, _) = TimelinePreviewHelper.QuantizePosition(position, _duration);
        byte[]? bytes = TryGetCachedBytes(bucketIndex);
        return bytes is not null ? CreateStreamFromBytes(bytes) : null;
    }

    /// <inheritdoc />
    public async Task<IRandomAccessStream?> GetFrameStreamAsync(
        TimeSpan position,
        uint maxWidth = DefaultTargetWidth,
        uint maxHeight = DefaultTargetHeight,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        IMediaSource? source = _currentSource;
        TimeSpan duration = _duration;
        if (source is not IFileMediaSource fileSource || duration <= TimeSpan.Zero)
        {
            // Skip remote network streams to avoid opening duplicate streaming connections.
            return null;
        }

        (long bucketIndex, TimeSpan bucketTime) = TimelinePreviewHelper.QuantizePosition(position, duration);
        byte[]? cached = TryGetCachedBytes(bucketIndex);
        if (cached is not null)
        {
            return CreateStreamFromBytes(cached);
        }

        int requestGeneration = Volatile.Read(ref _generation);
        bool acquired = false;
        try
        {
            await _decodeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            if (_disposed || cancellationToken.IsCancellationRequested || requestGeneration != Volatile.Read(ref _generation))
            {
                return null;
            }

            // Re-check cache after acquiring gate in case a prior request populated this bucket.
            cached = TryGetCachedBytes(bucketIndex);
            if (cached is not null)
            {
                return CreateStreamFromBytes(cached);
            }

            byte[]? frameBytes = await ExtractFrameBytesAsync(
                fileSource,
                bucketTime,
                maxWidth,
                maxHeight,
                requestGeneration,
                cancellationToken).ConfigureAwait(false);

            if (frameBytes is null || frameBytes.Length == 0 || requestGeneration != Volatile.Read(ref _generation))
            {
                return null;
            }

            AddToCache(bucketIndex, frameBytes);
            return CreateStreamFromBytes(frameBytes);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to extract timeline preview frame at {Position}.", bucketTime);
            return null;
        }
        finally
        {
            if (acquired)
            {
                _decodeGate.Release();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _generation);
        ClearCache();

        ReleaseMediaCompositionResources(_composition, _clip);
        _composition = null;
        _clip = null;

        ReleaseVlcMediaResources(_previewMedia, _previewFalToken);
        _previewMedia = null;
        _previewFalToken = null;

        _previewPlayer?.Dispose();
        _previewPlayer = null;
        _previewLibVlc?.Dispose();
        _previewLibVlc = null;
        FreeVlcBuffer();

        _decodeGate.Dispose();
    }

    private async Task<byte[]?> ExtractFrameBytesAsync(
        IFileMediaSource fileSource,
        TimeSpan bucketTime,
        uint maxWidth,
        uint maxHeight,
        int generation,
        CancellationToken cancellationToken)
    {
        if (!_mediaCompositionFailed)
        {
            byte[]? mfBytes = await TryExtractWithMediaCompositionAsync(
                fileSource,
                bucketTime,
                maxWidth,
                maxHeight,
                generation,
                cancellationToken).ConfigureAwait(false);
            if (mfBytes is not null)
            {
                return mfBytes;
            }
        }

        if (!_vlcFallbackFailed && !cancellationToken.IsCancellationRequested && generation == Volatile.Read(ref _generation))
        {
            return await TryExtractWithLibVlcAsync(
                fileSource,
                bucketTime,
                maxWidth,
                maxHeight,
                generation,
                cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<byte[]?> TryExtractWithMediaCompositionAsync(
        IFileMediaSource fileSource,
        TimeSpan bucketTime,
        uint maxWidth,
        uint maxHeight,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_composition is null || _clip is null)
            {
                StorageFile? file = await _filesService.ResolveFileAsync(fileSource).ConfigureAwait(false);
                if (file is null || cancellationToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
                {
                    return null;
                }

                MediaClip clip = await MediaClip.CreateFromFileAsync(file).AsTask(cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
                {
                    return null;
                }

                MediaComposition composition = new();
                composition.Clips.Add(clip);

                VideoEncodingProperties props = clip.GetVideoEncodingProperties();
                if (props.Width > 0 && props.Height > 0)
                {
                    _videoWidth = props.Width;
                    _videoHeight = props.Height;
                }

                if (composition.Duration > TimeSpan.Zero)
                {
                    _duration = composition.Duration;
                }

                _clip = clip;
                _composition = composition;
            }

            if (_composition is null)
            {
                return null;
            }

            TimeSpan safeTime = TimelinePreviewHelper.ClampPosition(bucketTime, _composition.Duration);
            (uint targetWidth, uint targetHeight) = TimelinePreviewHelper.ComputePreviewSize(
                _videoWidth,
                _videoHeight,
                maxWidth,
                maxHeight);

            using ImageStream? imageStream = await _composition
                .GetThumbnailAsync(safeTime, (int)targetWidth, (int)targetHeight, VideoFramePrecision.NearestKeyFrame)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);

            if (imageStream is null || imageStream.Size == 0)
            {
                return null;
            }

            return await ReadAllBytesAsync(imageStream, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "MediaComposition preview extraction unavailable; falling back to headless LibVLC.");
            _mediaCompositionFailed = true;
            ReleaseMediaCompositionResources(_composition, _clip);
            _composition = null;
            _clip = null;
            return null;
        }
    }

    private async Task<byte[]?> TryExtractWithLibVlcAsync(
        IFileMediaSource fileSource,
        TimeSpan bucketTime,
        uint maxWidth,
        uint maxHeight,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            (uint targetWidth, uint targetHeight) = TimelinePreviewHelper.ComputePreviewSize(
                _videoWidth,
                _videoHeight,
                maxWidth,
                maxHeight);

            EnsureVlcPreviewPlayer(targetWidth, targetHeight);
            if (_previewLibVlc is null || _previewPlayer is null)
            {
                return null;
            }

            if (_previewMedia is null)
            {
                Media? media = await CreateVlcPreviewMediaAsync(fileSource, cancellationToken).ConfigureAwait(false);
                if (media is null || generation != Volatile.Read(ref _generation))
                {
                    media?.Dispose();
                    return null;
                }

                _previewMedia = media;
            }

            long targetMs = (long)Math.Max(0, bucketTime.TotalMilliseconds);
            TaskCompletionSource<bool> frameTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = targetMs < 500;
                _vlcLatestFrameBytes = null;
                _vlcFrameReadyTcs = frameTcs;
            }

            if (_previewPlayer.Media is null || !ReferenceEquals(_previewPlayer.Media, _previewMedia))
            {
                _previewPlayer.Play(_previewMedia);
            }
            else if (_previewPlayer.State == VLCState.Ended)
            {
                _previewPlayer.Stop();
                _previewPlayer.Play(_previewMedia);
            }
            else if (_previewPlayer.State == VLCState.Paused)
            {
                _previewPlayer.SetPause(false);
            }

            bool ready = await WaitForSeekableAsync(_previewPlayer, TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            if (!ready || generation != Volatile.Read(ref _generation))
            {
                return null;
            }

            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = false;
                _vlcLatestFrameBytes = null;
            }

            _previewPlayer.Time = targetMs;

            // Brief spin window lets LibVLC flush queued frames before accepting the post-seek frame.
            await Task.Delay(35, cancellationToken).ConfigureAwait(false);
            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = true;
            }

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            await using CancellationTokenRegistration registration = timeoutCts.Token.Register(() => frameTcs.TrySetCanceled());

            await frameTcs.Task.ConfigureAwait(false);
            _previewPlayer.SetPause(true);

            byte[]? bgraBytes;
            lock (_vlcFrameLock)
            {
                bgraBytes = _vlcLatestFrameBytes;
                _vlcLatestFrameBytes = null;
                _vlcFrameReadyTcs = null;
            }

            if (bgraBytes is null || generation != Volatile.Read(ref _generation))
            {
                return null;
            }

            return await EncodeBgraToPngAsync(bgraBytes, _vlcBufferWidth, _vlcBufferHeight, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _previewPlayer?.SetPause(true);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Headless LibVLC preview extraction failed.");
            _vlcFallbackFailed = true;
            _previewPlayer?.Stop();
            return null;
        }
    }

    private void EnsureVlcPreviewPlayer(uint width, uint height)
    {
        if (_previewLibVlc is null)
        {
            _previewLibVlc = new LibVLC(
                enableDebugLogs: false,
                options:
                [
                    "--no-audio",
                    "--no-osd",
                    "--no-sub-autodetect-file",
                    "--no-spu",
                    "--no-video-title-show",
                    "--ignore-config",
                    "--verbose=0",
                ]);
        }

        if (_previewPlayer is null)
        {
            _previewPlayer = new MediaPlayer(_previewLibVlc);
            _lockCallback = LockVlcFrame;
            _displayCallback = DisplayVlcFrame;
            _previewPlayer.SetVideoCallbacks(_lockCallback, null, _displayCallback);
        }

        if (_vlcBufferWidth != width || _vlcBufferHeight != height || !HasVlcBuffer())
        {
            AllocateVlcBuffer(width, height);
            _previewPlayer.SetVideoFormat("RV32", _vlcBufferWidth, _vlcBufferHeight, _vlcBufferPitch);
        }
    }

    private async Task<Media?> CreateVlcPreviewMediaAsync(IFileMediaSource fileSource, CancellationToken cancellationToken)
    {
        if (_previewLibVlc is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(fileSource.Path) && File.Exists(fileSource.Path))
        {
            return new Media(_previewLibVlc, fileSource.Path, FromType.FromPath, [":no-audio", ":no-sub-autodetect-file"]);
        }

        StorageFile? file = await _filesService.ResolveFileAsync(fileSource).ConfigureAwait(false);
        if (file is null || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        string token = StorageApplicationPermissions.FutureAccessList.Add(file, PreviewFalMetadata);
        _previewFalToken = token;
        return new Media(_previewLibVlc, "winrt://" + token, FromType.FromLocation, [":no-audio", ":no-sub-autodetect-file"]);
    }

    private unsafe bool HasVlcBuffer() => _vlcBufferPtr is not null;

    private unsafe void AllocateVlcBuffer(uint width, uint height)
    {
        FreeVlcBuffer();
        uint pitch = ((width * 4u) + 31u) & ~31u;
        nuint byteCount = (nuint)pitch * height;
        _vlcBufferPtr = NativeMemory.AlignedAlloc(byteCount, 32);
        NativeMemory.Clear(_vlcBufferPtr, byteCount);
        _vlcBufferWidth = width;
        _vlcBufferHeight = height;
        _vlcBufferPitch = pitch;
    }

    private unsafe void FreeVlcBuffer()
    {
        if (_vlcBufferPtr is not null)
        {
            NativeMemory.AlignedFree(_vlcBufferPtr);
            _vlcBufferPtr = null;
        }

        _vlcBufferWidth = 0;
        _vlcBufferHeight = 0;
        _vlcBufferPitch = 0;
    }

    private unsafe IntPtr LockVlcFrame(IntPtr opaque, IntPtr planes)
    {
        if (_vlcBufferPtr is not null)
        {
            *(IntPtr*)planes = (IntPtr)_vlcBufferPtr;
        }

        return IntPtr.Zero;
    }

    private unsafe void DisplayVlcFrame(IntPtr opaque, IntPtr picture)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_vlcFrameLock)
        {
            if (!_vlcAcceptFrame || _vlcFrameReadyTcs is null || _vlcBufferPtr is null)
            {
                return;
            }

            int width = (int)_vlcBufferWidth;
            int height = (int)_vlcBufferHeight;
            int pitch = (int)_vlcBufferPitch;
            int tightlyPackedStride = width * 4;
            byte[] copy = new byte[tightlyPackedStride * height];

            byte* src = (byte*)_vlcBufferPtr;
            fixed (byte* dst = copy)
            {
                for (int y = 0; y < height; y++)
                {
                    System.Buffer.MemoryCopy(
                        src + (y * pitch),
                        dst + (y * tightlyPackedStride),
                        tightlyPackedStride,
                        tightlyPackedStride);
                }
            }

            _vlcLatestFrameBytes = copy;
            _vlcAcceptFrame = false;
            tcs = _vlcFrameReadyTcs;
        }

        tcs.TrySetResult(true);
    }

    private static async Task<bool> WaitForSeekableAsync(MediaPlayer player, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (player.Length > 0 && player.IsSeekable)
        {
            return true;
        }

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            if (player.Length > 0 && player.State is VLCState.Playing or VLCState.Paused)
            {
                return player.IsSeekable;
            }

            if (player.State == VLCState.Error)
            {
                return false;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        return player.Length > 0 && player.IsSeekable;
    }

    private static async Task<byte[]> ReadAllBytesAsync(IRandomAccessStream stream, CancellationToken cancellationToken)
    {
        stream.Seek(0);
        uint size = (uint)Math.Min(stream.Size, int.MaxValue);
        using DataReader reader = new(stream.GetInputStreamAt(0));
        uint loaded = await reader.LoadAsync(size).AsTask(cancellationToken).ConfigureAwait(false);
        byte[] bytes = new byte[loaded];
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static async Task<byte[]> EncodeBgraToPngAsync(
        byte[] bgraBytes,
        uint width,
        uint height,
        CancellationToken cancellationToken)
    {
        using InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(cancellationToken).ConfigureAwait(false);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            width,
            height,
            96,
            96,
            bgraBytes);
        await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
        return await ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static IRandomAccessStream CreateStreamFromBytes(byte[] bytes)
    {
        return new MemoryStream(bytes, writable: false).AsRandomAccessStream();
    }

    private byte[]? TryGetCachedBytes(long bucketIndex)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(bucketIndex, out LinkedListNode<CacheEntry>? node))
            {
                _cacheOrder.Remove(node);
                _cacheOrder.AddFirst(node);
                return node.Value.Bytes;
            }
        }

        return null;
    }

    private void AddToCache(long bucketIndex, byte[] bytes)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(bucketIndex, out LinkedListNode<CacheEntry>? existing))
            {
                _cacheOrder.Remove(existing);
                existing.Value = new CacheEntry(bucketIndex, bytes);
                _cacheOrder.AddFirst(existing);
                return;
            }

            LinkedListNode<CacheEntry> node = new(new CacheEntry(bucketIndex, bytes));
            _cacheOrder.AddFirst(node);
            _cacheMap[bucketIndex] = node;

            while (_cacheMap.Count > MaxCachedFrames && _cacheOrder.Last is { } oldest)
            {
                _cacheOrder.RemoveLast();
                _cacheMap.Remove(oldest.Value.BucketIndex);
            }
        }
    }

    private void ClearCache()
    {
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _cacheOrder.Clear();
        }
    }

    private static void ReleaseMediaCompositionResources(MediaComposition? composition, MediaClip? clip)
    {
        composition?.Clips.Clear();
        _ = clip;
    }

    private void ReleaseVlcMediaResources(Media? media, string? falToken)
    {
        if (media is not null)
        {
            if (_previewPlayer is not null && ReferenceEquals(_previewPlayer.Media, media))
            {
                _previewPlayer.Stop();
            }

            media.Dispose();
        }

        if (!string.IsNullOrEmpty(falToken))
        {
            try
            {
                StorageApplicationPermissions.FutureAccessList.Remove(falToken);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to release preview FutureAccessList token.");
            }
        }
    }
}
