using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Screenbox.Core.Helpers;
using Screenbox.Core.Models;
using Screenbox.Core.ViewModels;
using Screenbox.Helpers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace Screenbox.Controls;

public sealed partial class PlayerControls : UserControl
{
    public static readonly DependencyProperty BackgroundTransitionProperty = DependencyProperty.Register(
        nameof(BackgroundTransition),
        typeof(BrushTransition),
        typeof(PlayerControls),
        new PropertyMetadata(null));

    public BrushTransition BackgroundTransition
    {
        [DynamicWindowsRuntimeCast(typeof(BrushTransition))]
        get => (BrushTransition)GetValue(BackgroundTransitionProperty);
        set => SetValue(BackgroundTransitionProperty, value);
    }

    public MenuFlyout? PlayerContextMenu
    {
        [DynamicWindowsRuntimeCast(typeof(MenuFlyout))]
        get => (MenuFlyout?)MoreButton.Flyout;
    }

    internal PlayerControlsViewModel ViewModel => (PlayerControlsViewModel)DataContext;

    internal CommonViewModel Common { get; }

    internal PlaybackSessionViewModel PlaybackSession { get; }

    private Flyout? _castFlyout;
    private RadioMenuFlyoutItem? _customSpeedMenuItem;
    private bool _speedSessionSubscribed;

    public PlayerControls()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<PlayerControlsViewModel>();
        Common = Ioc.Default.GetRequiredService<CommonViewModel>();
        PlaybackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();

