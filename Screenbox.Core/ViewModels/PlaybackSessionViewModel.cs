using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using Screenbox.Core.Contexts;
using Screenbox.Core.Enums;
using Screenbox.Core.Events;
using Screenbox.Core.Helpers;
using Screenbox.Core.Messages;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Windows.Foundation;
using Windows.System;

namespace Screenbox.Core.ViewModels;

public sealed partial class PlaybackSessionViewModel : ObservableRecipient,
    IRecipient<ChangePlaybackRateRequestMessage>,
    IRecipient<PropertyChangedMessage<IMediaPlayer?>>,
    IRecipient<SettingChangedMessage<PlaybackSettingsContext, string>>,
    IRecipient<QueueCurrentItemChangedMessage>,
    IRecipient<ResetPlaybackSessionMessage>
{
    public const string DefaultAspectRatio = "Fit";

    [ObservableProperty]
    public partial bool IsStatsForNerdsVisible { get; set; }

    [ObservableProperty]
    public partial double PlaybackRate { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<double> SpeedPresets { get; set; } = PlaybackSpeedHelper.DefaultPresets;

    [ObservableProperty]
    public partial double AudioTimingOffset { get; set; }

    [ObservableProperty]
    public partial double SubtitleTimingOffset { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial VideoTransform VideoTransform { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial string AspectRatio { get; set; }

    // Audio Equalizer state
    [ObservableProperty] public partial bool EqualizerEnabled { get; set; }
    [ObservableProperty] public partial int EqualizerPresetIndex { get; set; }
    [ObservableProperty] public partial double EqualizerPreAmp { get; set; }
    [ObservableProperty] public partial IReadOnlyList<EqualizerPresetInfo> EqualizerPresets { get; set; } = [];
    public float[] EqualizerBandGains { get; private set; } = new float[EqualizerHelper.BandCount];

    // Audio output device state
    [ObservableProperty] public partial IReadOnlyList<AudioOutputDeviceInfo> AudioOutputDevices { get; set; } = [];
    [ObservableProperty] public partial string SelectedAudioDeviceId { get; set; } = string.Empty;

    // Video adjustments state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomVideoAdjustments))]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial double VideoBrightness { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomVideoAdjustments))]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial double VideoContrast { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomVideoAdjustments))]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial double VideoSaturation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomVideoAdjustments))]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial double VideoHue { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomVideoAdjustments))]
    [NotifyCanExecuteChangedFor(nameof(ResetVideoSettingsCommand))]
    public partial double VideoGamma { get; set; }

    public bool HasCustomVideoAdjustments => !BuildVideoAdjustments().IsDefault;

    // A-B Loop state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAbLoopActive))]
    public partial TimeSpan? LoopPointA { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAbLoopActive))]
    public partial TimeSpan? LoopPointB { get; set; }

    public bool IsAbLoopActive => LoopPointA.HasValue && LoopPointB.HasValue && LoopPointB.Value > LoopPointA.Value;

    // Bookmarks for current media
    public ObservableCollection<MediaBookmark> Bookmarks { get; } = new();

    private bool CanResetVideoSettings =>
        VideoTransform != VideoTransform.Normal
        || !string.Equals(AspectRatio, DefaultAspectRatio, StringComparison.Ordinal)
        || HasCustomVideoAdjustments;

    private IMediaPlayer? MediaPlayer => _playerContext.MediaPlayer;

    private readonly PlayerContext _playerContext;
    private readonly PlaybackSettingsContext _playbackSettings;
    private readonly IBookmarkService _bookmarkService;
    private readonly DispatcherQueue _dispatcherQueue;
    private string? _currentLocation;
    private bool _applyingEq;

    public PlaybackSessionViewModel(
        PlayerContext playerContext,
        PlaybackSettingsContext playbackSettings,
        IBookmarkService bookmarkService)
    {
        _playerContext = playerContext;
        _playbackSettings = playbackSettings;
        _bookmarkService = bookmarkService;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        PlaybackRate = _playbackSettings.RememberPlaybackSpeed
            ? PlaybackSpeedHelper.Normalize(_playbackSettings.LastPlaybackRate)
            : PlaybackSpeedHelper.DefaultSpeed;
        SpeedPresets = _playbackSettings.GetPlaybackSpeedPresets();
        AudioTimingOffset = 0.0;
        SubtitleTimingOffset = 0.0;
        AspectRatio = DefaultAspectRatio;

        EqualizerEnabled = _playbackSettings.EqualizerEnabled;
        EqualizerPresetIndex = _playbackSettings.EqualizerPresetIndex;
        EqualizerPreAmp = _playbackSettings.EqualizerPreAmp;
        EqualizerBandGains = EqualizerHelper.ParseBands(_playbackSettings.EqualizerBands);
        SelectedAudioDeviceId = _playbackSettings.PreferredAudioDeviceId;

        VideoBrightness = _playbackSettings.VideoBrightness;
        VideoContrast = _playbackSettings.VideoContrast;
        VideoSaturation = _playbackSettings.VideoSaturation;
        VideoHue = _playbackSettings.VideoHue;
        VideoGamma = _playbackSettings.VideoGamma;

        if (MediaPlayer is { } existingPlayer)
        {
            AttachPlayer(existingPlayer);
        }

        Messenger.Register<ChangePlaybackRateRequestMessage>(this);
        Messenger.Register<PropertyChangedMessage<IMediaPlayer?>>(this);
        Messenger.Register<SettingChangedMessage<PlaybackSettingsContext, string>>(this);
        Messenger.Register<QueueCurrentItemChangedMessage>(this);
        Messenger.Register<ResetPlaybackSessionMessage>(this);
    }

    public void Receive(SettingChangedMessage<PlaybackSettingsContext, string> message)
    {
        if (message.PropertyName != nameof(PlaybackSettingsContext.PlaybackSpeedPresets))
        {
            return;
        }

        IReadOnlyList<double> updated = PlaybackSpeedHelper.ParsePresets(message.NewValue);
        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            SpeedPresets = updated;
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => SpeedPresets = updated);
        }
    }

    public void Receive(PropertyChangedMessage<IMediaPlayer?> message)
    {
        if (message.Sender is not PlayerContext)
            return;

        if (message.OldValue is { } oldPlayer)
        {
            oldPlayer.PlaybackRateChanged -= OnPlayerPlaybackRateChanged;
            oldPlayer.PositionChanged -= OnPlayerPositionChanged;
        }

        if (MediaPlayer is not { } newPlayer)
            return;

        AttachPlayer(newPlayer);
    }

    public async void Receive(QueueCurrentItemChangedMessage message)
    {
        _currentLocation = message.Value?.Location;
        await LoadBookmarksAsync();
    }

    public void Receive(ChangePlaybackRateRequestMessage message)
    {
        SetPlaybackRate(message.Value);
        message.Reply(PlaybackRate);
    }

    public void Receive(ResetPlaybackSessionMessage message)
    {
        ResetTimingOffsets();
        ResetVideoTransform();
        ClearAbLoop();
    }

    private void AttachPlayer(IMediaPlayer player)
    {
        player.PlaybackRateChanged -= OnPlayerPlaybackRateChanged;
        player.PositionChanged -= OnPlayerPositionChanged;
        player.PlaybackRateChanged += OnPlayerPlaybackRateChanged;
        player.PositionChanged += OnPlayerPositionChanged;

        player.PlaybackRate = PlaybackRate;
        player.AudioDelay = AudioTimingOffset;
        player.SubtitleDelay = SubtitleTimingOffset;

        if (!string.IsNullOrEmpty(SelectedAudioDeviceId))
        {
            player.AudioDeviceId = SelectedAudioDeviceId;
        }

        EqualizerPresets = player.GetEqualizerPresets();
        ApplyEqualizer();
        ApplyVideoAdjustments();
        RefreshAudioOutputDevices();
    }

    partial void OnPlaybackRateChanged(double value)
    {
        double normalized = PlaybackSpeedHelper.Normalize(value);
        if (!PlaybackSpeedHelper.AreClose(value, normalized))
        {
            PlaybackRate = normalized;
            return;
        }

        if (_playbackSettings.RememberPlaybackSpeed)
        {
            _playbackSettings.LastPlaybackRate = normalized;
        }

        if (MediaPlayer is null)
            return;

        MediaPlayer.PlaybackRate = normalized;
    }

    partial void OnAudioTimingOffsetChanged(double value)
    {
        if (MediaPlayer is null)
            return;

        MediaPlayer.AudioDelay = value;
    }

    partial void OnSubtitleTimingOffsetChanged(double value)
    {
        if (MediaPlayer is null)
            return;

        MediaPlayer.SubtitleDelay = value;
    }

    partial void OnEqualizerEnabledChanged(bool value)
    {
        _playbackSettings.EqualizerEnabled = value;
        ApplyEqualizer();
    }

    partial void OnEqualizerPreAmpChanged(double value)
    {
        if (_applyingEq) return;
        _playbackSettings.EqualizerPreAmp = value;
        ApplyEqualizer();
    }

    partial void OnVideoBrightnessChanged(double value)
    {
        _playbackSettings.VideoBrightness = value;
        ApplyVideoAdjustments();
    }

    partial void OnVideoContrastChanged(double value)
    {
        _playbackSettings.VideoContrast = value;
        ApplyVideoAdjustments();
    }

    partial void OnVideoSaturationChanged(double value)
    {
        _playbackSettings.VideoSaturation = value;
        ApplyVideoAdjustments();
    }

    partial void OnVideoHueChanged(double value)
    {
        _playbackSettings.VideoHue = value;
        ApplyVideoAdjustments();
    }

    partial void OnVideoGammaChanged(double value)
    {
        _playbackSettings.VideoGamma = value;
        ApplyVideoAdjustments();
    }

    partial void OnSelectedAudioDeviceIdChanged(string value)
    {
        _playbackSettings.PreferredAudioDeviceId = value;
        if (MediaPlayer is not null)
        {
            MediaPlayer.AudioDeviceId = string.IsNullOrEmpty(value) ? null : value;
        }
    }

    [RelayCommand]
    private void ToggleStatsForNerds()
    {
        IsStatsForNerdsVisible = !IsStatsForNerdsVisible;
    }

    [RelayCommand]
    private void SetPlaybackRate(double rate)
    {
        PlaybackRate = PlaybackSpeedHelper.Normalize(rate);
    }

    [RelayCommand]
    private void ResetPlaybackRate()
    {
        PlaybackRate = PlaybackSpeedHelper.DefaultSpeed;
    }

    public void SetEqualizerBand(int index, double gain)
    {
        if (index < 0 || index >= EqualizerHelper.BandCount)
        {
            return;
        }

        float clamped = (float)Math.Clamp(gain, EqualizerHelper.MinGain, EqualizerHelper.MaxGain);
        EqualizerBandGains[index] = clamped;
        EqualizerPresetIndex = -1;
        _playbackSettings.EqualizerPresetIndex = -1;
        _playbackSettings.EqualizerBands = EqualizerHelper.SerializeBands(EqualizerBandGains);
        OnPropertyChanged(nameof(EqualizerBandGains));
        ApplyEqualizer();
    }

    public void SelectEqualizerPreset(int presetIndex)
    {
        EqualizerPresetInfo? preset = null;
        for (int i = 0; i < EqualizerPresets.Count; i++)
        {
            if (EqualizerPresets[i].Index == presetIndex)
            {
                preset = EqualizerPresets[i];
                break;
            }
        }

        if (preset is null)
        {
            return;
        }

        _applyingEq = true;
        try
        {
            for (int i = 0; i < EqualizerHelper.BandCount; i++)
            {
                EqualizerBandGains[i] = i < preset.Bands.Count ? preset.Bands[i] : 0f;
            }

            EqualizerPreAmp = preset.PreAmp;
            EqualizerPresetIndex = preset.Index;

            _playbackSettings.EqualizerPresetIndex = preset.Index;
            _playbackSettings.EqualizerPreAmp = preset.PreAmp;
            _playbackSettings.EqualizerBands = EqualizerHelper.SerializeBands(EqualizerBandGains);
            OnPropertyChanged(nameof(EqualizerBandGains));
        }
        finally
        {
            _applyingEq = false;
        }

        ApplyEqualizer();
    }

    [RelayCommand]
    public void ResetEqualizer()
    {
        _applyingEq = true;
        try
        {
            EqualizerPresetIndex = -1;
            EqualizerPreAmp = 0.0;
            Array.Clear(EqualizerBandGains);
            _playbackSettings.EqualizerPresetIndex = -1;
            _playbackSettings.EqualizerPreAmp = 0.0;
            _playbackSettings.EqualizerBands = EqualizerHelper.DefaultBandsSerialized;
            OnPropertyChanged(nameof(EqualizerBandGains));
        }
        finally
        {
            _applyingEq = false;
        }

        ApplyEqualizer();
    }

    public void EnsureEqualizerPresetsLoaded()
    {
        if (MediaPlayer is null || EqualizerPresets.Count > 0)
        {
            return;
        }

        EqualizerPresets = MediaPlayer.GetEqualizerPresets();
    }

    public void RefreshAudioOutputDevices()
    {
        if (MediaPlayer is null)
        {
            return;
        }

        EnsureEqualizerPresetsLoaded();
        AudioOutputDevices = MediaPlayer.GetAudioOutputDevices();
    }

    [RelayCommand]
    public void ResetVideoAdjustments()
    {
        VideoBrightness = VideoAdjustments.DefaultBrightness;
        VideoContrast = VideoAdjustments.DefaultContrast;
        VideoSaturation = VideoAdjustments.DefaultSaturation;
        VideoHue = VideoAdjustments.DefaultHue;
        VideoGamma = VideoAdjustments.DefaultGamma;
        ApplyVideoAdjustments();
        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.VideoAdjustmentsReset).ShowMessage());
    }

    [RelayCommand]
    public void SetLoopPointA()
    {
        if (MediaPlayer is null) return;
        TimeSpan pos = MediaPlayer.Position;
        LoopPointA = pos;
        if (LoopPointB.HasValue && LoopPointB.Value <= pos)
        {
            LoopPointB = null;
        }

        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.LoopPointA, value: Humanizer.ToDuration(pos)).ShowMessage());
    }

    [RelayCommand]
    public void SetLoopPointB()
    {
        if (MediaPlayer is null) return;
        TimeSpan pos = MediaPlayer.Position;
        if (!LoopPointA.HasValue)
        {
            LoopPointA = TimeSpan.Zero;
        }

        if (pos <= LoopPointA.Value)
        {
            Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.InvalidLoopEnd, value: Humanizer.ToDuration(LoopPointA.Value)).ShowMessage());
            return;
        }

        LoopPointB = pos;
        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.LoopPointB, value: Humanizer.ToDuration(pos)).ShowMessage());
    }

    [RelayCommand]
    public void ClearAbLoop()
    {
        bool wasSet = LoopPointA.HasValue || LoopPointB.HasValue;
        LoopPointA = null;
        LoopPointB = null;
        if (wasSet)
        {
            Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.LoopCleared).ShowMessage());
        }
    }

    public async Task LoadBookmarksAsync()
    {
        string? location = _currentLocation;
        if (string.IsNullOrEmpty(location))
        {
            _dispatcherQueue.TryExecuteOrEnqueue(() => Bookmarks.Clear());
            return;
        }

        try
        {
            IReadOnlyList<MediaBookmark> items = await _bookmarkService.GetBookmarksAsync(location).ConfigureAwait(false);
            _dispatcherQueue.TryExecuteOrEnqueue(() =>
            {
                if (!string.Equals(_currentLocation, location, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                Bookmarks.Clear();
                foreach (MediaBookmark item in items)
                {
                    Bookmarks.Add(item);
                }
            });
        }
        catch (Exception)
        {
            // Non-fatal bookmark load failure.
        }
    }

    private DispatcherQueueTimer? _sleepTimer;

    public DateTimeOffset? SleepDeadline { get; private set; }

    /// <summary>Pause the active player when the timer expires, even if the queue advances.</summary>
    public void SetSleepTimer(int minutes)
    {
        _sleepTimer?.Stop();
        SleepDeadline = null;
        if (minutes <= 0) return;

        if (_sleepTimer is null)
        {
            _sleepTimer = _dispatcherQueue.CreateTimer();
            _sleepTimer.IsRepeating = false;
            _sleepTimer.Tick += (_, _) =>
            {
                SleepDeadline = null;
                if (MediaPlayer is { CanPause: true } player) player.Pause();
            };
        }

        _sleepTimer.Interval = TimeSpan.FromMinutes(minutes);
        SleepDeadline = DateTimeOffset.Now.AddMinutes(minutes);
        _sleepTimer.Start();
    }

    public async Task RenameBookmarkAsync(MediaBookmark bookmark, string label)
    {
        await _bookmarkService.RenameBookmarkAsync(bookmark.Id, label);
        int index = Bookmarks.IndexOf(bookmark);
        if (index >= 0) Bookmarks[index] = bookmark with { Label = label.Trim() };
    }

    [RelayCommand]
    public async Task AddBookmarkAsync()
    {
        if (MediaPlayer is null || string.IsNullOrEmpty(_currentLocation))
        {
            return;
        }

        TimeSpan pos = MediaPlayer.Position;
        string label = Humanizer.ToDuration(pos);
        MediaBookmark added = await _bookmarkService.AddBookmarkAsync(_currentLocation, pos, label);
        _dispatcherQueue.TryExecuteOrEnqueue(() =>
        {
            int insertIndex = 0;
            while (insertIndex < Bookmarks.Count && Bookmarks[insertIndex].Position <= added.Position)
            {
                insertIndex++;
            }

            Bookmarks.Insert(insertIndex, added);
        });
        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.BookmarkAdded, value: label).ShowMessage());
    }

    [RelayCommand]
    public async Task RemoveBookmarkAsync(MediaBookmark? bookmark)
    {
        if (bookmark is null)
        {
            return;
        }

        await _bookmarkService.DeleteBookmarkAsync(bookmark.Id);
        _dispatcherQueue.TryExecuteOrEnqueue(() => Bookmarks.Remove(bookmark));
    }

    [RelayCommand]
    public void JumpToBookmark(MediaBookmark? bookmark)
    {
        if (bookmark is null)
        {
            return;
        }

        Messenger.Send(new ChangeTimeRequestMessage(bookmark.Position, debounce: false));
    }

    [RelayCommand]
    private void RotateVideoBy(int degrees)
    {
        VideoTransform next = VideoTransformHelper.RotateBy(VideoTransform, degrees);
        if (VideoTransform == next)
        {
            return;
        }

        VideoTransform = next;
        ApplyVideoTransform(showOsd: true);
    }

    [RelayCommand]
    private void FlipVideoHorizontal()
    {
        VideoTransform = VideoTransformHelper.FlipHorizontal(VideoTransform);
        ApplyVideoTransform(showOsd: true);
    }

    [RelayCommand]
    private void FlipVideoVertical()
    {
        VideoTransform = VideoTransformHelper.FlipVertical(VideoTransform);
        ApplyVideoTransform(showOsd: true);
    }

    [RelayCommand]
    private void SetAspectRatio(string aspect)
    {
        Size aspectRatio;
        switch (aspect)
        {
            case DefaultAspectRatio:
                aspectRatio = new Size(0, 0);
                break;
            case "Fill":
                aspectRatio = new Size(double.NaN, double.NaN);
                break;
            default:
                string[] values = aspect.Split(':', StringSplitOptions.RemoveEmptyEntries);
                if (values.Length != 2) return;
                if (!double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double width)) return;
                if (!double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double height)) return;
                aspectRatio = new Size(width, height);
                break;
        }

        AspectRatio = aspectRatio is { Width: 0, Height: 0 } ? DefaultAspectRatio : aspect;
        Messenger.Send(new ChangeAspectRatioMessage(aspectRatio));
        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.AspectRatio, value: AspectRatio).ShowMessage());
    }

    [RelayCommand(CanExecute = nameof(CanResetVideoSettings))]
    private void ResetVideoSettings()
    {
        bool aspectRatioChanged = !string.Equals(AspectRatio, DefaultAspectRatio, StringComparison.Ordinal);
        bool transformChanged = VideoTransform != VideoTransform.Normal;
        bool adjustChanged = HasCustomVideoAdjustments;
        if (!aspectRatioChanged && !transformChanged && !adjustChanged)
        {
            return;
        }

        if (aspectRatioChanged)
        {
            AspectRatio = DefaultAspectRatio;
            Messenger.Send(new ChangeAspectRatioMessage(new Size(0, 0)));
        }

        if (transformChanged)
        {
            VideoTransform = VideoTransform.Normal;
            Messenger.Send(new ChangeVideoTransformMessage(VideoTransform));
        }

        if (adjustChanged)
        {
            VideoBrightness = VideoAdjustments.DefaultBrightness;
            VideoContrast = VideoAdjustments.DefaultContrast;
            VideoSaturation = VideoAdjustments.DefaultSaturation;
            VideoHue = VideoAdjustments.DefaultHue;
            VideoGamma = VideoAdjustments.DefaultGamma;
            ApplyVideoAdjustments();
        }

        Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.VideoSettingsReset).ShowMessage());
    }

    private VideoAdjustments BuildVideoAdjustments()
    {
        VideoAdjustments raw = new(
            IsEnabled: false,
            Brightness: (float)VideoBrightness,
            Contrast: (float)VideoContrast,
            Saturation: (float)VideoSaturation,
            Hue: (float)VideoHue,
            Gamma: (float)VideoGamma);
        return raw with { IsEnabled = !raw.IsDefault };
    }

    private void ApplyEqualizer()
    {
        MediaPlayer?.SetEqualizer(EqualizerEnabled, (float)EqualizerPreAmp, EqualizerBandGains);
    }

    private void ApplyVideoAdjustments()
    {
        MediaPlayer?.SetVideoAdjustments(BuildVideoAdjustments());
    }

    private void ResetVideoTransform()
    {
        if (VideoTransform == VideoTransform.Normal)
        {
            return;
        }

        VideoTransform = VideoTransform.Normal;
        ApplyVideoTransform(showOsd: false);
    }

    private void ApplyVideoTransform(bool showOsd)
    {
        Messenger.Send(new ChangeVideoTransformMessage(VideoTransform));

        if (showOsd)
        {
            Messenger.Send(new PlayerOsdUpdateMessage(PlaybackCommandKind.VideoTransform, value: VideoTransform).ShowMessage());
        }
    }

    private void OnPlayerPlaybackRateChanged(IMediaPlayer sender, ValueChangedEventArgs<double> args)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            sender.PlaybackRate = PlaybackRate;
        });
    }

    private void OnPlayerPositionChanged(IMediaPlayer sender, ValueChangedEventArgs<TimeSpan> args)
    {
        if (IsAbLoopActive && LoopPointA is { } start && LoopPointB is { } end && args.NewValue >= end)
        {
            sender.Position = start;
        }
    }

    private void ResetTimingOffsets()
    {
        AudioTimingOffset = 0.0;
        SubtitleTimingOffset = 0.0;
    }
}
