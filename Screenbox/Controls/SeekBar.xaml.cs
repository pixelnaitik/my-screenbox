using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI;
using Screenbox.Core;
using Screenbox.Core.Enums;
using Screenbox.Core.Helpers;
using Screenbox.Core.ViewModels;
using Windows.Devices.Input;
using Windows.Storage.Streams;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace Screenbox.Controls;

public sealed partial class SeekBar : UserControl
{
    private const double PreviewGapAboveTrack = 4.0;
    private const double EdgeOverflowAllowance = 10.0;
    private const double CardHorizontalBorderAndPadding = 8.0;
    private const double CardVerticalBorderAndPadding = 8.0;
    private const double TimestampRowHeight = 20.0;
    private const double ChapterRowHeight = 16.0;
    private const double ImageToTimestampSpacing = 3.0;
    private const double GlideSmoothingRate = 52.0;
    private const uint CompactMaxWidth = 136;
    private const uint CompactMaxHeight = 92;
    private const int MaxCachedBitmaps = 48;
    private const double ExactRefineDelayMs = 110.0;
    private const double UnfreezeMoveThresholdPx = 1.0;

    public static readonly DependencyProperty ProgressOnlyProperty = DependencyProperty.Register(
        nameof(ProgressOnly),
        typeof(bool),
        typeof(SeekBar),
        new PropertyMetadata(false));

    public bool ProgressOnly
    {
        get => (bool)GetValue(ProgressOnlyProperty);
        set => SetValue(ProgressOnlyProperty, value);
    }

    internal SeekBarViewModel ViewModel => (SeekBarViewModel)DataContext;

    private readonly PlaybackSessionViewModel _playbackSession;
    private readonly Stopwatch _renderClock = new();
    private readonly DispatcherTimer _exactRefineTimer;
    private readonly Dictionary<long, LinkedListNode<BitmapCacheEntry>> _bitmapCacheMap = new();
    private readonly LinkedList<BitmapCacheEntry> _bitmapCacheOrder = new();

    private Thumb? _seekBarThumb;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _exactRefineCts;
    private bool _isPointerInside;
    private bool _isPointerDragging;
    private bool _isPreviewVisible;
    private bool _isRenderingSubscribed;
    private bool _isViewModelsSubscribed;
    private bool _isDecodingFrame;
    private bool _isDecodingExactFrame;
    private bool _isPreviewFrozenAfterClick;
    private double _frozenPointerX;
    private bool _positionNeedsSnap = true;
    private long _displayedExactSlot = -1;
    private long _pendingExactSlot = -1;
    private TimeSpan _pendingExactTime;
    private double _targetPointerX;
    private double _targetLeft;
    private double _currentLeft;
    private double _cachedPreviewWidth = 64;
    private double _cachedPreviewHeight = TimestampRowHeight + CardVerticalBorderAndPadding;
    private double _lastFrameSizeWidth = -1;
    private double _lastFrameSizeHeight = -1;
    private bool _lastHasVideoPreview;
    private bool _lastCompactMode;
    private bool _lastHasChapter;
    private double _measuredTimestampOnlyWidth = 56;
    private long _displayedBucket = -1;
    private long _queuedBucket = -1;
    private TimeSpan _queuedBucketTime;
    private int _renderedMediaVersion = -1;
    private long _lastRenderTimestampTicks;
    private string _lastTimeText = string.Empty;
    private string _lastChapterText = string.Empty;

    private readonly record struct BitmapCacheEntry(long BucketIndex, BitmapImage Image);

    public SeekBar()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<SeekBarViewModel>();
        _playbackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();
        RegisterSeekBarPointerHandlers();