        Loaded += PlayerControls_OnLoaded;
        Unloaded += PlayerControls_OnUnloaded;
        SubscribeSpeedSession();
        RebuildPlaybackSpeedMenu();
    }

    private void PlayerControls_OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeSpeedSession();
        RebuildPlaybackSpeedMenu();
    }

    private void PlayerControls_OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_speedSessionSubscribed)
        {
            return;
        }

        PlaybackSession.PropertyChanged -= PlaybackSession_OnPropertyChanged;
        _speedSessionSubscribed = false;
    }

    private void SubscribeSpeedSession()
    {
        if (_speedSessionSubscribed)
        {
            return;
        }

        PlaybackSession.PropertyChanged += PlaybackSession_OnPropertyChanged;
        _speedSessionSubscribed = true;
    }

    private void PlaybackSession_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackSessionViewModel.SpeedPresets))
        {
            RebuildPlaybackSpeedMenu();
        }
        else if (e.PropertyName == nameof(PlaybackSessionViewModel.PlaybackRate))
        {
            UpdatePlaybackSpeedMenuCheckedState();
        }
    }

    private void NormalPlayerContextMenu_OnOpening(object sender, object e)
    {
        RebuildPlaybackSpeedMenu();
        RebuildBookmarksMenu();
    }

    public void FocusFirstButton(FocusState value = FocusState.Programmatic)
    {
        PlayPauseButton.Focus(value);
    }

    private FrameworkElement MenuAnchor => CompactSettingsButton.Visibility == Visibility.Visible ? CompactSettingsButton : MoreButton;

    private void CastMenuFlyoutItem_OnClick(object sender, RoutedEventArgs e)
    {
        _castFlyout ??= CastControl.GetFlyout();
        _castFlyout.ShowAt(MenuAnchor, new FlyoutShowOptions { Placement = GlobalizationHelper.MirrorWhenRightToLeft(FlyoutPlacementMode.TopEdgeAlignedRight) });
    }

    [DynamicWindowsRuntimeCast(typeof(Flyout))]
    private void CustomSpeedMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        Flyout customSpeedFlyout = (Flyout)Resources["CustomPlaybackSpeedFlyout"];
        customSpeedFlyout.ShowAt(MenuAnchor);
    }

    [DynamicWindowsRuntimeCast(typeof(Flyout))]
    private void CustomAspectRatioMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        Flyout customAspectFlyout = (Flyout)Resources["CustomAspectRatioFlyout"];
        AspectRatioTextBox.Header = Strings.Resources.CustomAspectRatio;
        customAspectFlyout.ShowAt(MenuAnchor);
    }

    [DynamicWindowsRuntimeCast(typeof(Flyout))]
    private void EqualizerMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        Flyout equalizerFlyout = (Flyout)Resources["EqualizerFlyout"];
        equalizerFlyout.ShowAt(MenuAnchor);
    }

    [DynamicWindowsRuntimeCast(typeof(Flyout))]
    private void VideoAdjustmentsMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        Flyout adjustmentsFlyout = (Flyout)Resources["VideoAdjustmentsFlyout"];
        adjustmentsFlyout.ShowAt(MenuAnchor);
    }

    [DynamicWindowsRuntimeCast(typeof(UIElement))]
    private void VolumeButton_OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint((UIElement)sender);
        int mouseWheelDelta = pointer.Properties.MouseWheelDelta;
        bool isTouchpad = TouchpadHelper.IsTouchpadDelta(mouseWheelDelta);
        int volumeChange = isTouchpad
            ? (mouseWheelDelta < 0 ? 5 : -5)
            : (mouseWheelDelta > 0 ? 5 : -5);
        VolumeControl.ViewModel.SetVolume(volumeChange, true);
        e.Handled = true;
    }

    private bool IsAbLoopClearEnabled(TimeSpan? pointA, TimeSpan? pointB)
    {
        return pointA.HasValue || pointB.HasValue;
    }

    private void RebuildBookmarksMenu()
    {
        BookmarksSubMenu.Items.Clear();

        MenuFlyoutItem addItem = new()
        {
            Command = PlaybackSession.AddBookmarkCommand,
            Icon = new FontIcon { Glyph = "\uE710" },
            Text = Strings.Resources.AddBookmark,
        };
        BookmarksSubMenu.Items.Add(addItem);
        BookmarksSubMenu.Items.Add(new MenuFlyoutSeparator());

        if (PlaybackSession.Bookmarks.Count == 0)
        {
            BookmarksSubMenu.Items.Add(new MenuFlyoutItem
            {
                IsEnabled = false,
                Text = Strings.Resources.NoBookmarks,
            });
            return;
        }

        MenuFlyoutSubItem removeSubMenu = new()
        {
            Icon = new FontIcon { Glyph = "\uE74D" },
            Text = Strings.Resources.Remove,
        };

        foreach (MediaBookmark bookmark in PlaybackSession.Bookmarks)
        {
            BookmarksSubMenu.Items.Add(new MenuFlyoutItem
            {
                Command = PlaybackSession.JumpToBookmarkCommand,
                CommandParameter = bookmark,
                Text = bookmark.Label,
            });
            removeSubMenu.Items.Add(new MenuFlyoutItem
            {
                Command = PlaybackSession.RemoveBookmarkCommand,
                CommandParameter = bookmark,
                Text = bookmark.Label,
            });
        }

        BookmarksSubMenu.Items.Add(new MenuFlyoutSeparator());
        BookmarksSubMenu.Items.Add(removeSubMenu);
    }

    private bool IsCastButtonEnabled(bool hasActiveItem)
    {
        if (_castFlyout?.Content is CastControl control)
        {
            return control.ViewModel.IsCasting || hasActiveItem;
        }

        return hasActiveItem;
    }

    [DynamicWindowsRuntimeCast(typeof(RadioMenuFlyoutItem))]
    private void AspectRatioTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        string aspectRatio = AspectRatioTextBox.Text;
        if (!aspectRatio.Contains(':')) return;
        if (AspectRatioSubMenu.Items?.FirstOrDefault(x => (string)x.Tag == aspectRatio) is RadioMenuFlyoutItem
            matchItem)
        {
            matchItem.Command?.Execute(matchItem.CommandParameter);
        }
        else
        {
            PlaybackSession.SetAspectRatioCommand.Execute(aspectRatio);
        }
    }

    private void PlayPauseKeyboardAccelerator_OnInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.HandlePlaybackStateToggleKey();
        args.Handled = true;
    }

    [DynamicWindowsRuntimeCast(typeof(SelectorItem))]
    private void PreviousNextKeyboardAccelerator_OnInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (FocusManager.GetFocusedElement() is SelectorItem && args.KeyboardAccelerator.Key is VirtualKey.PageUp or VirtualKey.PageDown)
        {
            args.Handled = true;
            return;
        }

        ViewModel.HandleTrackNavigationKey(args.KeyboardAccelerator.Key, args.KeyboardAccelerator.Modifiers);
        args.Handled = true;
    }

    private void ToggleSubtitleKeyboardAccelerator_OnInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Ignore subtitle toggle when the key is pressed without modifiers and subtitles cannot be uniquely selected.
        if (args.KeyboardAccelerator.Modifiers == VirtualKeyModifiers.None && !ViewModel.HasSingleSubtitleTrackCount)
            return;

        ViewModel.HandleSubtitleToggleKey(args.KeyboardAccelerator.Modifiers);
        args.Handled = true;
    }

    private void KeyboardAcceleratorRotateCounterClockwise_OnInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        PlaybackSession.RotateVideoByCommand.Execute(-90);
        args.Handled = true;
    }

    private Visibility GetChapterVisibility(bool isEnabled, int count)
    {
        return isEnabled && count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildPlaybackSpeedMenu()
    {
        IReadOnlyList<double> presets = PlaybackSession.SpeedPresets;
        double currentRate = PlaybackSession.PlaybackRate;
        PlaybackSpeedSubMenu.Items.Clear();

        foreach (double speed in presets)
        {
            RadioMenuFlyoutItem item = new()
            {
                Command = PlaybackSession.SetPlaybackRateCommand,
                CommandParameter = speed,
                GroupName = "SpeedGroup",
                IsChecked = PlaybackSpeedHelper.AreClose(currentRate, speed),
                Text = PlaybackSpeedHelper.FormatSpeed(speed),
            };
            PlaybackSpeedSubMenu.Items.Add(item);
        }

        PlaybackSpeedSubMenu.Items.Add(new MenuFlyoutSeparator());

        _customSpeedMenuItem = new RadioMenuFlyoutItem
        {
            GroupName = "SpeedGroup",
        };
        _customSpeedMenuItem.Click += CustomSpeedMenuItem_OnClick;
        PlaybackSpeedSubMenu.Items.Add(_customSpeedMenuItem);

        UpdateCustomSpeedMenuItem(currentRate, presets);
    }

    [DynamicWindowsRuntimeCast(typeof(RadioMenuFlyoutItem))]
    private void UpdatePlaybackSpeedMenuCheckedState()
    {
        double currentRate = PlaybackSession.PlaybackRate;
        foreach (MenuFlyoutItemBase entry in PlaybackSpeedSubMenu.Items)
        {
            if (entry is RadioMenuFlyoutItem item && item.CommandParameter is double presetRate)
            {
                item.IsChecked = PlaybackSpeedHelper.AreClose(currentRate, presetRate);
            }
        }

        UpdateCustomSpeedMenuItem(currentRate, PlaybackSession.SpeedPresets);
    }

    private void UpdateCustomSpeedMenuItem(double currentRate, IReadOnlyList<double> presets)
    {
        if (_customSpeedMenuItem is null)
        {
            return;
        }

        bool isCustom = !PlaybackSpeedHelper.MatchesPreset(currentRate, presets);
        _customSpeedMenuItem.IsChecked = isCustom;
        _customSpeedMenuItem.Text = isCustom
            ? $"{Strings.Resources.Custom} ({PlaybackSpeedHelper.FormatSpeed(currentRate)})"
            : Strings.Resources.Custom;
    }

    private bool IsAspectRatioSelected(string currentAspectRatio, string targetAspectRatio)
    {
        return string.Equals(currentAspectRatio, targetAspectRatio, StringComparison.Ordinal);
    }

    private bool IsCustomAspectRatio(string aspectRatio)
    {
        foreach (var item in AspectRatioSubMenu.Items.OfType<RadioMenuFlyoutItem>())
        {
            if (item.CommandParameter is string presetAspectRatio
                && string.Equals(aspectRatio, presetAspectRatio, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
