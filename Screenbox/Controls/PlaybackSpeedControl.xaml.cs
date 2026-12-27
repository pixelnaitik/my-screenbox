using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Screenbox.Core.Helpers;
using Screenbox.Core.ViewModels;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace Screenbox.Controls;

public sealed partial class PlaybackSpeedControl : UserControl
{
    internal PlaybackSessionViewModel PlaybackSession { get; }

    private bool _isSyncingInput;
    private bool _isSubscribed;

    public PlaybackSpeedControl()
    {
        this.InitializeComponent();

        PlaybackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();

        string playbackSpeed = Strings.Resources.PlaybackSpeed.ToLowerInvariant();
        ToolTipService.SetToolTip(DecreasePlaybackRateButton, Strings.Resources.DecreaseValue(playbackSpeed));
        ToolTipService.SetToolTip(IncreasePlaybackRateButton, Strings.Resources.IncreaseValue(playbackSpeed));
        ToolTipService.SetToolTip(ResetSpeedButton, Strings.Resources.Reset);

        SyncInputFromSession();
        RebuildPresetButtons();
        SubscribeSessionEvents();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeSessionEvents();
        SyncInputFromSession();
        RebuildPresetButtons();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
        {
            return;
        }

        PlaybackSession.PropertyChanged -= PlaybackSession_OnPropertyChanged;
        _isSubscribed = false;
    }

    private void SubscribeSessionEvents()
    {
        if (_isSubscribed)
        {
            return;
        }

        PlaybackSession.PropertyChanged += PlaybackSession_OnPropertyChanged;
        _isSubscribed = true;
    }

    private void PlaybackSession_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackSessionViewModel.SpeedPresets))
        {
            RebuildPresetButtons();
        }
        else if (e.PropertyName == nameof(PlaybackSessionViewModel.PlaybackRate))
        {
            SyncInputFromSession();
            UpdatePresetCheckedStates();
        }
    }

    private void SyncInputFromSession()
    {
        _isSyncingInput = true;
        try
        {
            double normalized = PlaybackSpeedHelper.Normalize(PlaybackSession.PlaybackRate);
            SpeedNumberBox.Value = normalized;
            SpeedNumberBox.Text = normalized.ToString("0.##", CultureInfo.CurrentCulture);
            ClearError();
        }
        finally
        {
            _isSyncingInput = false;
        }
    }

    private void SpeedSlider_OnValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        double newValue = PlaybackSpeedHelper.Normalize(e.NewValue);
        if (!PlaybackSpeedHelper.AreClose(SpeedSlider.Value, newValue))
        {
            SpeedSlider.Value = newValue;
        }
    }

    private void SpeedNumberBox_OnValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingInput || double.IsNaN(args.NewValue))
        {
            return;
        }

        ApplyValidatedSpeed(args.NewValue);
    }

    private void SpeedNumberBox_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ApplySpeedFromInput();
            e.Handled = true;
        }
    }

    private void ApplySpeedButton_OnClick(object sender, RoutedEventArgs e)
    {
        ApplySpeedFromInput();
    }

    private void ApplySpeedFromInput()
    {
        if (!string.IsNullOrWhiteSpace(SpeedNumberBox.Text))
        {
            if (PlaybackSpeedHelper.TryParseUserSpeed(SpeedNumberBox.Text, out double parsed))
            {
                ApplyValidatedSpeed(parsed);
                return;
            }

            ShowError(Strings.Resources.SpeedPresetRangeError);
            return;
        }

        if (!double.IsNaN(SpeedNumberBox.Value))
        {
            ApplyValidatedSpeed(SpeedNumberBox.Value);
            return;
        }

        ShowError(Strings.Resources.SpeedPresetRangeError);
    }

    private void ApplyValidatedSpeed(double candidate)
    {
        if (!PlaybackSpeedHelper.IsValid(candidate))
        {
            ShowError(Strings.Resources.SpeedPresetRangeError);
            return;
        }

        ClearError();
        double normalized = PlaybackSpeedHelper.Normalize(candidate);
        PlaybackSession.SetPlaybackRateCommand.Execute(normalized);
        SyncInputFromSession();
    }

    private void DecreaseRateButton_OnClick(object sender, RoutedEventArgs e)
    {
        double next = PlaybackSpeedHelper.Normalize(SpeedSlider.Value - PlaybackSpeedHelper.Step);
        PlaybackSession.SetPlaybackRateCommand.Execute(next);

        AutomationPeer peer = FrameworkElementAutomationPeer.FromElement(DecreasePlaybackRateButton)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(DecreasePlaybackRateButton);
        peer.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.CurrentThenMostRecent,
            $"{Strings.Resources.PlaybackSpeed}: {FormatPlaybackRate(next)}",
            "PlaybackRateDecreaseActivityId");
    }

    private void IncreaseRateButton_OnClick(object sender, RoutedEventArgs e)
    {
        double next = PlaybackSpeedHelper.Normalize(SpeedSlider.Value + PlaybackSpeedHelper.Step);
        PlaybackSession.SetPlaybackRateCommand.Execute(next);

        AutomationPeer peer = FrameworkElementAutomationPeer.FromElement(IncreasePlaybackRateButton)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(IncreasePlaybackRateButton);
        peer.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.CurrentThenMostRecent,
            $"{Strings.Resources.PlaybackSpeed}: {FormatPlaybackRate(next)}",
            "PlaybackRateIncreaseActivityId");
    }

    private void RebuildPresetButtons()
    {
        PresetsPanel.Children.Clear();
        IReadOnlyList<double> presets = PlaybackSession.SpeedPresets;

        foreach (double speed in presets)
        {
            ToggleButton button = new()
            {
                Content = FormatPlaybackRate(speed),
                Command = PlaybackSession.SetPlaybackRateCommand,
                CommandParameter = speed,
                CornerRadius = new CornerRadius(16),
                MinWidth = 54,
                Padding = new Thickness(10, 5, 10, 6),
                IsChecked = PlaybackSpeedHelper.AreClose(speed, PlaybackSession.PlaybackRate),
                Tag = speed,
            };
            button.Click += PlaybackRateToggleButton_OnClick;
            PresetsPanel.Children.Add(button);
        }
    }

    private void UpdatePresetCheckedStates()
    {
        double currentRate = PlaybackSession.PlaybackRate;
        foreach (UIElement child in PresetsPanel.Children)
        {
            if (child is ToggleButton { Tag: double speed } tb)
            {
                tb.IsChecked = PlaybackSpeedHelper.AreClose(speed, currentRate);
            }
        }
    }

    private void PlaybackRateToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: double speed } tb)
        {
            // Keep the active speed button checked when clicked again.
            tb.IsChecked = PlaybackSpeedHelper.AreClose(speed, PlaybackSession.PlaybackRate);
        }
    }

    private void ShowError(string message)
    {
        ValidationErrorText.Text = message;
        ValidationErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ValidationErrorText.Text = string.Empty;
        ValidationErrorText.Visibility = Visibility.Collapsed;
    }

    private string FormatPlaybackRate(double playbackRate) => PlaybackSpeedHelper.FormatSpeed(playbackRate);

    private Visibility IsHighSpeedWarningVisible(double playbackRate) =>
        playbackRate > 3.0 ? Visibility.Visible : Visibility.Collapsed;
}
