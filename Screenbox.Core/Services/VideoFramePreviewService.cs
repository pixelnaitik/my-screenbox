using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using LibVLCSharp.Shared;
using Microsoft.Extensions.Logging;
using Screenbox.Core.Helpers;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Messages;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Screenbox.Core.Services;

/// <summary>
/// Extracts and caches real video frame thumbnails for timeline hover scrubbing without
/// interrupting or seeking the main playback pipeline.
/// Uses an in-memory LRU cache backed by a self-healing disk cache in <c>LocalCacheFolder</c>,
/// Windows Media Foundation (<see cref="MediaComposition"/>) as the fast primary backend,
/// and an isolated headless LibVLC memory-buffer decoder as fallback for unsupported formats.
/// </summary>
public sealed partial class VideoFramePreviewService : IVideoFramePreviewService, IRecipient<SuspendingMessage>
{
    private const int MaxCachedFrames = 120;
    private const int MaxExactCachedFrames = 24;
    private const int MaxDiskCacheFolders = 30;
    private const long MaxDiskCacheBytes = 50L * 1024L * 1024L;
    private const int SuspectedSolidBlackByteThreshold = 4096;
    private const int MaxBlackVlcFramesToSkip = 8;
    private const int MediaCompositionBlackFallbackLimit = 2;
    private const string DiskCacheFolderName = "TimelinePreviews";
    private const string PreviewFalMetadata = "preview";
    private const uint DefaultTargetWidth = TimelinePreviewHelper.DefaultMaxWidth;
    private const uint DefaultTargetHeight = TimelinePreviewHelper.DefaultMaxHeight;

    private readonly IFilesService _filesService;
    private readonly ILogger<VideoFramePreviewService> _logger;
    private readonly SemaphoreSlim _decodeGate = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<long, LinkedListNode<CacheEntry>> _cacheMap = new();
    private readonly LinkedList<CacheEntry> _cacheOrder = new();
    private readonly Dictionary<long, LinkedListNode<CacheEntry>> _exactCacheMap = new();
    private readonly LinkedList<CacheEntry> _exactCacheOrder = new();

    private IMediaSource? _currentSource;
    private string? _diskCacheKey;
    private string? _diskCacheRootPath;
    private TimeSpan _duration;
    private uint _videoWidth;
    private uint _videoHeight;
    private int _generation;
    private bool _disposed;

    // MediaComposition backend state (lazily created on first hover)
    private MediaComposition? _composition;
    private MediaClip? _clip;
    private bool _mediaCompositionFailed;
    private int _mediaCompositionBlackFallbackCount;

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
    private byte[]? _vlcLastBlackFrameBytes;
    private int _vlcSkipBlackFramesRemaining;
    private bool _vlcAcceptFrame;
    private TaskCompletionSource<bool>? _vlcFrameReadyTcs;
    private MediaPlayer.LibVLCVideoLockCb? _lockCallback;
    private MediaPlayer.LibVLCVideoDisplayCb? _displayCallback;

    private readonly record struct CacheEntry(long BucketIndex, byte[] Bytes);
    private readonly record struct ExtractedFrame(byte[] Bytes, bool IsBlack);

    public VideoFramePreviewService(IFilesService filesService, ILogger<VideoFramePreviewService> logger)
    {
        _filesService = filesService;
        _logger = logger;
        _diskCacheRootPath = TryResolveDiskCacheRoot();

        WeakReferenceMessenger.Default.Register<SuspendingMessage>(this);
    }

