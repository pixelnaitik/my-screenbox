using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Core.Contexts;
using Screenbox.Core.Enums;
using Screenbox.Core.Helpers;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Screenbox.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Screenbox.Controls;

public sealed partial class StatsForNerdsControl : UserControl
{
    private const int HistoryCapacity = 48;

    private static readonly SolidColorBrush PlayingDotBrush = new(Color.FromArgb(255, 52, 211, 153));
    private static readonly SolidColorBrush PausedDotBrush = new(Color.FromArgb(255, 251, 191, 36));
    private static readonly SolidColorBrush IdleDotBrush = new(Color.FromArgb(255, 148, 163, 184));
    private static readonly SolidColorBrush GoodValueBrush = new(Color.FromArgb(255, 52, 211, 153));
    private static readonly SolidColorBrush WarnValueBrush = new(Color.FromArgb(255, 251, 191, 36));
    private static readonly SolidColorBrush BadValueBrush = new(Color.FromArgb(255, 248, 113, 113));
    private static readonly SolidColorBrush NeutralValueBrush = new(Color.FromArgb(242, 255, 255, 255));

    public static readonly DependencyProperty ViewportElementProperty = DependencyProperty.Register(
        nameof(ViewportElement),
        typeof(FrameworkElement),
        typeof(StatsForNerdsControl),
        new PropertyMetadata(null));

