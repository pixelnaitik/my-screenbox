using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using CommunityToolkit.WinUI;
using Screenbox.Core.Contexts;
using Screenbox.Core.Enums;
using Screenbox.Core.Events;
using Screenbox.Core.Helpers;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Messages;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Xaml.Controls.Primitives;
using IMediaSource = Screenbox.Core.MediaSources.IMediaSource;

namespace Screenbox.Core.ViewModels;

public sealed partial class SeekBarViewModel :
    ObservableRecipient,
    IRecipient<TimeChangeOverrideMessage>,
    IRecipient<ChangeTimeRequestMessage>,
    IRecipient<PlayerControlsVisibilityChangedMessage>,
    IRecipient<QueueCurrentItemChangedMessage>,
    IRecipient<PropertyChangedMessage<PlayerVisibilityState>>,
    IRecipient<PropertyChangedMessage<WindowViewMode>>,
    IRecipient<SettingChangedMessage<PlaybackSettingsContext, bool>>,
    IRecipient<PropertyChangedMessage<IMediaPlayer?>>
{
    [ObservableProperty] public partial double Length { get; set; }

    [ObservableProperty] public partial double Time { get; set; }

    [ObservableProperty] public partial bool IsSeekable { get; set; }

    [ObservableProperty] public partial bool BufferingVisible { get; set; }

    [ObservableProperty] public partial double PreviewTime { get; set; }

    [ObservableProperty] public partial bool ShouldShowPreview { get; set; }

    [ObservableProperty] public partial bool HasVideoPreview { get; set; }

    [ObservableProperty] public partial bool IsFramePreviewEnabled { get; set; }

    [ObservableProperty] public partial bool IsCompactMode { get; set; }

    [ObservableProperty] public partial uint PreviewVideoWidth { get; set; }

    [ObservableProperty] public partial uint PreviewVideoHeight { get; set; }

    [ObservableProperty] public partial int PreviewMediaVersion { get; set; }

    [ObservableProperty] public partial bool ShouldHandleKeyDown { get; set; }

    [ObservableProperty] public partial ChapterCue? CurrentChapterCue { get; set; }

    [ObservableProperty] public partial IReadOnlyList<ChapterCue> Chapters { get; set; } = [];

    private TimeSpan NaturalDuration => TimeSpan.FromMilliseconds(Length);

    private TimeSpan Position
    {
        get => TimeSpan.FromMilliseconds(Time);
        set => Time = value.TotalMilliseconds;
    }

    private IMediaPlayer? MediaPlayer => _playerContext.MediaPlayer;

    private readonly PlaybackSettingsContext _playbackSettings;
    private readonly PlayerContext _playerContext;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly DispatcherQueueTimer _bufferingTimer;
    private readonly DispatcherQueueTimer _seekTimer;
    private readonly DispatcherQueueTimer _originalPositionTimer;
    private readonly IPlaybackProgressTracker _playbackProgressTracker;
    private readonly IVideoFramePreviewService _videoFramePreviewService;
    private TimeSpan _originalPosition;
    private TimeSpan? _lastTrackedPosition;
    private bool _explicitStart;
    private readonly GeneralSettingsContext? _generalSettings;
    private bool? _seekDirection;
    private bool _timeChangeOverride;
    private MediaViewModel? _currentItem;

    public SeekBarViewModel(
        PlaybackSettingsContext playbackSettings,
        IPlaybackProgressTracker playbackProgressTracker,
        IVideoFramePreviewService videoFramePreviewService,
        PlayerContext playerContext,
        GeneralSettingsContext? generalSettings = null)
    {
        _generalSettings = generalSettings;
        _playbackSettings = playbackSettings;
        _playbackProgressTracker = playbackProgressTracker;
        _videoFramePreviewService = videoFramePreviewService;
        _playerContext = playerContext;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _bufferingTimer = _dispatcherQueue.CreateTimer();
        _seekTimer = _dispatcherQueue.CreateTimer();
        _originalPositionTimer = _dispatcherQueue.CreateTimer();
        _originalPositionTimer.IsRepeating = false;
        ShouldShowPreview = true;
        ShouldHandleKeyDown = true;
        IsFramePreviewEnabled = _playbackSettings.EnableTimelinePreview;

        if (MediaPlayer != null)
        {
            SubscribePlayerEvents(MediaPlayer);
            SyncPreviewStateFromPlayer(MediaPlayer, sourceChanged: true);
        }

        Messenger.Register<TimeChangeOverrideMessage>(this);
        Messenger.Register<ChangeTimeRequestMessage>(this);
        Messenger.Register<PlayerControlsVisibilityChangedMessage>(this);
        Messenger.Register<QueueCurrentItemChangedMessage>(this);
        Messenger.Register<PropertyChangedMessage<PlayerVisibilityState>>(this);
        Messenger.Register<PropertyChangedMessage<WindowViewMode>>(this);
        Messenger.Register<SettingChangedMessage<PlaybackSettingsContext, bool>>(this);
        Messenger.Register<PropertyChangedMessage<IMediaPlayer?>>(this);
    }

    public void Receive(QueueCurrentItemChangedMessage message)
    {
        _seekTimer.Stop();
        _currentItem = message.Value;
        _explicitStart = message.StartPosition.HasValue;
        _lastTrackedPosition = message.StartPosition;
        if (_explicitStart)
        {
            Messenger.Send(new CloseNotificationMessage());
            _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyPendingStart);
            return;
        }
        if (message.Value != null && _playbackProgressTracker.IsLoaded)
        {
            RestoreLastPosition(message.Value);
        }
    }

    public void Receive(PropertyChangedMessage<PlayerVisibilityState> message)
    {
        ShouldHandleKeyDown = message.NewValue != PlayerVisibilityState.Visible;
    }

    public void Receive(PropertyChangedMessage<WindowViewMode> message)
    {
        if (message.Sender is not WindowContext) return;
        _dispatcherQueue.TryExecuteOrEnqueue(() => IsCompactMode = message.NewValue == WindowViewMode.Compact);
    }

    public void Receive(SettingChangedMessage<PlaybackSettingsContext, bool> message)
    {
        if (message.PropertyName != nameof(PlaybackSettingsContext.EnableTimelinePreview))
        {
            return;
        }

        _dispatcherQueue.TryExecuteOrEnqueue(() =>
        {
            IsFramePreviewEnabled = message.NewValue;
            UpdateHasVideoPreview();
        });
    }

    public void Receive(PlayerControlsVisibilityChangedMessage message)
    {
        if (!message.Value && ShouldShowPreview)
        {
            ShouldShowPreview = false;
        }
    }

    public async void Receive(PropertyChangedMessage<IMediaPlayer?> message)
    {
        if (message.Sender is not PlayerContext) return;

        if (message.OldValue is { } oldPlayer)
        {
            UnsubscribePlayerEvents(oldPlayer);
        }

        if (MediaPlayer != null)
        {
            SubscribePlayerEvents(MediaPlayer);
            SyncPreviewStateFromPlayer(MediaPlayer, sourceChanged: true);

            if (!_playbackProgressTracker.IsLoaded)
            {
                await _playbackProgressTracker.LoadFromDiskAsync();
                if (_currentItem != null)
                {
                    RestoreLastPosition(_currentItem);
                }
            }
        }
    }

    public void Receive(TimeChangeOverrideMessage message)
    {
        _timeChangeOverride = message.Value;
    }

    public void Receive(ChangeTimeRequestMessage message)
    {
        var result = UpdatePosition(message.Value, message.IsOffset, message.Debounce);
        message.Reply(result);
    }

    /// <summary>Commit the last drag value even for short seeks below the playback jitter threshold.</summary>
    public void CommitPointerSeek(double milliseconds)
    {
        if (!IsSeekable || MediaPlayer is null || Length <= 0) return;
        _lastTrackedPosition = null;
        Time = Math.Clamp(milliseconds, 0, Length);
        SetPlayerPosition(TimeSpan.FromMilliseconds(Time), false);
    }

    public void OnSeekBarPointerEvent(bool pressed)
    {
        _timeChangeOverride = pressed;
    }

    public void UpdatePreviewTime(double normalizedPosition)
    {
        normalizedPosition = Math.Clamp(normalizedPosition, 0, 1);
        PreviewTime = Math.Round(normalizedPosition * Length);
    }

    /// <summary>
    /// Attempts to retrieve a cached preview frame stream synchronously for immediate scrubbing feedback.
    /// </summary>
    public IRandomAccessStream? TryGetCachedPreviewFrame(TimeSpan position)
    {
        return HasVideoPreview ? _videoFramePreviewService.TryGetCachedFrameStream(position) : null;
    }

    /// <summary>
    /// Requests a preview frame stream for the specified timeline <paramref name="position"/>.
    /// </summary>
    public Task<IRandomAccessStream?> RequestPreviewFrameAsync(
        TimeSpan position,
        uint maxWidth = TimelinePreviewHelper.DefaultMaxWidth,
        uint maxHeight = TimelinePreviewHelper.DefaultMaxHeight,
        bool exactFrame = false,
        CancellationToken cancellationToken = default)
    {
        if (!HasVideoPreview)
        {
            return Task.FromResult<IRandomAccessStream?>(null);
        }

        return _videoFramePreviewService.GetFrameStreamAsync(position, maxWidth, maxHeight, exactFrame, cancellationToken);
    }

    /// <summary>
    /// Interprets a pointer wheel input and adjusts the media playback position accordingly.
    /// </summary>
    /// <remarks>
    /// The seek duration is determined by the following modifier keys:
    /// <list type="bullet">
    /// <item><description><see cref="VirtualKeyModifiers.None"/>: Uses the default step.</description></item>
    /// <item><description><see cref="VirtualKeyModifiers.Control"/>: Increases the step.</description></item>
    /// <item><description><see cref="VirtualKeyModifiers.Shift"/>: Decreases the step.</description></item>
    /// </list>
    /// </remarks>
    /// <param name="pointerWheelDelta">The pointer wheel delta value.</param>
    /// <param name="modifiers">A bitwise combination of the enumeration values that specifies the modifier keys held during the change.</param>
    /// <param name="isTouchpad"><see langword="true"/> if the input originated from a touchpad;
    /// <see langword="false"/> if from a mouse; or <see langword="null"/> to detect automatically via delta heuristics.</param>
    public void OnSeekBarPointerWheelChanged(double pointerWheelDelta, VirtualKeyModifiers modifiers, bool? isTouchpad = null)
    {
        if (!IsSeekable || MediaPlayer is null) return;

        int delta = modifiers switch
        {
            VirtualKeyModifiers.Control => 10_000,
            VirtualKeyModifiers.Shift => 2_000,
            _ => 5_000
        };

        bool touchpad = isTouchpad ?? TouchpadHelper.IsTouchpadDelta(pointerWheelDelta);
        int signedDelta = touchpad
            ? (pointerWheelDelta < 0 ? delta : -delta)
            : (pointerWheelDelta > 0 ? delta : -delta);
        var result = UpdatePosition(TimeSpan.FromMilliseconds(signedDelta), isOffset: true, debounce: true);
        TimeSpan offset = result.NewPosition - result.OriginalPosition;
        string extra = $"{(offset > TimeSpan.Zero ? '+' : string.Empty)}{Humanizer.ToDuration(offset)}";

        Messenger.SendPositionStatus(result.NewPosition, result.NaturalDuration, extra);
    }

    public void OnSeekBarValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        var newPosition = TimeSpan.FromMilliseconds(args.NewValue);
        // Only update player position when there is a user interaction.
        // SeekBar should have OneWay binding to Time, so when Time changes and invokes
        // this handler, Time = args.NewValue. The only exception is when the change is
        // coming from user.
        // We can detect user interaction by checking if Time != args.NewValue
        if (IsSeekable && MediaPlayer != null && Math.Abs(Time - args.NewValue) > 50)
        {
            Time = args.NewValue;
            double currentMs = MediaPlayer.Position.TotalMilliseconds;
            double newDiffMs = Math.Abs(args.NewValue - currentMs);
            bool shouldUpdate = newDiffMs > 400;
            bool shouldOverride = _timeChangeOverride && newDiffMs > 100;
            bool paused = MediaPlayer.PlaybackState is MediaPlaybackState.Paused or MediaPlaybackState.Buffering;
            if (shouldUpdate || paused || shouldOverride)
            {
                SetPlayerPosition(newPosition, true);
            }
        }

        UpdateProgress(newPosition);
    }

    /// <summary>
    /// Seeks the media playback position to the specified chapter.
    /// </summary>
    /// <param name="chapter">The chapter to seek.</param>
    [RelayCommand]
    private void SeekToChapter(ChapterCue chapter)
    {
        Messenger.Send(new ChangeTimeRequestMessage(chapter.StartTime, debounce: false));
    }

    private void RestoreLastPosition(MediaViewModel media)
    {
        if (_explicitStart || _generalSettings?.PrivateSession == true || !_playbackSettings.PersistPlaybackPosition) return;

        TimeSpan lastPosition = _playbackProgressTracker.GetPosition(media.Location);
        if (lastPosition <= TimeSpan.Zero) return;
        if (_playbackSettings.RestorePlaybackPosition)
        {
            _lastTrackedPosition = lastPosition;
            _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyPendingStart);
        }
        else
        {
            Messenger.Send(new NotificationMessage(
                NotificationLevel.Info,
                NotificationKind.ResumePosition,
                actionContent: Humanizer.ToDuration(lastPosition),
                actionCommand: new RelayCommand(() =>
                {
                    Messenger.Send(new CloseNotificationMessage());
                    Messenger.Send(new ChangeTimeRequestMessage(lastPosition, debounce: false));
                })));
        }
    }

    private PositionChangedResult UpdatePosition(TimeSpan position, bool isOffset, bool debounce)
    {
        _lastTrackedPosition = null;
        TimeSpan currentPosition = Position;

        if (isOffset && position != TimeSpan.Zero)
        {
            bool isSeekingForward = position > TimeSpan.Zero;

            // If direction changed, treat this as the start of a new seek gesture.
            if (_seekDirection != isSeekingForward)
            {
                _originalPosition = currentPosition;
                _seekDirection = isSeekingForward;
            }

            _originalPositionTimer.Debounce(() => _originalPosition = currentPosition, TimeSpan.FromSeconds(1), true);
        }
        else
        {
            _originalPositionTimer.Stop();
            _originalPosition = currentPosition;
            _seekDirection = null;
        }

        // Assume UI thread
        Position = isOffset ? (currentPosition + position) switch
        {
            var newPosition when newPosition < TimeSpan.Zero => TimeSpan.Zero,
            var newPosition when newPosition > NaturalDuration => NaturalDuration,
            var newPosition => newPosition
        } : position;
        SetPlayerPosition(Position, debounce);

        return new PositionChangedResult(currentPosition, Position, _originalPosition, NaturalDuration);
    }

    private void SetPlayerPosition(TimeSpan position, bool debounce)
    {
        if (!IsSeekable || MediaPlayer == null) return;
        if (debounce)
        {
            _seekTimer.Debounce(() => MediaPlayer.Position = position, TimeSpan.FromMilliseconds(50));
        }
        else
        {
            _seekTimer.Stop();
            MediaPlayer.Position = position;
        }
    }

    private void SubscribePlayerEvents(IMediaPlayer player)
    {
        player.PlaybackStateChanged += OnPlaybackStateChanged;
        player.NaturalDurationChanged += OnNaturalDurationChanged;
        player.NaturalVideoSizeChanged += OnNaturalVideoSizeChanged;
        player.PositionChanged += OnPositionChanged;
        player.ChapterChanged += OnChapterChanged;
        player.MediaEnded += OnEndReached;
        player.BufferingStarted += OnBufferingStarted;
        player.BufferingEnded += OnBufferingEnded;
        player.PlaybackItemChanged += OnPlaybackItemChanged;
        player.CanSeekChanged += OnCanSeekChanged;
    }

    private void UnsubscribePlayerEvents(IMediaPlayer player)
    {
        player.PlaybackStateChanged -= OnPlaybackStateChanged;
        player.NaturalDurationChanged -= OnNaturalDurationChanged;
        player.NaturalVideoSizeChanged -= OnNaturalVideoSizeChanged;
        player.PositionChanged -= OnPositionChanged;
        player.ChapterChanged -= OnChapterChanged;
        player.MediaEnded -= OnEndReached;
        player.BufferingStarted -= OnBufferingStarted;
        player.BufferingEnded -= OnBufferingEnded;
        player.PlaybackItemChanged -= OnPlaybackItemChanged;
        player.CanSeekChanged -= OnCanSeekChanged;
    }

    private void UpdateHasVideoPreview()
    {
        IMediaPlayer? player = MediaPlayer;
        HasVideoPreview = IsFramePreviewEnabled &&
                          player is not null &&
                          player.NaturalVideoWidth > 0 &&
                          player.NaturalVideoHeight > 0 &&
                          player.PlaybackItem?.Source is IFileMediaSource &&
                          player.NaturalDuration > TimeSpan.Zero &&
                          player.CanSeek;
    }

    private void SyncPreviewStateFromPlayer(IMediaPlayer player, bool sourceChanged)
    {
        IMediaSource? source = player.PlaybackItem?.Source;
        TimeSpan duration = player.NaturalDuration;
        uint width = player.NaturalVideoWidth;
        uint height = player.NaturalVideoHeight;

        if (sourceChanged)
        {
            _videoFramePreviewService.Prepare(source, duration, width, height);
        }
        else
        {
            _videoFramePreviewService.UpdateMetadata(duration, width, height);
        }

        _dispatcherQueue.TryEnqueue(() =>
        {
            if (sourceChanged)
            {
                PreviewMediaVersion++;
            }

            if (duration > TimeSpan.Zero)
            {
                Length = duration.TotalMilliseconds;
            }

            IsSeekable = player.CanSeek;
            ApplyPendingStart();
            PreviewVideoWidth = width;
            PreviewVideoHeight = height;
            UpdateHasVideoPreview();
        });
    }

    private void OnNaturalVideoSizeChanged(IMediaPlayer sender, EventArgs args)
    {
        SyncPreviewStateFromPlayer(sender, sourceChanged: false);
    }

    private void OnCanSeekChanged(IMediaPlayer sender, EventArgs args)
    {
        _videoFramePreviewService.UpdateMetadata(sender.NaturalDuration, sender.NaturalVideoWidth, sender.NaturalVideoHeight);
        _dispatcherQueue.TryEnqueue(() =>
        {
            IsSeekable = sender.CanSeek;
            ApplyPendingStart();
            UpdateHasVideoPreview();
        });
    }

    private void OnPlaybackStateChanged(IMediaPlayer sender, ValueChangedEventArgs<MediaPlaybackState> args)
    {
        if (args.NewValue is MediaPlaybackState.Playing or MediaPlaybackState.Paused)
        {
            _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyPendingStart);
        }
    }

    private void ApplyPendingStart()
    {
        if (_lastTrackedPosition is not { } target || !IsSeekable ||
            MediaPlayer is not { CanSeek: true } player ||
            player.PlaybackState is not (MediaPlaybackState.Playing or MediaPlaybackState.Paused) ||
            player.NaturalDuration <= TimeSpan.Zero || player.PlaybackItem?.Source.Location != _currentItem?.Location) return;

        _lastTrackedPosition = null;
        SetPlayerPosition(target, false);
    }

    private void OnPlaybackItemChanged(IMediaPlayer sender, object? args)
    {
        _seekTimer.Stop();
        if (sender.PlaybackItem == null)
        {
            _videoFramePreviewService.Prepare(null, TimeSpan.Zero, 0, 0);
            _dispatcherQueue.TryEnqueue(() =>
            {
                IsSeekable = false;
                Time = 0;
                CurrentChapterCue = null;
                Chapters = [];
                HasVideoPreview = false;
                PreviewVideoWidth = 0;
                PreviewVideoHeight = 0;
                PreviewMediaVersion++;
            });
        }
        else
        {
            _videoFramePreviewService.Prepare(
                sender.PlaybackItem.Source,
                sender.NaturalDuration,
                sender.NaturalVideoWidth,
                sender.NaturalVideoHeight);
            _dispatcherQueue.TryEnqueue(() =>
            {
                Time = 0;
                CurrentChapterCue = null;
                Chapters = [];
                PreviewVideoWidth = sender.NaturalVideoWidth;
                PreviewVideoHeight = sender.NaturalVideoHeight;
                PreviewMediaVersion++;
                UpdateHasVideoPreview();
            });
        }
    }

    private void OnBufferingEnded(IMediaPlayer sender, object? args)
    {
        _bufferingTimer.Stop();
        _dispatcherQueue.TryEnqueue(() => BufferingVisible = false);
    }

    private void OnBufferingStarted(IMediaPlayer sender, object? args)
    {
        // When the player is paused, the following still triggers a buffering
        if (sender.Position == sender.NaturalDuration)
            return;

        // Only show buffering if it takes more than 0.5s
        _bufferingTimer.Debounce(() => BufferingVisible = true, TimeSpan.FromSeconds(0.5));
    }

    private void OnPositionChanged(IMediaPlayer sender, object? args)
    {
        if (_seekTimer.IsRunning || _timeChangeOverride) return;
        _dispatcherQueue.TryEnqueue(() =>
        {
            Time = sender.Position.TotalMilliseconds;
        });
    }

    private void OnChapterChanged(IMediaPlayer sender, ValueChangedEventArgs<ChapterCue?> args)
    {
        // Small delay to prevent boundary retriggers.
        _originalPositionTimer.Debounce(() =>
        {
            CurrentChapterCue = args.NewValue;
        }, TimeSpan.FromMilliseconds(100));
    }

    private void OnNaturalDurationChanged(IMediaPlayer sender, object? args)
    {
        // Natural duration can fluctuate during playback
        // Do not rely on this event to detect media changes
        _videoFramePreviewService.UpdateMetadata(sender.NaturalDuration, sender.NaturalVideoWidth, sender.NaturalVideoHeight);
        _dispatcherQueue.TryEnqueue(() =>
        {
            Length = sender.NaturalDuration.TotalMilliseconds;
            IsSeekable = sender.CanSeek;
            ApplyPendingStart();
            PreviewVideoWidth = sender.NaturalVideoWidth;
            PreviewVideoHeight = sender.NaturalVideoHeight;
            UpdateHasVideoPreview();
            UpdateChapters(sender.PlaybackItem?.Chapters);
        });
    }

    private void OnEndReached(IMediaPlayer sender, object? args)
    {
        if (!_timeChangeOverride)
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                // Check if Time is close enough to Length. Sometimes a new file is already loaded at this point.
                if (Length - Time is > 0 and < 400)
                {
                    // Round Time to Length to avoid gap at the end
                    Time = Length;
                }
            });
        }
    }

    private void UpdateChapters(IReadOnlyList<ChapterCue>? chapterList)
    {
        Chapters = chapterList is { Count: > 0 } ? new List<ChapterCue>(chapterList) : [];
    }

    private void UpdateProgress(TimeSpan position)
    {
        if (_generalSettings?.PrivateSession == true || !_playbackSettings.PersistPlaybackPosition ||
            _currentItem == null || NaturalDuration <= TimeSpan.FromMinutes(1) ||
            DateTimeOffset.Now - _playbackProgressTracker.LastUpdated <= TimeSpan.FromSeconds(3))
            return;

        if (position > TimeSpan.FromSeconds(30) && position + TimeSpan.FromSeconds(10) < NaturalDuration)
        {
            _playbackProgressTracker.UpdateProgress(_currentItem.Location, position);
        }
        else if (position > TimeSpan.FromSeconds(5))
        {
            _playbackProgressTracker.RemovePosition(_currentItem.Location);
        }
    }
}