    public void Receive(SuspendingMessage message)
    {
        message.Reply(ReleaseRuntimeResourcesAsync());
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
        _diskCacheKey = null;
        _duration = duration;
        _videoWidth = videoWidth;
        _videoHeight = videoHeight;
        _mediaCompositionFailed = false;
        _mediaCompositionBlackFallbackCount = 0;
        _vlcFallbackFailed = false;

        ClearCache();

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

        if (source is IFileMediaSource fileSource)
        {
            int gen = Volatile.Read(ref _generation);
            _ = Task.Run(() => InitializeDiskCacheKeyAndPruneAsync(fileSource, gen));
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
        bool exactFrame = false,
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
            return null;
        }

        if (exactFrame)
        {
            return await GetExactFrameStreamAsync(fileSource, position, duration, maxWidth, maxHeight, cancellationToken)
                .ConfigureAwait(false);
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

            cached = TryGetCachedBytes(bucketIndex);
            if (cached is not null)
            {
                return CreateStreamFromBytes(cached);
            }

            // Probe each miss once, away from the pointer event thread. Recheck ownership
            // after the read so a file switch cannot populate the next video's cache.
            if (_diskCacheKey is { } cacheKey)
            {
                byte[]? diskBytes = await Task.Run(() => TryReadFromDiskCache(cacheKey, bucketIndex), cancellationToken)
                    .ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested || requestGeneration != Volatile.Read(ref _generation))
                {
                    return null;
                }

                if (diskBytes is not null && !await IsLikelySolidBlackImageAsync(diskBytes, cancellationToken).ConfigureAwait(false))
                {
                    AddToCache(bucketIndex, diskBytes);
                    return CreateStreamFromBytes(diskBytes);
                }
            }

            ExtractedFrame? frame = await ExtractFrameAsync(
                fileSource,
                bucketTime,
                maxWidth,
                maxHeight,
                exactFrame: false,
                requestGeneration,
                cancellationToken).ConfigureAwait(false);

            if (frame is not { Bytes.Length: > 0 } extracted || requestGeneration != Volatile.Read(ref _generation))
            {
                return null;
            }

            AddToCache(bucketIndex, extracted.Bytes);
            if (!extracted.IsBlack && _diskCacheKey is { } activeKey)
            {
                byte[] persistBytes = extracted.Bytes;
                _ = Task.Run(() => TryWriteToDiskCache(activeKey, bucketIndex, persistBytes));
            }

            return CreateStreamFromBytes(extracted.Bytes);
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

    private async Task<IRandomAccessStream?> GetExactFrameStreamAsync(
        IFileMediaSource fileSource,
        TimeSpan position,
        TimeSpan duration,
        uint maxWidth,
        uint maxHeight,
        CancellationToken cancellationToken)
    {
        TimeSpan clamped = TimelinePreviewHelper.ClampPosition(position, duration);
        long exactSlot = clamped.Ticks;
        byte[]? cached = TryGetExactCachedBytes(exactSlot);
        if (cached is not null)
        {
            return CreateStreamFromBytes(cached);
        }

        int requestGeneration = Volatile.Read(ref _generation);
        bool acquired = false;
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
        try
        {
            await _decodeGate.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            acquired = true;

            if (_disposed || timeoutCts.IsCancellationRequested || requestGeneration != Volatile.Read(ref _generation))
            {
                return null;
            }

            cached = TryGetExactCachedBytes(exactSlot);
            if (cached is not null)
            {
                return CreateStreamFromBytes(cached);
            }

            ExtractedFrame? frame = await ExtractFrameAsync(
                fileSource,
                clamped,
                maxWidth,
                maxHeight,
                exactFrame: true,
                requestGeneration,
                timeoutCts.Token).ConfigureAwait(false);

            if (frame is not { Bytes.Length: > 0 } extracted || timeoutCts.IsCancellationRequested || requestGeneration != Volatile.Read(ref _generation))
            {
                return null;
            }

            if (extracted.IsBlack)
            {
                return null;
            }

            AddToExactCache(exactSlot, extracted.Bytes);
            return CreateStreamFromBytes(extracted.Bytes);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to extract exact timeline preview frame at {Position}.", clamped);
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
        WeakReferenceMessenger.Default.UnregisterAll(this);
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

    private async Task ReleaseRuntimeResourcesAsync()
    {
        if (_disposed)
        {
            return;
        }

        ClearCache();
        await _decodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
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
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private async Task InitializeDiskCacheKeyAndPruneAsync(IFileMediaSource fileSource, int generation)
    {
        if (_diskCacheRootPath is null || _disposed)
        {
            return;
        }

        try
        {
            ulong size = 0;
            long modifiedTicks = 0;
            if (!string.IsNullOrEmpty(fileSource.Path) && File.Exists(fileSource.Path))
            {
                FileInfo info = new(fileSource.Path);
                size = (ulong)Math.Max(0, info.Length);
                modifiedTicks = info.LastWriteTimeUtc.Ticks;
            }
            else if (await _filesService.ResolveFileAsync(fileSource).ConfigureAwait(false) is { } file)
            {
                BasicProperties props = await file.GetBasicPropertiesAsync().AsTask().ConfigureAwait(false);
                size = props.Size;
                modifiedTicks = props.DateModified.UtcTicks;
            }

            if (generation == Volatile.Read(ref _generation) && size > 0)
            {
                _diskCacheKey = TimelinePreviewHelper.ComputeDiskCacheKey(fileSource.Location, size, modifiedTicks);
            }

            PruneDiskCache(_diskCacheRootPath);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Skipped disk preview cache initialization.");
        }
    }

    private static string? TryResolveDiskCacheRoot()
    {
        try
        {
            string root = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, DiskCacheFolderName);
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception)
        {
            // Running unpackaged (e.g., unit tests) without LocalCacheFolder.
            return null;
        }
    }

    private byte[]? TryReadFromDiskCache(string cacheKey, long bucketIndex)
    {
        if (_diskCacheRootPath is null)
        {
            return null;
        }

        try
        {
            string filePath = Path.Combine(_diskCacheRootPath, cacheKey, $"{bucketIndex}.img");
            if (!File.Exists(filePath))
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
            {
                return null;
            }

            Directory.SetLastAccessTimeUtc(Path.GetDirectoryName(filePath)!, DateTime.UtcNow);
            return bytes;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void TryWriteToDiskCache(string cacheKey, long bucketIndex, byte[] bytes)
    {
        if (_diskCacheRootPath is null || bytes.Length == 0)
        {
            return;
        }

        try
        {
            string dir = Path.Combine(_diskCacheRootPath, cacheKey);
            Directory.CreateDirectory(dir);
            string finalPath = Path.Combine(dir, $"{bucketIndex}.img");
            string tempPath = finalPath + ".tmp";
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to persist timeline preview frame to disk cache.");
        }
    }

    private static void PruneDiskCache(string rootPath)
    {
        try
        {
            if (!Directory.Exists(rootPath))
            {
                return;
            }

            DirectoryInfo root = new(rootPath);
            var folders = root.GetDirectories()
                .Select(d =>
                {
                    long totalBytes = 0;
                    try
                    {
                        foreach (FileInfo file in d.EnumerateFiles())
                        {
                            totalBytes += file.Length;
                        }
                    }
                    catch (Exception)
                    {
                        // Ignore unreadable entries during best-effort pruning.
                    }

                    return (Info: d, Bytes: totalBytes, LastAccess: d.LastAccessTimeUtc);
                })
                .OrderByDescending(static entry => entry.LastAccess)
                .ToList();

            long runningBytes = 0;
            for (int i = 0; i < folders.Count; i++)
            {
                runningBytes += folders[i].Bytes;
                if (i >= MaxDiskCacheFolders || runningBytes > MaxDiskCacheBytes)
                {
                    try
                    {
                        folders[i].Info.Delete(recursive: true);
                    }
                    catch (Exception)
                    {
                        // Ignore locked cache directory.
                    }
                }
            }
        }
        catch (Exception)
        {
            // Non-critical self-healing cache pruning.
        }
    }

    private async Task<ExtractedFrame?> ExtractFrameAsync(
        IFileMediaSource fileSource,
        TimeSpan targetTime,
        uint maxWidth,
        uint maxHeight,
        bool exactFrame,
        int generation,
        CancellationToken cancellationToken)
    {
        ExtractedFrame? blackFallback = null;

        if (!_mediaCompositionFailed)
        {
            ExtractedFrame? mfFrame = await TryExtractWithMediaCompositionAsync(
                fileSource,
                targetTime,
                maxWidth,
                maxHeight,
                exactFrame,
                generation,
                cancellationToken).ConfigureAwait(false);
            if (mfFrame is { } mf)
            {
                if (!mf.IsBlack)
                {
                    _mediaCompositionBlackFallbackCount = 0;
                    return mf;
                }

                // Some containers/codecs silently return solid-black frames for NearestKeyFrame.
                // Retry once with NearestFrame before falling back to software LibVLC decoding.
                if (!exactFrame && !cancellationToken.IsCancellationRequested && generation == Volatile.Read(ref _generation))
                {
                    ExtractedFrame? exactMf = await TryExtractWithMediaCompositionAsync(
                        fileSource,
                        targetTime,
                        maxWidth,
                        maxHeight,
                        exactFrame: true,
                        generation,
                        cancellationToken).ConfigureAwait(false);
                    if (exactMf is { } refined && !refined.IsBlack)
                    {
                        _mediaCompositionBlackFallbackCount = 0;
                        return refined;
                    }
                }

                blackFallback = mf;
            }
        }

        if (!_vlcFallbackFailed && !cancellationToken.IsCancellationRequested && generation == Volatile.Read(ref _generation))
        {
            ExtractedFrame? vlcFrame = await TryExtractWithLibVlcAsync(
                fileSource,
                targetTime,
                maxWidth,
                maxHeight,
                exactFrame,
                generation,
                cancellationToken).ConfigureAwait(false);
            if (vlcFrame is { } vlc)
            {
                if (!vlc.IsBlack)
                {
                    if (blackFallback is not null && ++_mediaCompositionBlackFallbackCount >= MediaCompositionBlackFallbackLimit)
                    {
                        _mediaCompositionFailed = true;
                    }

                    return vlc;
                }

                blackFallback ??= vlc;
            }
        }

        return blackFallback;
    }

    private async Task<ExtractedFrame?> TryExtractWithMediaCompositionAsync(
        IFileMediaSource fileSource,
        TimeSpan targetTime,
        uint maxWidth,
        uint maxHeight,
        bool exactFrame,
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

            TimeSpan safeTime = TimelinePreviewHelper.ClampPosition(targetTime, _composition.Duration);
            (uint targetWidth, uint targetHeight) = TimelinePreviewHelper.ComputePreviewSize(
                _videoWidth,
                _videoHeight,
                maxWidth,
                maxHeight);

            VideoFramePrecision precision = exactFrame
                ? VideoFramePrecision.NearestFrame
                : VideoFramePrecision.NearestKeyFrame;

            using ImageStream? imageStream = await _composition
                .GetThumbnailAsync(safeTime, (int)targetWidth, (int)targetHeight, precision)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);

            if (imageStream is null || imageStream.Size == 0)
            {
                return null;
            }

            byte[] bytes = await ReadAllBytesAsync(imageStream, cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            bool isBlack = await IsLikelySolidBlackImageAsync(bytes, cancellationToken).ConfigureAwait(false);
            return new ExtractedFrame(bytes, isBlack);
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

    private async Task<ExtractedFrame?> TryExtractWithLibVlcAsync(
        IFileMediaSource fileSource,
        TimeSpan bucketTime,
        uint maxWidth,
        uint maxHeight,
        bool exactFrame,
        int generation,
        CancellationToken cancellationToken)
    {
        EventHandler<MediaPlayerTimeChangedEventArgs>? timeHandler = null;
        try
        {
            (uint targetWidth, uint targetHeight) = TimelinePreviewHelper.ComputePreviewSize(
                _videoWidth,
                _videoHeight,
                maxWidth,
                maxHeight);

            try
            {
                EnsureVlcPreviewPlayer(targetWidth, targetHeight);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to initialize headless LibVLC preview decoder.");
                _vlcFallbackFailed = true;
                return null;
            }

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
            TaskCompletionSource<bool> seekReachedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> frameTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

            bool seeking = false;
            long previousMs = 0;
            if (targetMs >= 500)
            {
                long tightToleranceMs = exactFrame ? 1000 : 2500;
                timeHandler = (_, args) =>
                {
                    if (!Volatile.Read(ref seeking))
                    {
                        return;
                    }

                    long diff = Math.Abs(args.Time - targetMs);
                    bool timeMoved = Math.Abs(args.Time - previousMs) >= 150;
                    if (diff <= 450 || (timeMoved && diff <= tightToleranceMs))
                    {
                        seekReachedTcs.TrySetResult(true);
                    }
                };
                _previewPlayer.TimeChanged += timeHandler;
            }

            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = false;
                _vlcLatestFrameBytes = null;
                _vlcLastBlackFrameBytes = null;
                _vlcSkipBlackFramesRemaining = MaxBlackVlcFramesToSkip;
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

            bool ready = await WaitForSeekableAsync(_previewPlayer, TimeSpan.FromSeconds(2.5), cancellationToken).ConfigureAwait(false);
            if (!ready || generation != Volatile.Read(ref _generation))
            {
                return null;
            }

            // Ignore clock events from the previous preview when reusing a paused decoder.
            previousMs = _previewPlayer.Time;
            Volatile.Write(ref seeking, true);
            _previewPlayer.Time = targetMs;

            if (targetMs >= 500)
            {
                using CancellationTokenSource seekTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                seekTimeout.CancelAfter(TimeSpan.FromMilliseconds(exactFrame ? 1200 : 1500));
                try
                {
                    await using CancellationTokenRegistration seekReg = seekTimeout.Token.Register(() => seekReachedTcs.TrySetResult(false));
                    bool reached = await seekReachedTcs.Task.ConfigureAwait(false);
                    if (!reached)
                    {
                        // Long-GOP streams snap to the preceding keyframe several seconds earlier; accept if close enough.
                        long currentDiff = Math.Abs(_previewPlayer.Time - targetMs);
                        if (currentDiff > 10_000)
                        {
                            _previewPlayer.SetPause(true);
                            return null;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        _previewPlayer.SetPause(true);
                        return null;
                    }
                }
            }

            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = true;
            }

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            await using CancellationTokenRegistration registration = timeoutCts.Token.Register(() => frameTcs.TrySetCanceled());

            bool timedOut = false;
            try
            {
                await frameTcs.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
            }

            _previewPlayer.SetPause(true);

            byte[]? bgraBytes;
            bool isBlack;
            lock (_vlcFrameLock)
            {
                _vlcAcceptFrame = false;
                if (_vlcLatestFrameBytes is not null)
                {
                    bgraBytes = _vlcLatestFrameBytes;
                    isBlack = TimelinePreviewHelper.IsSolidBlackBgra(bgraBytes);
                }
                else if (timedOut && _vlcLastBlackFrameBytes is not null)
                {
                    bgraBytes = _vlcLastBlackFrameBytes;
                    isBlack = true;
                }
                else
                {
                    bgraBytes = null;
                    isBlack = true;
                }

                _vlcLatestFrameBytes = null;
                _vlcLastBlackFrameBytes = null;
                _vlcFrameReadyTcs = null;
            }

            if (bgraBytes is null || generation != Volatile.Read(ref _generation))
            {
                return null;
            }

            byte[] pngBytes = await EncodeBgraToPngAsync(bgraBytes, _vlcBufferWidth, _vlcBufferHeight, cancellationToken).ConfigureAwait(false);
            return pngBytes.Length > 0 ? new ExtractedFrame(pngBytes, isBlack) : null;
        }
        catch (OperationCanceledException)
        {
            _previewPlayer?.SetPause(true);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Headless LibVLC preview extraction failed.");
            _previewPlayer?.Stop();
            return null;
        }
        finally
        {
            if (timeHandler is not null && _previewPlayer is not null)
            {
                _previewPlayer.TimeChanged -= timeHandler;
            }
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
                    "--avcodec-hw=none",
                    "--vout=vmem",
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
            return new Media(_previewLibVlc, fileSource.Path, FromType.FromPath, [":no-audio", ":no-sub-autodetect-file", ":avcodec-hw=none"]);
        }

        StorageFile? file = await _filesService.ResolveFileAsync(fileSource).ConfigureAwait(false);
        if (file is null || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        string token = StorageApplicationPermissions.FutureAccessList.Add(file, PreviewFalMetadata);
        _previewFalToken = token;
        return new Media(_previewLibVlc, "winrt://" + token, FromType.FromLocation, [":no-audio", ":no-sub-autodetect-file", ":avcodec-hw=none"]);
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

            if (TimelinePreviewHelper.IsSolidBlackBgra(copy) && _vlcSkipBlackFramesRemaining > 0)
            {
                _vlcSkipBlackFramesRemaining--;
                _vlcLastBlackFrameBytes = copy;
                return;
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
            if (player.Length > 0 && player.IsSeekable)
            {
                return true;
            }

            if (player.State == VLCState.Error)
            {
                return false;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        return player.Length > 0 && player.IsSeekable;
    }

    private static async Task<bool> IsLikelySolidBlackImageAsync(byte[] imageBytes, CancellationToken cancellationToken)
    {
        if (imageBytes.Length == 0)
        {
            return true;
        }

        if (imageBytes.Length >= SuspectedSolidBlackByteThreshold)
        {
            return false;
        }

        try
        {
            using IRandomAccessStream stream = CreateStreamFromBytes(imageBytes);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(false);
            PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(cancellationToken).ConfigureAwait(false);
            return TimelinePreviewHelper.IsSolidBlackBgra(pixelData.DetachPixelData());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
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

    private byte[]? TryGetCachedBytes(long bucketIndex) =>
        TryGetLruBytes(_cacheMap, _cacheOrder, bucketIndex);

    private byte[]? TryGetExactCachedBytes(long exactSlot) =>
        TryGetLruBytes(_exactCacheMap, _exactCacheOrder, exactSlot);

    private void AddToCache(long bucketIndex, byte[] bytes) =>
        AddToLruCache(_cacheMap, _cacheOrder, bucketIndex, bytes, MaxCachedFrames);

    private void AddToExactCache(long exactSlot, byte[] bytes) =>
        AddToLruCache(_exactCacheMap, _exactCacheOrder, exactSlot, bytes, MaxExactCachedFrames);

    private byte[]? TryGetLruBytes(
        Dictionary<long, LinkedListNode<CacheEntry>> map,
        LinkedList<CacheEntry> order,
        long key)
    {
        lock (_cacheLock)
        {
            if (map.TryGetValue(key, out LinkedListNode<CacheEntry>? node))
            {
                order.Remove(node);
                order.AddFirst(node);
                return node.Value.Bytes;
            }
        }

        return null;
    }

    private void AddToLruCache(
        Dictionary<long, LinkedListNode<CacheEntry>> map,
        LinkedList<CacheEntry> order,
        long key,
        byte[] bytes,
        int maxEntries)
    {
        lock (_cacheLock)
        {
            if (map.TryGetValue(key, out LinkedListNode<CacheEntry>? existing))
            {
                order.Remove(existing);
                existing.Value = new CacheEntry(key, bytes);
                order.AddFirst(existing);
                return;
            }

            LinkedListNode<CacheEntry> node = new(new CacheEntry(key, bytes));
            order.AddFirst(node);
            map[key] = node;

            while (map.Count > maxEntries && order.Last is { } oldest)
            {
                order.RemoveLast();
                map.Remove(oldest.Value.BucketIndex);
            }
        }
    }

    private void ClearCache()
    {
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _cacheOrder.Clear();
            _exactCacheMap.Clear();
            _exactCacheOrder.Clear();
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
