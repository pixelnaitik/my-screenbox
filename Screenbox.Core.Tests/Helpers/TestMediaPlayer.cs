using System;
using System.Collections.Generic;
using Screenbox.Core.Events;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Screenbox.Core.Tests.Helpers;

public partial class TestMediaPlayer : IMediaPlayer
{
#pragma warning disable CS0067
    public event TypedEventHandler<IMediaPlayer, EventArgs>? MediaEnded;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? MediaFailed;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? MediaOpened;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? IsMutedChanged;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? VolumeChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<IPlaybackItem?>>? PlaybackItemChanged;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? BufferingProgressChanged;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? BufferingStarted;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? BufferingEnded;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<TimeSpan>>? NaturalDurationChanged;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? NaturalVideoSizeChanged;
    public event TypedEventHandler<IMediaPlayer, EventArgs>? CanSeekChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<TimeSpan>>? PositionChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<ChapterCue?>>? ChapterChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<MediaPlaybackState>>? PlaybackStateChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<double>>? PlaybackRateChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<double>>? AudioDelayChanged;
    public event TypedEventHandler<IMediaPlayer, ValueChangedEventArgs<double>>? SubtitleDelayChanged;
#pragma warning restore CS0067

    public bool CanPause => true;
    public bool CanSeek => true;
    public bool IsMuted { get; set; }
    public bool IsLoopingEnabled { get; set; }
    public DeviceInformation? AudioDevice { get; set; }
    public string? AudioDeviceId { get; set; }
    public MediaPlaybackState PlaybackState { get; set; } = MediaPlaybackState.None;
    public double BufferingProgress { get; set; }
    public uint NaturalVideoHeight { get; set; }
    public uint NaturalVideoWidth { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan NaturalDuration { get; set; }
    public ChapterCue? Chapter { get; set; }
    public double PlaybackRate { get; set; } = 1.0;
    public double AudioDelay { get; set; }
    public double SubtitleDelay { get; set; }
    public Rect NormalizedSourceRect { get; set; }
    public double Volume { get; set; } = 1.0;
    public IPlaybackItem? PlaybackItem { get; set; }

    public void Close() { }
    public virtual void Play() => PlaybackState = MediaPlaybackState.Playing;
    public virtual void Pause() => PlaybackState = MediaPlaybackState.Paused;
    public void StepForwardOneFrame() { }
    public void StepBackwardOneFrame() { }
    public void AddSubtitle(IStorageFile file, bool select = true) { }
    public bool NextChapter() => false;
    public bool PreviousChapter() => false;
    public bool LastEqualizerEnabled { get; private set; }
    public float LastEqualizerPreAmp { get; private set; }
    public IReadOnlyList<float> LastEqualizerBands { get; private set; } = [];
    public VideoAdjustments LastVideoAdjustments { get; private set; } = VideoAdjustments.Default;

    public bool TryTakeSnapshot(string destinationFolderPath, uint width = 0, uint height = 0) => false;
    public IReadOnlyList<AudioOutputDeviceInfo> GetAudioOutputDevices() => [];
    public IReadOnlyList<EqualizerPresetInfo> GetEqualizerPresets() => [];

    public void SetEqualizer(bool enabled, float preAmp, IReadOnlyList<float> bands)
    {
        LastEqualizerEnabled = enabled;
        LastEqualizerPreAmp = preAmp;
        LastEqualizerBands = bands;
    }

    public void SetVideoAdjustments(VideoAdjustments adjustments)
    {
        LastVideoAdjustments = adjustments;
    }

    public PlaybackStatsSnapshot? GetPlaybackStats() => null;

    public void RaisePositionChanged(TimeSpan newPosition)
    {
        TimeSpan oldPosition = Position;
        Position = newPosition;
        PositionChanged?.Invoke(this, new ValueChangedEventArgs<TimeSpan>(newPosition, oldPosition));
    }
}
