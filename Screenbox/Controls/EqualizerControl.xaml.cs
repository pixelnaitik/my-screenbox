using System;
using System.Collections.Generic;
using System.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Core.Helpers;
using Screenbox.Core.Models;
using Screenbox.Core.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Screenbox.Controls;

public sealed partial class EqualizerControl : UserControl
{
    internal PlaybackSessionViewModel PlaybackSession { get; }

    private readonly Slider[] _bandSliders = new Slider[EqualizerHelper.BandCount];
    private IReadOnlyList<EqualizerPresetInfo>? _renderedPresets;
    private bool _isSyncing;
    private bool _isUpdatingFromControl;
    private bool _pendingPresetRebuild;
    private bool _isSubscribed;

    public EqualizerControl()
    {
        this.InitializeComponent();
        PlaybackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();
        BuildBandSliders();
        Subscribe();
        RefreshAll();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        PlaybackSession.EnsureEqualizerPresetsLoaded();
        RefreshAll();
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

    private void Subscribe()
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
        if (_isUpdatingFromControl)
        {
            return;
        }

        if (e.PropertyName == nameof(PlaybackSessionViewModel.EqualizerPresets))
        {
            SyncPresetItemsIfNeeded();
            SyncSelectionAndBands();
        }
        else if (e.PropertyName is nameof(PlaybackSessionViewModel.EqualizerPresetIndex)
                 or nameof(PlaybackSessionViewModel.EqualizerBandGains)
                 or nameof(PlaybackSessionViewModel.EqualizerEnabled))
        {
            SyncSelectionAndBands();
        }
    }

    private void BuildBandSliders()
    {
        BandsGrid.ColumnDefinitions.Clear();
        BandsGrid.Children.Clear();

        for (int i = 0; i < EqualizerHelper.BandCount; i++)
        {
            BandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel column = new()
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 4,
            };

            Slider slider = new()
            {
                Height = 128,
                Orientation = Orientation.Vertical,
                Minimum = EqualizerHelper.MinGain,
                Maximum = EqualizerHelper.MaxGain,
                StepFrequency = 0.5,
                SmallChange = 0.5,
                IsThumbToolTipEnabled = true,
                Tag = i,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            string hz = EqualizerHelper.BandLabels[i].Replace("k", "000");
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(slider, Strings.Resources.EqualizerBandLabel(hz));
            slider.ValueChanged += BandSlider_OnValueChanged;
            _bandSliders[i] = slider;

            TextBlock label = new()
            {
                Text = EqualizerHelper.BandLabels[i],
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.8,
            };

            column.Children.Add(slider);
            column.Children.Add(label);
            Grid.SetColumn(column, i);
            BandsGrid.Children.Add(column);
        }
    }

    private void RefreshAll()
    {
        SyncPresetItemsIfNeeded();
        SyncSelectionAndBands();
    }

    private void SyncPresetItemsIfNeeded()
    {
        IReadOnlyList<EqualizerPresetInfo> presets = PlaybackSession.EqualizerPresets;
        if (ReferenceEquals(_renderedPresets, presets) && PresetComboBox.Items.Count == presets.Count + 1)
        {
            return;
        }

        // Never mutate ComboBox.Items while the dropdown is open or inside SelectionChanged.
        if (PresetComboBox.IsDropDownOpen || _isUpdatingFromControl)
        {
            _pendingPresetRebuild = true;
            return;
        }

        _pendingPresetRebuild = false;
        _isSyncing = true;
        try
        {
            PresetComboBox.Items.Clear();
            PresetComboBox.Items.Add(new ComboBoxItem { Content = Strings.Resources.EqualizerCustom, Tag = -1 });

            for (int i = 0; i < presets.Count; i++)
            {
                EqualizerPresetInfo preset = presets[i];
                PresetComboBox.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Index });
            }

            _renderedPresets = presets;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void SyncSelectionAndBands()
    {
        _isSyncing = true;
        try
        {
            IReadOnlyList<EqualizerPresetInfo> presets = PlaybackSession.EqualizerPresets;
            int selectedIndex = 0;
            for (int i = 0; i < presets.Count; i++)
            {
                if (presets[i].Index == PlaybackSession.EqualizerPresetIndex)
                {
                    selectedIndex = i + 1;
                    break;
                }
            }

            if (selectedIndex < PresetComboBox.Items.Count && PresetComboBox.SelectedIndex != selectedIndex)
            {
                PresetComboBox.SelectedIndex = selectedIndex;
            }

            bool isEnabled = PlaybackSession.EqualizerEnabled;
            for (int i = 0; i < EqualizerHelper.BandCount; i++)
            {
                Slider slider = _bandSliders[i];
                if (slider.IsEnabled != isEnabled)
                {
                    slider.IsEnabled = isEnabled;
                }

                double target = PlaybackSession.EqualizerBandGains[i];
                if (Math.Abs(slider.Value - target) > 0.001)
                {
                    slider.Value = target;
                }
            }
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void PresetComboBox_OnDropDownClosed(object? sender, object e)
    {
        if (_pendingPresetRebuild)
        {
            RefreshAll();
        }
    }

    private void PresetComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || PresetComboBox.SelectedItem is not ComboBoxItem { Tag: int presetIndex })
        {
            return;
        }

        if (presetIndex < 0)
        {
            return;
        }

        _isUpdatingFromControl = true;
        try
        {
            PlaybackSession.SelectEqualizerPreset(presetIndex);
        }
        finally
        {
            _isUpdatingFromControl = false;
        }

        SyncSelectionAndBands();
    }

    private void BandSlider_OnValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isSyncing || sender is not Slider { Tag: int bandIndex })
        {
            return;
        }

        _isUpdatingFromControl = true;
        try
        {
            PlaybackSession.SetEqualizerBand(bandIndex, e.NewValue);
        }
        finally
        {
            _isUpdatingFromControl = false;
        }

        if (PresetComboBox.Items.Count > 0 && PresetComboBox.SelectedIndex != 0)
        {
            _isSyncing = true;
            try
            {
                PresetComboBox.SelectedIndex = 0;
            }
            finally
            {
                _isSyncing = false;
            }
        }
    }

    private string FormatDb(double value) => $"{value:0.#} dB";
}