        PreviewContainer.SizeChanged += PreviewContainer_OnSizeChanged;
        _exactRefineTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ExactRefineDelayMs),
        };
        _exactRefineTimer.Tick += ExactRefineTimer_OnTick;
        SubscribeViewModels();
    }

    private void SeekBar_OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeViewModels();
        ApplyPreviewVideoTransform(_playbackSession.VideoTransform);
    }

    private void SeekBar_OnUnloaded(object sender, RoutedEventArgs e)
    {
        HidePreview(immediate: true);
        StopRenderingSubscription();
        CancelPendingFrameDecode();
        UnsubscribeViewModels();
    }

    private void SubscribeViewModels()
    {
        if (_isViewModelsSubscribed)
        {
            return;
        }

        ViewModel.PropertyChanged += ViewModelOnPropertyChanged;
        _playbackSession.PropertyChanged += PlaybackSessionOnPropertyChanged;
        _playbackSession.Bookmarks.CollectionChanged += OnBookmarksChanged;
        _isViewModelsSubscribed = true;
    }

    private void UnsubscribeViewModels()
    {
        if (!_isViewModelsSubscribed)
        {
            return;
        }

        ViewModel.PropertyChanged -= ViewModelOnPropertyChanged;
        _playbackSession.PropertyChanged -= PlaybackSessionOnPropertyChanged;
        _playbackSession.Bookmarks.CollectionChanged -= OnBookmarksChanged;
        _isViewModelsSubscribed = false;
    }

    private void OnBookmarksChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        DrawTimelineMarkers();
    }

    private void DrawTimelineMarkers()
    {
        TimelineMarkers.Children.Clear();
        double inset = (_seekBarThumb?.ActualWidth ?? 0) / 2;
        double width = SeekBarSlider.ActualWidth - 2 * inset;
        if (ProgressOnly || ViewModel.Length <= 0 || width <= 0) return;
        double X(TimeSpan time) => inset + width * Math.Clamp(time.TotalMilliseconds / ViewModel.Length, 0, 1);
        void Mark(double x, double size, double height, double opacity)
        {
            Border tick = new() { Background = Foreground, Width = size, Height = height, Opacity = opacity };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, (14 - height) / 2);
            TimelineMarkers.Children.Add(tick);
        }

        if (_playbackSession.LoopPointA is { } start)
        {
            Mark(X(start) - 1.5, 3, 14, 1);
            if (_playbackSession.LoopPointB is { } end && end > start)
            {
                Mark(X(start), X(end) - X(start), 8, 0.35);
                Mark(X(end) - 1.5, 3, 14, 1);
            }
        }

        double last = -10;
        foreach (var bookmark in _playbackSession.Bookmarks)
        {
            double x = X(bookmark.Position);
            if (x - last < 3) continue;
            Mark(x - 1, 2, 10, 0.95);
            last = x;
        }
    }

    private void PreviewContainer_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _cachedPreviewWidth = e.NewSize.Width;
            _cachedPreviewHeight = e.NewSize.Height;
            if (!ViewModel.HasVideoPreview && !_lastHasChapter)
            {
                _measuredTimestampOnlyWidth = e.NewSize.Width;
            }

            UpdatePreviewVerticalOffset();
            UpdateTargetHorizontalOffset();
        }
    }

    private void PlaybackSessionOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaybackSessionViewModel.LoopPointA) or nameof(PlaybackSessionViewModel.LoopPointB))
        {
            DrawTimelineMarkers();
        }

        if (e.PropertyName == nameof(PlaybackSessionViewModel.VideoTransform))
        {
            ApplyPreviewVideoTransform(_playbackSession.VideoTransform);
            UpdatePreviewFrameSizeIfNeeded();
            UpdateTargetHorizontalOffset();
            UpdatePreviewVerticalOffset();
        }
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.Length):
                DrawTimelineMarkers();
                break;
            case nameof(ViewModel.ShouldShowPreview) when !ViewModel.ShouldShowPreview:
                HidePreview(immediate: false);
                break;
            case nameof(ViewModel.PreviewMediaVersion):
                ResetPreviewImageState();
                break;
            case nameof(ViewModel.HasVideoPreview):
            case nameof(ViewModel.PreviewVideoWidth):
            case nameof(ViewModel.PreviewVideoHeight):
            case nameof(ViewModel.IsCompactMode):
                UpdatePreviewFrameSizeIfNeeded();
                UpdateTargetHorizontalOffset();
                UpdatePreviewVerticalOffset();
                break;
        }
    }

    private void ApplyPreviewVideoTransform(VideoTransform transform)
    {
        PreviewImageTransform.Rotation = transform switch
        {
            VideoTransform.Rotate90 or VideoTransform.Transpose => 90,
            VideoTransform.Rotate180 => 180,
            VideoTransform.Rotate270 or VideoTransform.AntiTranspose => 270,
            _ => 0,
        };
        PreviewImageTransform.ScaleX = transform is VideoTransform.FlipHorizontal or VideoTransform.Transpose or VideoTransform.AntiTranspose ? -1 : 1;
        PreviewImageTransform.ScaleY = transform == VideoTransform.FlipVertical ? -1 : 1;
    }

    private void RegisterSeekBarPointerHandlers()
    {
        SeekBarSlider.AddHandler(PointerPressedEvent, (PointerEventHandler)PointerPressedEventHandler, true);
        SeekBarSlider.AddHandler(PointerReleasedEvent, (PointerEventHandler)PointerReleasedEventHandler, true);
        SeekBarSlider.AddHandler(PointerCanceledEvent, (PointerEventHandler)PointerCanceledEventHandler, true);
        SeekBarSlider.AddHandler(PointerMovedEvent, (PointerEventHandler)PointerMovedEventHandler, true);
    }

    private void PointerPressedEventHandler(object sender, PointerRoutedEventArgs e)
    {
        ViewModel.OnSeekBarPointerEvent(true);

        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            return;
        }

        if (!e.GetCurrentPoint(SeekBarSlider).Properties.IsLeftButtonPressed) return;
        _isPointerDragging = true;
        _isPreviewFrozenAfterClick = false;
    }

    private void PointerCanceledEventHandler(object sender, PointerRoutedEventArgs e)
    {
        _isPointerDragging = false;
        ViewModel.OnSeekBarPointerEvent(false);
        HidePreview(immediate: true);
    }

    private void PointerReleasedEventHandler(object sender, PointerRoutedEventArgs e)
    {
        bool wasDragging = _isPointerDragging;
        _isPointerDragging = false;
        if (wasDragging && !ProgressOnly && _isPointerInside)
        {
            ViewModel.CommitPointerSeek(SeekBarSlider.Value);
        }
        ViewModel.OnSeekBarPointerEvent(false);

        Windows.Foundation.Point releasePos = e.GetCurrentPoint(SeekBarSlider).Position;
        if (wasDragging && !IsPointerWithinSlider(releasePos))
        {
            _isPreviewFrozenAfterClick = false;
            _isPointerInside = false;
            ViewModel.ShouldShowPreview = false;
            HidePreview(immediate: false);
        }
        else if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
        {
            // Lock the card to the committed timestamp until the pointer moves again.
            FreezePreviewAtCurrentFrame(releasePos.X);
        }
    }

    private void PointerMovedEventHandler(object s, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch && !_isPointerDragging)
        {
            return;
        }

        if (ProgressOnly || SeekBarSlider.ActualWidth <= 0 || ViewModel.Length <= 0)
        {
            return;
        }

        PointerPoint pointerPoint = e.GetCurrentPoint(SeekBarSlider);
        if (_isPreviewFrozenAfterClick)
        {
            if (Math.Abs(pointerPoint.Position.X - _frozenPointerX) < UnfreezeMoveThresholdPx)
            {
                return;
            }

            _isPreviewFrozenAfterClick = false;
        }

        HandleScrubPointerUpdate(pointerPoint);
    }

    private void FreezePreviewAtCurrentFrame(double pointerX)
    {
        if (!_isPreviewVisible || ViewModel.Length <= 0) return;

        CancelPendingFrameDecode();
        StopRenderingSubscription();
        _queuedBucket = -1;
        _isPreviewFrozenAfterClick = true;
        _frozenPointerX = Math.Clamp(pointerX, 0, Math.Max(0, SeekBarSlider.ActualWidth));
        // The slider owns the final seek, including thumb offsets and step rounding.
        _targetPointerX = _frozenPointerX;
        UpdatePreviewTimeAndChapter(_targetPointerX, SeekBarSlider.Value);
        UpdateTargetHorizontalOffset();
        if (ViewModel.HasVideoPreview)
        {
            ScheduleExactFrameRefine(TimeSpan.FromMilliseconds(ViewModel.PreviewTime));
        }
        _currentLeft = _targetLeft;
        PreviewTranslateTransform.X = _targetLeft;
    }

    private void SeekBarSlider_OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || ProgressOnly)
        {
            return;
        }

        _isPointerInside = true;
        _positionNeedsSnap = !_isPreviewVisible;
        ViewModel.ShouldShowPreview = true;
        PointerPoint pointerPoint = e.GetCurrentPoint(SeekBarSlider);
        HandleScrubPointerUpdate(pointerPoint);
    }

    private void SeekBarSlider_OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDragging)
        {
            return;
        }

        _isPreviewFrozenAfterClick = false;
        _isPointerInside = false;
        ViewModel.ShouldShowPreview = false;
        HidePreview(immediate: false);
    }

    private void SeekBarSlider_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawTimelineMarkers();
        if (_isPreviewVisible)
        {
            UpdateTargetHorizontalOffset();
            PreviewTranslateTransform.X = _targetLeft;
            _currentLeft = _targetLeft;
        }
    }

    private void SeekBarSlider_OnLoaded(object sender, RoutedEventArgs e)
    {
        _seekBarThumb = SeekBarSlider.FindDescendant<Thumb>();
        DrawTimelineMarkers();
    }

    private bool IsPointerWithinSlider(Windows.Foundation.Point position)
    {
        return position.X >= 0 && position.X <= SeekBarSlider.ActualWidth &&
               position.Y >= 0 && position.Y <= SeekBarSlider.ActualHeight;
    }

    [DynamicWindowsRuntimeCast(typeof(UIElement))]
    private void SeekBarSlider_OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (e.IsGenerated) return;
        PointerPoint pointer = e.GetCurrentPoint((UIElement)sender);
        int mouseWheelDelta = pointer.Properties.MouseWheelDelta;
        ViewModel.OnSeekBarPointerWheelChanged(mouseWheelDelta, e.KeyModifiers);
    }

    private void HandleScrubPointerUpdate(PointerPoint pointerPoint)
    {
        if (ProgressOnly || SeekBarSlider.ActualWidth <= 0 || ViewModel.Length <= 0)
        {
            return;
        }

        _targetPointerX = Math.Clamp(pointerPoint.Position.X, 0, SeekBarSlider.ActualWidth);
        UpdatePreviewTimeAndChapter(_targetPointerX);
        UpdatePreviewFrameSizeIfNeeded();
        UpdatePreviewVerticalOffset();
        UpdateTargetHorizontalOffset();

        if (_positionNeedsSnap)
        {
            _currentLeft = _targetLeft;
            PreviewTranslateTransform.X = _currentLeft;
            _positionNeedsSnap = false;
        }

        ShowPreview();

        if (ViewModel.HasVideoPreview)
        {
            QueueFrameForCurrentTime();
        }

        StartRenderingSubscription();
    }

    private void UpdatePreviewTimeAndChapter(double pointerX, double? committedTime = null)
    {
        double thumbWidth = _seekBarThumb?.ActualWidth ?? 0;
        double normalizedPosition = TimelinePreviewHelper.ComputeNormalizedPosition(
            pointerX,
            SeekBarSlider.ActualWidth,
            thumbWidth);
        if (committedTime is double time)
        {
            ViewModel.PreviewTime = time;
        }
        else
        {
            ViewModel.UpdatePreviewTime(normalizedPosition);
        }

        string text = Humanizer.ToDuration(ViewModel.PreviewTime);
        if (!string.Equals(_lastTimeText, text, StringComparison.Ordinal))
        {
            _lastTimeText = text;
            PreviewTimeText.Text = text;
            if (!ViewModel.HasVideoPreview && !_lastHasChapter)
            {
                _cachedPreviewWidth = Math.Max(_measuredTimestampOnlyWidth, 48);
            }
        }

        string? chapterTitle = ViewModel.IsCompactMode
            ? null
            : TimelinePreviewHelper.FindChapterTitle(ViewModel.Chapters, TimeSpan.FromMilliseconds(ViewModel.PreviewTime));
        string safeChapter = chapterTitle ?? string.Empty;
        if (!string.Equals(_lastChapterText, safeChapter, StringComparison.Ordinal))
        {
            _lastChapterText = safeChapter;
            bool hasChapter = safeChapter.Length > 0;
            PreviewChapterText.Text = safeChapter;
            PreviewChapterText.Visibility = hasChapter ? Visibility.Visible : Visibility.Collapsed;
            if (_lastHasChapter != hasChapter)
            {
                _lastHasChapter = hasChapter;
                UpdatePreviewFrameSizeIfNeeded();
            }
        }
    }

    private void UpdatePreviewFrameSizeIfNeeded()
    {
        bool hasVideo = ViewModel.HasVideoPreview;
        bool compact = ViewModel.IsCompactMode;
        double extraChapterHeight = _lastHasChapter ? ChapterRowHeight + ImageToTimestampSpacing : 0;

        if (!hasVideo)
        {
            if (_lastHasVideoPreview || _lastFrameSizeWidth != 0 || _lastFrameSizeHeight != 0 || _lastCompactMode != compact)
            {
                _lastHasVideoPreview = false;
                _lastCompactMode = compact;
                _lastFrameSizeWidth = 0;
                _lastFrameSizeHeight = 0;
                PreviewImageFrame.Visibility = Visibility.Collapsed;
                _cachedPreviewWidth = Math.Max(48, _measuredTimestampOnlyWidth);
                _cachedPreviewHeight = TimestampRowHeight + extraChapterHeight + CardVerticalBorderAndPadding;
            }
            else
            {
                _cachedPreviewHeight = TimestampRowHeight + extraChapterHeight + CardVerticalBorderAndPadding;
            }

            return;
        }

        uint sourceW = ViewModel.PreviewVideoWidth;
        uint sourceH = ViewModel.PreviewVideoHeight;
        bool swapsDimensions = VideoTransformHelper.SwapsDimensions(_playbackSession.VideoTransform);
        if (swapsDimensions)
        {
            (sourceW, sourceH) = (sourceH, sourceW);
        }

        uint maxW = compact ? CompactMaxWidth : TimelinePreviewHelper.DefaultMaxWidth;
        uint maxH = compact ? CompactMaxHeight : TimelinePreviewHelper.DefaultMaxHeight;
        (uint frameWidth, uint frameHeight) = TimelinePreviewHelper.ComputePreviewSize(sourceW, sourceH, maxW, maxH);

        double imageWidth = swapsDimensions ? frameHeight : frameWidth;
        double imageHeight = swapsDimensions ? frameWidth : frameHeight;

        if (!_lastHasVideoPreview || _lastCompactMode != compact || _lastFrameSizeWidth != frameWidth || _lastFrameSizeHeight != frameHeight ||
            PreviewImage.Width != imageWidth || PreviewImage.Height != imageHeight)
        {
            _lastHasVideoPreview = true;
            _lastCompactMode = compact;
            _lastFrameSizeWidth = frameWidth;
            _lastFrameSizeHeight = frameHeight;
            PreviewImageFrame.Width = frameWidth;
            PreviewImageFrame.Height = frameHeight;
            PreviewImage.Width = imageWidth;
            PreviewImage.Height = imageHeight;
            PreviewImageFrame.Visibility = Visibility.Visible;
        }

        _cachedPreviewWidth = frameWidth + CardHorizontalBorderAndPadding;
        _cachedPreviewHeight = frameHeight + ImageToTimestampSpacing + extraChapterHeight + TimestampRowHeight + CardVerticalBorderAndPadding;
    }

    private void UpdateTargetHorizontalOffset()
    {
        double trackWidth = SeekBarSlider.ActualWidth;
        if (trackWidth <= 0)
        {
            return;
        }

        double allowance = ViewModel.IsCompactMode ? 0 : EdgeOverflowAllowance;
        _targetLeft = TimelinePreviewHelper.ComputeClampedLeft(
            _targetPointerX,
            trackWidth,
            _cachedPreviewWidth,
            allowance,
            allowance);
    }

    private void UpdatePreviewVerticalOffset()
    {
        PreviewTranslateTransform.Y = -(_cachedPreviewHeight + PreviewGapAboveTrack);
    }

    private void ShowPreview()
    {
        if (!ViewModel.ShouldShowPreview)
        {
            return;
        }

        PreviewFadeOutStoryboard.Stop();
        if (PreviewContainer.Visibility != Visibility.Visible)
        {
            PreviewContainer.Visibility = Visibility.Visible;
        }

        if (!_isPreviewVisible)
        {
            _isPreviewVisible = true;
            PreviewFadeInStoryboard.Begin();
        }
    }

    private void HidePreview(bool immediate)
    {
        _isPreviewVisible = false;
        _isPreviewFrozenAfterClick = false;
        _queuedBucket = -1;
        StopExactFrameRefine();
        CancelPendingFrameDecode();
        StopRenderingSubscription();
        PreviewFadeInStoryboard.Stop();

        if (immediate)
        {
            PreviewFadeOutStoryboard.Stop();
            PreviewContainer.Opacity = 0;
            PreviewContainer.Visibility = Visibility.Collapsed;
            _positionNeedsSnap = true;
            return;
        }

        if (PreviewContainer.Visibility == Visibility.Visible)
        {
            PreviewFadeOutStoryboard.Begin();
        }
        else
        {
            _positionNeedsSnap = true;
        }
    }

    private void PreviewFadeOutStoryboard_OnCompleted(object? sender, object e)
    {
        if (!_isPreviewVisible && !_isPointerInside && !_isPointerDragging)
        {
            PreviewContainer.Visibility = Visibility.Collapsed;
            _positionNeedsSnap = true;
        }
    }

    private void StartRenderingSubscription()
    {
        if (_isRenderingSubscribed)
        {
            return;
        }

        _renderClock.Restart();
        _lastRenderTimestampTicks = _renderClock.ElapsedTicks;
        CompositionTarget.Rendering += CompositionTarget_OnRendering;
        _isRenderingSubscribed = true;
    }

    private void StopRenderingSubscription()
    {
        if (!_isRenderingSubscribed)
        {
            return;
        }

        CompositionTarget.Rendering -= CompositionTarget_OnRendering;
        _isRenderingSubscribed = false;
        _renderClock.Stop();
    }

    private void CompositionTarget_OnRendering(object? sender, object e)
    {
        if (!_isPreviewVisible || _isPreviewFrozenAfterClick)
        {
            StopRenderingSubscription();
            return;
        }

        long nowTicks = _renderClock.ElapsedTicks;
        double dt = Math.Clamp((nowTicks - _lastRenderTimestampTicks) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastRenderTimestampTicks = nowTicks;

        double deltaX = _targetLeft - _currentLeft;
        bool stillMoving = Math.Abs(deltaX) > 0.5;
        if (stillMoving)
        {
            double alpha = 1.0 - Math.Exp(-GlideSmoothingRate * dt);
            _currentLeft += deltaX * alpha;
            PreviewTranslateTransform.X = _currentLeft;
        }
        else if (_currentLeft != _targetLeft)
        {
            _currentLeft = _targetLeft;
            PreviewTranslateTransform.X = _currentLeft;
        }

        if (!stillMoving)
        {
            StopRenderingSubscription();
        }
    }

    private long _requestedBucket = -1;

    private void QueueFrameForCurrentTime()
    {
        TimeSpan duration = TimeSpan.FromMilliseconds(ViewModel.Length);
        TimeSpan targetTime = TimeSpan.FromMilliseconds(ViewModel.PreviewTime);
        (long bucketIndex, TimeSpan bucketTime) = TimelinePreviewHelper.QuantizePosition(targetTime, duration);

        if (_requestedBucket != bucketIndex && _isDecodingFrame)
        {
            CancelPendingFrameDecode();
        }
        _requestedBucket = bucketIndex;
        if (bucketIndex != _displayedBucket)
        {
            _displayedExactSlot = -1;
            if (TryGetCachedBitmap(bucketIndex) is { } cachedBitmap)
            {
                _displayedBucket = bucketIndex;
                _queuedBucket = -1;
                PreviewImage.Source = cachedBitmap;
            }
            else
            {
                _queuedBucket = bucketIndex;
                _queuedBucketTime = bucketTime;

                if (!_isDecodingFrame)
                {
                    DrainQueuedFrameDecode();
                }
            }
        }
        else
        {
            _queuedBucket = -1;
        }

        ScheduleExactFrameRefine(targetTime);
    }

    private void ScheduleExactFrameRefine(TimeSpan targetTime)
    {
        long exactSlot = targetTime.Ticks;
        if (exactSlot == _pendingExactSlot && (_displayedExactSlot == exactSlot || _exactRefineTimer.IsEnabled || _isDecodingExactFrame))
        {
            return;
        }

        CancelExactFrameRefine();
        _pendingExactSlot = exactSlot;
        _pendingExactTime = targetTime;
        _exactRefineTimer.Stop();
        _exactRefineTimer.Start();
    }

    private void StopExactFrameRefine()
    {
        _exactRefineTimer.Stop();
        _pendingExactSlot = -1;
        _displayedExactSlot = -1;
        CancelExactFrameRefine();
    }

    private async void ExactRefineTimer_OnTick(object? sender, object e)
    {
        _exactRefineTimer.Stop();
        if (!_isPreviewVisible || !ViewModel.HasVideoPreview || _pendingExactSlot < 0)
        {
            return;
        }

        if (_isDecodingFrame)
        {
            // Retry shortly once the fast bucket decode completes so it doesn't compete on the decode gate.
            _exactRefineTimer.Start();
            return;
        }

        long exactSlot = _pendingExactSlot;
        if (exactSlot == _displayedExactSlot)
        {
            return;
        }

        TimeSpan exactTime = _pendingExactTime;
        int mediaVersion = ViewModel.PreviewMediaVersion;
        CancelExactFrameRefine();

        CancellationTokenSource cts = new();
        _exactRefineCts = cts;
        _isDecodingExactFrame = true;

        try
        {
            IRandomAccessStream? stream = await ViewModel.RequestPreviewFrameAsync(
                exactTime,
                TimelinePreviewHelper.DefaultMaxWidth,
                TimelinePreviewHelper.DefaultMaxHeight,
                exactFrame: true,
                cts.Token);

            if (stream is not null)
            {
                using (stream)
                {
                    if (!cts.IsCancellationRequested &&
                        _isPreviewVisible &&
                        mediaVersion == ViewModel.PreviewMediaVersion &&
                        exactSlot == _pendingExactSlot)
                    {
                        stream.Seek(0);
                        BitmapImage bitmap = new();
                        await bitmap.SetSourceAsync(stream);

                        if (!cts.IsCancellationRequested &&
                            _isPreviewVisible &&
                            mediaVersion == ViewModel.PreviewMediaVersion &&
                            exactSlot == _pendingExactSlot)
                        {
                            _displayedBucket = TimelinePreviewHelper.QuantizePosition(
                                exactTime, TimeSpan.FromMilliseconds(ViewModel.Length)).BucketIndex;
                            _displayedExactSlot = exactSlot;
                            PreviewImage.Source = bitmap;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Pointer moved or preview dismissed.
        }
        catch (Exception)
        {
            // Keep the bucketed preview frame without disrupting playback.
        }
        finally
        {
            if (ReferenceEquals(_exactRefineCts, cts))
            {
                _exactRefineCts = null;
            }

            cts.Dispose();
            _isDecodingExactFrame = false;
        }
    }

    private void CancelExactFrameRefine()
    {
        CancellationTokenSource? cts = _exactRefineCts;
        _exactRefineCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed in finally block.
        }
    }

    private async void DrainQueuedFrameDecode()
    {
        if (_isDecodingFrame || _queuedBucket < 0 || !_isPreviewVisible || !ViewModel.HasVideoPreview)
        {
            return;
        }

        long bucketIndex = _queuedBucket;
        TimeSpan bucketTime = _queuedBucketTime;
        int mediaVersion = ViewModel.PreviewMediaVersion;
        _queuedBucket = -1;

        if (bucketIndex == _displayedBucket)
        {
            return;
        }

        if (TryGetCachedBitmap(bucketIndex) is { } cachedBitmap)
        {
            _displayedBucket = bucketIndex;
            PreviewImage.Source = cachedBitmap;
            return;
        }

        _isDecodingFrame = true;
        CancellationTokenSource cts = new();
        _previewCts = cts;

        try
        {
            IRandomAccessStream? stream = await ViewModel.RequestPreviewFrameAsync(
                bucketTime,
                TimelinePreviewHelper.DefaultMaxWidth,
                TimelinePreviewHelper.DefaultMaxHeight,
                exactFrame: false,
                cts.Token);

            if (stream is not null)
            {
                using (stream)
                {
                    if (!cts.IsCancellationRequested && !_isPreviewFrozenAfterClick && mediaVersion == ViewModel.PreviewMediaVersion && bucketIndex == _requestedBucket)
                    {
                        stream.Seek(0);
                        BitmapImage bitmap = new();
                        await bitmap.SetSourceAsync(stream);

                        if (!cts.IsCancellationRequested && !_isPreviewFrozenAfterClick && mediaVersion == ViewModel.PreviewMediaVersion)
                        {
                            AddCachedBitmap(bucketIndex, bitmap);
                            if (_isPreviewVisible && bucketIndex == _requestedBucket && _displayedExactSlot < 0)
                            {
                                _displayedBucket = bucketIndex;
                                PreviewImage.Source = bitmap;
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Media changed or preview hidden immediately.
        }
        catch (Exception)
        {
            // Keep the last valid frame without disturbing playback.
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                _previewCts = null;
            }

            cts.Dispose();
            _isDecodingFrame = false;

            if (_isPreviewVisible && _queuedBucket >= 0 && _queuedBucket != _displayedBucket)
            {
                DrainQueuedFrameDecode();
            }
        }
    }

    private BitmapImage? TryGetCachedBitmap(long bucketIndex)
    {
        if (_bitmapCacheMap.TryGetValue(bucketIndex, out LinkedListNode<BitmapCacheEntry>? node))
        {
            _bitmapCacheOrder.Remove(node);
            _bitmapCacheOrder.AddFirst(node);
            return node.Value.Image;
        }

        return null;
    }

    private void AddCachedBitmap(long bucketIndex, BitmapImage image)
    {
        if (_bitmapCacheMap.TryGetValue(bucketIndex, out LinkedListNode<BitmapCacheEntry>? existing))
        {
            _bitmapCacheOrder.Remove(existing);
            existing.Value = new BitmapCacheEntry(bucketIndex, image);
            _bitmapCacheOrder.AddFirst(existing);
            return;
        }

        LinkedListNode<BitmapCacheEntry> node = new(new BitmapCacheEntry(bucketIndex, image));
        _bitmapCacheOrder.AddFirst(node);
        _bitmapCacheMap[bucketIndex] = node;

        while (_bitmapCacheMap.Count > MaxCachedBitmaps && _bitmapCacheOrder.Last is { } oldest)
        {
            _bitmapCacheOrder.RemoveLast();
            _bitmapCacheMap.Remove(oldest.Value.BucketIndex);
        }
    }

    private void ClearBitmapCache()
    {
        _bitmapCacheMap.Clear();
        _bitmapCacheOrder.Clear();
    }

    private void ResetPreviewImageState()
    {
        if (_renderedMediaVersion == ViewModel.PreviewMediaVersion)
        {
            return;
        }

        _renderedMediaVersion = ViewModel.PreviewMediaVersion;
        _displayedBucket = -1;
        _queuedBucket = -1;
        StopExactFrameRefine();
        _lastTimeText = string.Empty;
        _lastChapterText = string.Empty;
        _lastHasChapter = false;
        PreviewChapterText.Visibility = Visibility.Collapsed;
        CancelPendingFrameDecode();
        ClearBitmapCache();
        PreviewImage.Source = null;
    }

    private void CancelPendingFrameDecode()
    {
        CancellationTokenSource? cts = _previewCts;
        _previewCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed in finally block.
        }
    }
}
