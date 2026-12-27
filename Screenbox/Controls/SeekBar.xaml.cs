using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI;
using Screenbox.Core;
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
    private const double CardHorizontalBorderAndPadding = 8.0; // 3px padding + 1px border on each side
    private const double CardVerticalBorderAndPadding = 8.0;   // 3px padding + 1px border on each side
    private const double TimestampRowHeight = 20.0;
    private const double ImageToTimestampSpacing = 3.0;
    private const double GlideSmoothingRate = 34.0;
    private const int MaxCachedBitmaps = 48;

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

    private readonly Stopwatch _renderClock = new();
    private readonly Dictionary<long, LinkedListNode<BitmapCacheEntry>> _bitmapCacheMap = new();
    private readonly LinkedList<BitmapCacheEntry> _bitmapCacheOrder = new();

    private Thumb? _seekBarThumb;
    private CancellationTokenSource? _previewCts;
    private bool _isPointerInside;
    private bool _isPointerDragging;
    private bool _isPreviewVisible;
    private bool _isRenderingSubscribed;
    private bool _isDecodingFrame;
    private bool _positionNeedsSnap = true;
    private double _targetPointerX;
    private double _targetLeft;
    private double _currentLeft;
    private double _cachedPreviewWidth = 64;
    private double _cachedPreviewHeight = TimestampRowHeight + CardVerticalBorderAndPadding;
    private double _lastFrameSizeWidth = -1;
    private double _lastFrameSizeHeight = -1;
    private bool _lastHasVideoPreview;
    private double _lastTimestampWidth;
    private long _displayedBucket = -1;
    private long _queuedBucket = -1;
    private TimeSpan _queuedBucketTime;
    private int _renderedMediaVersion = -1;
    private long _lastRenderTimestampTicks;
    private string _lastTimeText = string.Empty;

    private readonly record struct BitmapCacheEntry(long BucketIndex, BitmapImage Image);

    public SeekBar()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<SeekBarViewModel>();
        RegisterSeekBarPointerHandlers();

        PreviewContainer.SizeChanged += PreviewContainer_OnSizeChanged;
        ViewModel.PropertyChanged += ViewModelOnPropertyChanged;
    }

    private void SeekBar_OnUnloaded(object sender, RoutedEventArgs e)
    {
        HidePreview(immediate: true);
        StopRenderingSubscription();
        CancelPendingFrameDecode();
    }

    private void PreviewContainer_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _cachedPreviewWidth = e.NewSize.Width;
            _cachedPreviewHeight = e.NewSize.Height;
            UpdatePreviewVerticalOffset();
            UpdateTargetHorizontalOffset();
        }
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.ShouldShowPreview) when !ViewModel.ShouldShowPreview:
                HidePreview(immediate: false);
                break;
            case nameof(ViewModel.PreviewMediaVersion):
                ResetPreviewImageState();
                break;
            case nameof(ViewModel.HasVideoPreview):
            case nameof(ViewModel.PreviewVideoWidth):
            case nameof(ViewModel.PreviewVideoHeight):
                UpdatePreviewFrameSizeIfNeeded();
                UpdateTargetHorizontalOffset();
                UpdatePreviewVerticalOffset();
                break;
        }
    }

    private void RegisterSeekBarPointerHandlers()
    {
        SeekBarSlider.AddHandler(PointerPressedEvent, (PointerEventHandler)PointerPressedEventHandler, true);
        SeekBarSlider.AddHandler(PointerReleasedEvent, (PointerEventHandler)PointerReleasedEventHandler, true);
        SeekBarSlider.AddHandler(PointerCanceledEvent, (PointerEventHandler)PointerReleasedEventHandler, true);
        SeekBarSlider.AddHandler(PointerMovedEvent, (PointerEventHandler)PointerMovedEventHandler, true);
    }

    private void PointerPressedEventHandler(object sender, PointerRoutedEventArgs e)
    {
        ViewModel.OnSeekBarPointerEvent(true);

        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            return;
        }

        _isPointerDragging = true;
        PointerPoint pointerPoint = e.GetCurrentPoint(SeekBarSlider);
        HandleScrubPointerUpdate(pointerPoint);
    }

    private void PointerReleasedEventHandler(object sender, PointerRoutedEventArgs e)
    {
        bool wasDragging = _isPointerDragging;
        _isPointerDragging = false;
        ViewModel.OnSeekBarPointerEvent(false);

        if (wasDragging && !IsPointerWithinSlider(e.GetCurrentPoint(SeekBarSlider).Position))
        {
            _isPointerInside = false;
            ViewModel.ShouldShowPreview = false;
            HidePreview(immediate: false);
        }
    }

    private void PointerMovedEventHandler(object s, PointerRoutedEventArgs e)
    {
        // Do not show hover-only preview popups for touch input.
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch && !_isPointerDragging)
        {
            return;
        }

        if (ProgressOnly || SeekBarSlider.ActualWidth <= 0 || ViewModel.Length <= 0)
        {
            return;
        }

        PointerPoint pointerPoint = e.GetCurrentPoint(SeekBarSlider);
        HandleScrubPointerUpdate(pointerPoint);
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

        _isPointerInside = false;
        ViewModel.ShouldShowPreview = false;
        HidePreview(immediate: false);
    }

    private void SeekBarSlider_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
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
        if (_seekBarThumb != null)
        {
            // When Thumb is pressed, it hijacks pointer events until it's released.
            _seekBarThumb.PointerReleased += SeekBarThumb_PointerReleased;
        }
    }

    private void SeekBarThumb_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _isPointerDragging = false;
        if (!IsPointerWithinSlider(e.GetCurrentPoint(SeekBarSlider).Position))
        {
            _isPointerInside = false;
            ViewModel.ShouldShowPreview = false;
            HidePreview(immediate: false);
        }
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
        UpdatePreviewTime(_targetPointerX);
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

    private void UpdatePreviewTime(double pointerX)
    {
        double thumbWidth = _seekBarThumb?.ActualWidth ?? 0;
        double normalizedPosition = TimelinePreviewHelper.ComputeNormalizedPosition(
            pointerX,
            SeekBarSlider.ActualWidth,
            thumbWidth);
        ViewModel.UpdatePreviewTime(normalizedPosition);
        string text = Humanizer.ToDuration(ViewModel.PreviewTime);
        if (!string.Equals(_lastTimeText, text, StringComparison.Ordinal))
        {
            _lastTimeText = text;
            PreviewTimeText.Text = text;
            if (!ViewModel.HasVideoPreview)
            {
                _lastTimestampWidth = Math.Max(48, (text.Length * 8.0) + 20.0);
                _cachedPreviewWidth = _lastTimestampWidth;
            }
        }
    }

    private void UpdatePreviewFrameSizeIfNeeded()
    {
        bool hasVideo = ViewModel.HasVideoPreview;
        if (!hasVideo)
        {
            if (_lastHasVideoPreview || _lastFrameSizeWidth != 0 || _lastFrameSizeHeight != 0)
            {
                _lastHasVideoPreview = false;
                _lastFrameSizeWidth = 0;
                _lastFrameSizeHeight = 0;
                PreviewImageFrame.Visibility = Visibility.Collapsed;
                _cachedPreviewWidth = Math.Max(48, _lastTimestampWidth);
                _cachedPreviewHeight = TimestampRowHeight + CardVerticalBorderAndPadding;
            }

            return;
        }

        (uint frameWidth, uint frameHeight) = TimelinePreviewHelper.ComputePreviewSize(
            ViewModel.PreviewVideoWidth,
            ViewModel.PreviewVideoHeight,
            TimelinePreviewHelper.DefaultMaxWidth,
            TimelinePreviewHelper.DefaultMaxHeight);

        if (!_lastHasVideoPreview || _lastFrameSizeWidth != frameWidth || _lastFrameSizeHeight != frameHeight)
        {
            _lastHasVideoPreview = true;
            _lastFrameSizeWidth = frameWidth;
            _lastFrameSizeHeight = frameHeight;
            PreviewImageFrame.Width = frameWidth;
            PreviewImageFrame.Height = frameHeight;
            PreviewImageFrame.Visibility = Visibility.Visible;
            _cachedPreviewWidth = frameWidth + CardHorizontalBorderAndPadding;
            _cachedPreviewHeight = frameHeight + ImageToTimestampSpacing + TimestampRowHeight + CardVerticalBorderAndPadding;
        }
    }

    private void UpdateTargetHorizontalOffset()
    {
        double trackWidth = SeekBarSlider.ActualWidth;
        if (trackWidth <= 0)
        {
            return;
        }

        _targetLeft = TimelinePreviewHelper.ComputeClampedLeft(
            _targetPointerX,
            trackWidth,
            _cachedPreviewWidth,
            EdgeOverflowAllowance,
            EdgeOverflowAllowance);
    }

    private void UpdatePreviewVerticalOffset()
    {
        // Positioned inside a zero-height Canvas aligned to the top of SeekBar,
        // so negative Y floats the preview card just above the slider without shifting layout.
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
        _queuedBucket = -1;
        StopRenderingSubscription();
        PreviewFadeInStoryboard.Stop();

        if (immediate)
        {
            CancelPendingFrameDecode();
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
        if (!_isPreviewVisible)
        {
            StopRenderingSubscription();
            return;
        }

        long nowTicks = _renderClock.ElapsedTicks;
        double dt = Math.Clamp((nowTicks - _lastRenderTimestampTicks) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastRenderTimestampTicks = nowTicks;

        double deltaX = _targetLeft - _currentLeft;
        bool stillMoving = Math.Abs(deltaX) > 0.35;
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

        // Stop subscribing when settled and no queued frame decode remains.
        if (!stillMoving && _queuedBucket < 0 && !_isDecodingFrame)
        {
            StopRenderingSubscription();
        }
    }

    private void QueueFrameForCurrentTime()
    {
        TimeSpan duration = TimeSpan.FromMilliseconds(ViewModel.Length);
        TimeSpan targetTime = TimeSpan.FromMilliseconds(ViewModel.PreviewTime);
        (long bucketIndex, TimeSpan bucketTime) = TimelinePreviewHelper.QuantizePosition(targetTime, duration);

        if (bucketIndex == _displayedBucket)
        {
            _queuedBucket = -1;
            return;
        }

        // 1. Instant UI-thread bitmap cache hit (zero async, zero decode).
        if (TryGetCachedBitmap(bucketIndex) is { } cachedBitmap)
        {
            _displayedBucket = bucketIndex;
            _queuedBucket = -1;
            PreviewImage.Source = cachedBitmap;
            return;
        }

        // 2. Always track the latest requested bucket without killing an in-flight decode,
        //    so sweeping quickly across the timeline displays a smooth live sequence of frames.
        _queuedBucket = bucketIndex;
        _queuedBucketTime = bucketTime;

        if (!_isDecodingFrame)
        {
            DrainQueuedFrameDecode();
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
                cts.Token);

            if (stream is not null)
            {
                using (stream)
                {
                    if (!cts.IsCancellationRequested && mediaVersion == ViewModel.PreviewMediaVersion)
                    {
                        stream.Seek(0);
                        BitmapImage bitmap = new();
                        await bitmap.SetSourceAsync(stream);

                        if (mediaVersion == ViewModel.PreviewMediaVersion)
                        {
                            AddCachedBitmap(bucketIndex, bitmap);
                            if (_isPreviewVisible)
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
        _lastTimeText = string.Empty;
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