    public FrameworkElement? ViewportElement
    {
        [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
        get => (FrameworkElement?)GetValue(ViewportElementProperty);
        set => SetValue(ViewportElementProperty, value);
    }

    private readonly PlayerContext _playerContext;
    private readonly PlayQueueContext _playQueueContext;
    private readonly PlaybackSessionViewModel _playbackSession;
    private readonly DispatcherTimer _refreshTimer;

    private readonly List<double> _inputBitrateHistory = new(HistoryCapacity);
    private readonly List<double> _demuxBitrateHistory = new(HistoryCapacity);
    private readonly List<double> _frameDeltaHistory = new(HistoryCapacity);
    private readonly List<double> _dropDeltaHistory = new(HistoryCapacity);

    private long _visibilityToken;
    private bool _isLoaded;
    private string? _lastMediaLocation;
    private int _lastDecodedVideo = -1;
    private int _lastLostPictures = -1;
    private string _lastCopyText = string.Empty;

    public StatsForNerdsControl()
    {
        this.InitializeComponent();
        _playerContext = Ioc.Default.GetRequiredService<PlayerContext>();
        _playQueueContext = Ioc.Default.GetRequiredService<PlayQueueContext>();
        _playbackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();
        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _refreshTimer.Tick += RefreshTimer_OnTick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _visibilityToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        UpdateTimerState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _refreshTimer.Stop();
        if (_visibilityToken != 0)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityToken);
            _visibilityToken = 0;
        }
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        UpdateTimerState();
    }

    private void UpdateTimerState()
    {
        if (_isLoaded && Visibility == Visibility.Visible)
        {
            RefreshStats();
            if (!_refreshTimer.IsEnabled)
            {
                _refreshTimer.Start();
            }
        }
        else
        {
            _refreshTimer.Stop();
        }
    }

    private void RefreshTimer_OnTick(object? sender, object e)
    {
        RefreshStats();
    }

    private void GraphCanvas_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawGraphs();
    }

    private void ResetHistoryIfMediaChanged(string? currentLocation)
    {
        if (string.Equals(_lastMediaLocation, currentLocation, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastMediaLocation = currentLocation;
        _inputBitrateHistory.Clear();
        _demuxBitrateHistory.Clear();
        _frameDeltaHistory.Clear();
        _dropDeltaHistory.Clear();
        _lastDecodedVideo = -1;
        _lastLostPictures = -1;
    }

    private void RefreshStats()
    {
        IMediaPlayer? player = _playerContext.MediaPlayer;
        if (player is null)
        {
            StateDot.Fill = IdleDotBrush;
            MediaValueText.Text = "No active media";
            _lastCopyText = "No active media player.";
            return;
        }

        MediaViewModel? currentMedia = _playQueueContext.CurrentItem?.Media;
        ResetHistoryIfMediaChanged(currentMedia?.Location);

        PlaybackStatsSnapshot? stats = player.GetPlaybackStats();
        string mediaName = currentMedia?.Name ?? "Unknown";
        string format = ResolveContainerFormat(stats, currentMedia);

        if (!string.IsNullOrEmpty(format))
        {
            FormatBadgeText.Text = format;
            FormatBadge.Visibility = Visibility.Visible;
        }
        else
        {
            FormatBadge.Visibility = Visibility.Collapsed;
        }

        StateDot.Fill = player.PlaybackState switch
        {
            MediaPlaybackState.Playing => PlayingDotBrush,
            MediaPlaybackState.Paused or MediaPlaybackState.Buffering or MediaPlaybackState.Opening => PausedDotBrush,
            _ => IdleDotBrush,
        };

        uint codedW = stats?.VideoWidth > 0 ? stats.VideoWidth : player.NaturalVideoWidth;
        uint codedH = stats?.VideoHeight > 0 ? stats.VideoHeight : player.NaturalVideoHeight;
        double viewW = ViewportElement?.ActualWidth ?? 0;
        double viewH = ViewportElement?.ActualHeight ?? 0;
        double speed = _playbackSession.PlaybackRate;

        MediaValueText.Text = mediaName;
        ResolutionValueText.Text = codedW > 0 && codedH > 0
            ? $"{codedW}×{codedH} → {(viewW > 0 && viewH > 0 ? $"{viewW:0}×{viewH:0}" : "—")} ({_playbackSession.AspectRatio})"
            : "Audio only";

        SpeedKpiText.Text = PlaybackSpeedHelper.FormatSpeed(speed, includeSpace: false);
        SyncKpiText.Text = $"{_playbackSession.AudioTimingOffset:+0;-0;0} ms";

        string videoText = "—";
        string audioText = "—";
        string framesText = "—";
        string dataText = "—";
        string audioBuffersText = "—";
        string healthText = "Clean";
        double inputMbps = 0;
        double demuxMbps = 0;
        int frameDelta = 0;
        int dropDelta = 0;
        double dropPct = 0;

        if (stats is not null)
        {
            int dropped = stats.LostPictures;
            int totalShown = stats.DisplayedPictures + dropped;
            dropPct = totalShown > 0 ? (dropped * 100.0) / totalShown : 0;

            DroppedKpiText.Text = dropped > 0 ? $"{dropped} ({dropPct:0.#}%)" : "0";
            DroppedKpiText.Foreground = dropped == 0
                ? GoodValueBrush
                : (dropPct < 2.0 ? WarnValueBrush : BadValueBrush);

            if (stats.VideoFps > 0)
            {
                double effFps = stats.VideoFps * speed;
                FpsKpiText.Text = Math.Abs(speed - 1.0) > 0.01
                    ? effFps.ToString("0.#", CultureInfo.CurrentCulture)
                    : stats.VideoFps.ToString("0.#", CultureInfo.CurrentCulture);
            }
            else
            {
                FpsKpiText.Text = "—";
            }

            videoText = FormatShortCodec(stats.VideoCodec, stats.VideoFourCc, isVideo: true);
            string aCodec = FormatShortCodec(stats.AudioCodec, stats.AudioFourCc, isVideo: false);
            string layout = MediaTechnicalDetails.FormatChannelLayout(stats.AudioChannels);
            string rate = stats.AudioSampleRate > 0 ? $"{stats.AudioSampleRate / 1000.0:0.#} kHz" : string.Empty;
            audioText = JoinNonEmpty(" · ", aCodec, layout, rate);

            framesText = $"{stats.DecodedVideo:N0} dec · {stats.DisplayedPictures:N0} disp";
            dataText = $"{FormatBytes(stats.ReadBytes)} in · {FormatBytes(stats.DemuxReadBytes)} demux";
            audioBuffersText = $"{stats.PlayedAudioBuffers:N0} played · {stats.LostAudioBuffers:N0} lost";

            if (stats.DemuxCorrupted > 0 || stats.DemuxDiscontinuity > 0)
            {
                healthText = $"{stats.DemuxCorrupted} corrupt · {stats.DemuxDiscontinuity} discont";
                StreamHealthValueText.Foreground = stats.DemuxCorrupted > 0 ? BadValueBrush : WarnValueBrush;
            }
            else
            {
                healthText = "0 corrupt · 0 discont";
                StreamHealthValueText.Foreground = GoodValueBrush;
            }

            inputMbps = Math.Max(0, stats.InputBitrate * 8.0);
            demuxMbps = Math.Max(0, stats.DemuxBitrate * 8.0);

            if (_lastDecodedVideo >= 0)
            {
                frameDelta = Math.Max(0, stats.DecodedVideo - _lastDecodedVideo);
                dropDelta = Math.Max(0, stats.LostPictures - _lastLostPictures);
            }

            _lastDecodedVideo = stats.DecodedVideo;
            _lastLostPictures = stats.LostPictures;

            PushSample(_inputBitrateHistory, inputMbps);
            PushSample(_demuxBitrateHistory, demuxMbps);
            PushSample(_frameDeltaHistory, frameDelta);
            PushSample(_dropDeltaHistory, dropDelta);

            InputLegendText.Text = $"In {FormatRateShort(inputMbps)}";
            DemuxLegendText.Text = $"Demux {FormatRateShort(demuxMbps)}";
            FrameDeltaText.Text = $"{frameDelta}";
            FrameDropLegendText.Text = $"Drop {dropDelta}";
        }
        else
        {
            FpsKpiText.Text = "—";
            DroppedKpiText.Text = "0";
            DroppedKpiText.Foreground = GoodValueBrush;
            StreamHealthValueText.Foreground = NeutralValueBrush;
        }

        VideoCodecValueText.Text = string.IsNullOrEmpty(videoText) ? "—" : videoText;
        AudioCodecValueText.Text = string.IsNullOrEmpty(audioText) ? "—" : audioText;
        FramesValueText.Text = framesText;
        DataValueText.Text = dataText;
        AudioBuffersValueText.Text = audioBuffersText;
        StreamHealthValueText.Text = healthText;

        string eqName = ResolveEqualizerLabel();
        string adjustState = _playbackSession.HasCustomVideoAdjustments ? "Custom" : "Default";
        string transformState = _playbackSession.VideoTransform == VideoTransform.Normal ? "Normal" : _playbackSession.VideoTransform.ToString();
        EffectsValueText.Text = $"{transformState} · {adjustState} · EQ: {eqName}";
        StateValueText.Text = $"{player.PlaybackState} · Buf {player.BufferingProgress * 100:0}% · {(player.CanSeek ? "Seekable" : "Live")}";

        RedrawGraphs();

        StringBuilder copySb = new(512);
        copySb.AppendLine($"Media: {mediaName}{(string.IsNullOrEmpty(format) ? string.Empty : $" ({format})")}");
        copySb.AppendLine($"Resolution: {ResolutionValueText.Text}");
        copySb.AppendLine($"Video: {VideoCodecValueText.Text}");
        copySb.AppendLine($"Audio: {AudioCodecValueText.Text}");
        copySb.AppendLine($"FPS: {FpsKpiText.Text} | Speed: {SpeedKpiText.Text} | Sync: {SyncKpiText.Text}");
        copySb.AppendLine($"Bitrate: in {FormatRateShort(inputMbps)} / demux {FormatRateShort(demuxMbps)}");
        copySb.AppendLine($"Frames: {framesText} | Dropped: {DroppedKpiText.Text}");
        copySb.AppendLine($"Data: {dataText}");
        copySb.AppendLine($"Audio Buffers: {audioBuffersText}");
        copySb.AppendLine($"Stream Health: {healthText}");
        copySb.AppendLine($"Effects: {EffectsValueText.Text}");
        copySb.Append($"State: {StateValueText.Text}");
        _lastCopyText = copySb.ToString();
    }

    private void RedrawGraphs()
    {
        double maxBitrate = Math.Max(0.5, Math.Max(GetMax(_inputBitrateHistory), GetMax(_demuxBitrateHistory)));
        BitratePeakText.Text = $"max {FormatRateShort(maxBitrate)}";
        RenderSparkline(BitrateGraphCanvas, InputBitrateLine, BitrateAreaPolygon, _inputBitrateHistory, maxBitrate);
        RenderSparkline(BitrateGraphCanvas, DemuxBitrateLine, null, _demuxBitrateHistory, maxBitrate);

        double maxFrames = Math.Max(12.0, Math.Max(GetMax(_frameDeltaHistory), GetMax(_dropDeltaHistory)));
        RenderSparkline(FrameGraphCanvas, FrameActivityLine, FrameAreaPolygon, _frameDeltaHistory, maxFrames);
        RenderSparkline(FrameGraphCanvas, DropActivityLine, null, _dropDeltaHistory, maxFrames);
    }

    private static void RenderSparkline(
        Canvas canvas,
        Windows.UI.Xaml.Shapes.Polyline line,
        Windows.UI.Xaml.Shapes.Polygon? area,
        IReadOnlyList<double> samples,
        double maxValue)
    {
        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;
        if (width <= 2 || height <= 2 || samples.Count == 0 || maxValue <= 0)
        {
            line.Points.Clear();
            area?.Points.Clear();
            return;
        }

        PointCollection linePoints = new();
        PointCollection? areaPoints = area is not null ? new PointCollection() : null;
        double stepX = HistoryCapacity > 1 ? width / (HistoryCapacity - 1) : width;
        int startOffset = HistoryCapacity - samples.Count;

        for (int i = 0; i < samples.Count; i++)
        {
            double x = (startOffset + i) * stepX;
            double normalized = Math.Clamp(samples[i] / maxValue, 0.0, 1.0);
            double y = height - (normalized * (height - 4)) - 2;
            Point pt = new(x, y);
            linePoints.Add(pt);
            areaPoints?.Add(pt);
        }

        if (samples.Count == 1)
        {
            Point repeat = new(width, linePoints[0].Y);
            linePoints.Add(repeat);
            areaPoints?.Add(repeat);
        }

        line.Points = linePoints;
        if (area is not null && areaPoints is not null && areaPoints.Count > 0)
        {
            double firstX = areaPoints[0].X;
            double lastX = areaPoints[^1].X;
            areaPoints.Add(new Point(lastX, height));
            areaPoints.Add(new Point(firstX, height));
            area.Points = areaPoints;
        }
    }

    private static void PushSample(List<double> list, double value)
    {
        if (list.Count >= HistoryCapacity)
        {
            list.RemoveAt(0);
        }

        list.Add(value);
    }

    private static double GetMax(IReadOnlyList<double> values)
    {
        double max = 0;
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] > max)
            {
                max = values[i];
            }
        }

        return max;
    }

    private string ResolveContainerFormat(PlaybackStatsSnapshot? stats, MediaViewModel? media)
    {
        if (stats is { ContainerFormat.Length: > 0 })
        {
            return stats.ContainerFormat;
        }

        if (media?.MediaInfo.TechnicalDetails is { ContainerFormat.Length: > 0 } detailsFmt)
        {
            return detailsFmt.ContainerFormat;
        }

        if (media?.Source is IFileMediaSource { FileType.Length: > 0 } fileSource)
        {
            return fileSource.FileType.TrimStart('.').ToUpperInvariant();
        }

        return string.Empty;
    }

    private string ResolveEqualizerLabel()
    {
        if (!_playbackSession.EqualizerEnabled)
        {
            return "Off";
        }

        int idx = _playbackSession.EqualizerPresetIndex;
        if (idx >= 0)
        {
            for (int i = 0; i < _playbackSession.EqualizerPresets.Count; i++)
            {
                if (_playbackSession.EqualizerPresets[i].Index == idx)
                {
                    return _playbackSession.EqualizerPresets[i].Name;
                }
            }
        }

        return "Custom";
    }

    private static string FormatShortCodec(string codec, string fourCc, bool isVideo)
    {
        string shortName = fourCc.ToUpperInvariant();
        if (codec.Contains("HEVC", StringComparison.OrdinalIgnoreCase) || codec.Contains("H.265", StringComparison.OrdinalIgnoreCase))
        {
            return $"HEVC / H.265{(shortName.Length > 0 ? $" ({fourCc})" : string.Empty)}";
        }

        if (codec.Contains("H264", StringComparison.OrdinalIgnoreCase) || codec.Contains("AVC", StringComparison.OrdinalIgnoreCase))
        {
            return $"H.264 / AVC{(shortName.Length > 0 ? $" ({fourCc})" : string.Empty)}";
        }

        if (codec.Contains("AV1", StringComparison.OrdinalIgnoreCase))
        {
            return "AV1";
        }

        if (codec.Contains("AAC", StringComparison.OrdinalIgnoreCase))
        {
            return $"AAC{(shortName.Length > 0 ? $" ({fourCc})" : string.Empty)}";
        }

        if (codec.Contains("E-AC-3", StringComparison.OrdinalIgnoreCase) || codec.Contains("EAC3", StringComparison.OrdinalIgnoreCase))
        {
            return "E-AC-3";
        }

        if (codec.Contains("A52", StringComparison.OrdinalIgnoreCase) || codec.Contains("AC3", StringComparison.OrdinalIgnoreCase))
        {
            return "AC-3";
        }

        if (codec.Contains("Opus", StringComparison.OrdinalIgnoreCase))
        {
            return "Opus";
        }

        if (codec.Contains("FLAC", StringComparison.OrdinalIgnoreCase))
        {
            return "FLAC";
        }

        if (!string.IsNullOrEmpty(fourCc))
        {
            return isVideo ? fourCc.ToUpperInvariant() : fourCc;
        }

        return codec;
    }

    private static string JoinNonEmpty(string separator, params string[] parts)
    {
        List<string> nonEmpty = new(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(parts[i]))
            {
                nonEmpty.Add(parts[i]);
            }
        }

        return string.Join(separator, nonEmpty);
    }

    private static string FormatRateShort(double mbps)
    {
        if (mbps <= 0) return "0 kbps";
        return mbps >= 1.0 ? $"{mbps:0.00} Mbps" : $"{mbps * 1000.0:0} kbps";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.2} GB";
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        _playbackSession.IsStatsForNerdsVisible = false;
    }

    private async void CopyButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastCopyText))
        {
            return;
        }

        DataPackage package = new();
        package.SetText(_lastCopyText);
        Clipboard.SetContent(package);
        Clipboard.Flush();

        CopyButtonIcon.Glyph = "\uE73E";
        await System.Threading.Tasks.Task.Delay(1200);
        CopyButtonIcon.Glyph = "\uE8C8";
    }
}
