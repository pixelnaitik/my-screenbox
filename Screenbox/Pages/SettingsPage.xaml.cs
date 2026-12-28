using System;
using System.Globalization;
using System.Collections.Generic;
using CommunityToolkit.WinUI.Controls;
using Screenbox.Core.Contexts;
using System.Linq;
using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Core.Enums;
using Screenbox.Core.Helpers;
using Screenbox.Core.Models;
using Screenbox.Core.ViewModels;
using Windows.Globalization;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

// The Blank Page item template is documented at https://go.microsoft.com/fwlink/?LinkId=234238

namespace Screenbox.Pages;

/// <summary>
/// An empty page that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private const string SystemDefaultLanguage = "LanguageSystemDefault";

    internal SettingsPageViewModel ViewModel => (SettingsPageViewModel)DataContext;

    internal CommonViewModel Common { get; }

    // The view model uses an empty string for "system default". Using that value directly in the
    // ComboBox would result in a blank selected item on first launch.
    private string SelectedLanguage
    {
        get => string.IsNullOrEmpty(ViewModel.Language) ? SystemDefaultLanguage : ViewModel.Language;
        set => ViewModel.Language = value.Equals(SystemDefaultLanguage) ? string.Empty : value;
    }

    private string[] VlcCommandLineHelpTextParts { get; }

    private string[] LanguageOptions => _languageOptions;

    private static readonly string[] _languageOptions = [SystemDefaultLanguage, .. ApplicationLanguages.ManifestLanguages];

    private readonly Flyout _editSpeedPresetFlyout;
    private PlaybackSpeedPresetItem? _editingPreset;

    [DynamicWindowsRuntimeCast(typeof(Flyout))]
    public SettingsPage()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<SettingsPageViewModel>();
        Common = Ioc.Default.GetRequiredService<CommonViewModel>();

        // Materialize the deferred resource before the page initializes compiled bindings
        // for its named NumberBox and buttons, including their automation labels.
        _editSpeedPresetFlyout = (Flyout)Resources["EditSpeedPresetFlyout"];
        BuildShortcutSettings();
        var helpText = Strings.Resources.VlcCommandLineHelpText;
        VlcCommandLineHelpTextParts = helpText.Contains("{0}")
            ? helpText.Split("{0}").Select(s => s.Trim()).Take(2).ToArray()
            : new[] { helpText, string.Empty };

        SettingsPlaybackSpeedPresetsExpander.RegisterPropertyChangedCallback(
            CommunityToolkit.WinUI.Controls.SettingsExpander.IsExpandedProperty,
            (_, _) =>
            {
                if (!SettingsPlaybackSpeedPresetsExpander.IsExpanded)
                {
                    ViewModel.SpeedPresetError = PlaybackSpeedPresetError.None;
                }
            });
    }

    private readonly Dictionary<string, FrameworkElement> _settingResults = new();

    private void SettingSearch_OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _settingResults.Clear();
        string query = sender.Text.Trim();
        if (query.Length > 0)
        {
            foreach (FrameworkElement element in ContentRoot.Children.OfType<FrameworkElement>())
            {
                if (element.Visibility != Visibility.Visible) continue;
                void Match(object? header, object? description)
                {
                    if (header is string title && $"{title} {description}".Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    {
                        _settingResults.TryAdd(title, element);
                    }
                }

                if (element is SettingsCard card) Match(card.Header, card.Description);
                if (element is SettingsExpander group)
                {
                    Match(group.Header, group.Description);
                    foreach (SettingsCard child in group.Items.OfType<SettingsCard>())
                    {
                        Match(child.Header, child.Description);
                    }
                }
            }
        }

        sender.ItemsSource = _settingResults.Keys.ToArray();
        NoSettings.Visibility = query.Length > 0 && _settingResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    [DynamicWindowsRuntimeCast(typeof(Control))]
    private void SettingSearch_OnQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string? title = args.ChosenSuggestion as string ?? _settingResults.Keys.FirstOrDefault();
        if (title is null || !_settingResults.TryGetValue(title, out FrameworkElement? target)) return;
        if (target is SettingsExpander group) group.IsExpanded = true;
        target.UpdateLayout();
        if (target is Control control) control.Focus(FocusState.Programmatic);
        target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.15 });
    }

    private void BuildShortcutSettings()
    {
        string[] keys = [Strings.Resources.ShortcutDisabled, .. Enumerable.Range('A', 26).Select(k => $"Ctrl + Shift + {(char)k}")];
        foreach (string action in GeneralSettingsContext.ShortcutActions)
        {
            string title = action switch
            {
                "PlayPause" => Strings.Resources.PlayPause,
                "Rewind" => Strings.Resources.Rewind,
                "FastForward" => Strings.Resources.FastForward,
                "AddBookmark" => Strings.Resources.AddBookmark,
                "LoopA" => Strings.Resources.SetLoopPointA,
                "LoopB" => Strings.Resources.SetLoopPointB,
                _ => Strings.Resources.ClearAbLoop,
            };
            int SelectedIndex() => Math.Max(0, ViewModel.GeneralSettings.GetShortcut(action) - 'A' + 1);
            ComboBox picker = new() { ItemsSource = keys, SelectedIndex = SelectedIndex() };
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(picker, title);
            SettingsCard row = new() { Header = title, Content = picker };
            picker.SelectionChanged += (_, _) =>
            {
                int key = picker.SelectedIndex > 0 ? 'A' + picker.SelectedIndex - 1 : 0;
                if (!ViewModel.GeneralSettings.TrySetShortcut(action, key))
                {
                    picker.SelectedIndex = SelectedIndex();
                    row.Description = Strings.Resources.DuplicateShortcut;
                }
                else
                {
                    row.Description = string.Empty;
                }
            };
            ShortcutSettings.Items.Add(row);
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadLibraryLocations();
        await ViewModel.LoadFrameCaptureFolderAsync();
        await AudioVisualSelector.ViewModel.InitializeVisualizers();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.OnNavigatedFrom();
    }

    private async void ManageSystemIndexingCard_Click(object sender, RoutedEventArgs e)
    {
        await Launcher.LaunchUriAsync(new Uri("ms-settings:search"));
    }

    [DynamicWindowsRuntimeCast(typeof(Frame))]
    private void ThemeComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Window.Current.Content is Frame rootFrame)
        {
            rootFrame.RequestedTheme = ViewModel.GeneralSettings.Theme;
        }
    }

    private void LanguageComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplicationLanguages.PrimaryLanguageOverride = ViewModel.Language;
    }

    private void ChangeFrameCaptureLocationHyperlink_OnClick(Hyperlink sender, HyperlinkClickEventArgs args)
    {
        ViewModel.ChangeFrameCaptureLocationCommand.Execute(null);
    }

    private void AddSpeedPresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        TryAddSpeedPresetFromInput();
    }

    private void NewSpeedPresetNumberBox_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            TryAddSpeedPresetFromInput();
            e.Handled = true;
        }
        else if (ViewModel.SpeedPresetError != PlaybackSpeedPresetError.None)
        {
            ViewModel.SpeedPresetError = PlaybackSpeedPresetError.None;
        }
    }

    private void NewSpeedPresetNumberBox_OnValueChanged(Microsoft.UI.Xaml.Controls.NumberBox sender, Microsoft.UI.Xaml.Controls.NumberBoxValueChangedEventArgs args)
    {
        if (ViewModel.SpeedPresetError != PlaybackSpeedPresetError.None)
        {
            ViewModel.SpeedPresetError = PlaybackSpeedPresetError.None;
        }
    }

    private void TryAddSpeedPresetFromInput()
    {
        double candidate;
        if (!string.IsNullOrWhiteSpace(NewSpeedPresetNumberBox.Text))
        {
            if (!PlaybackSpeedHelper.TryParseUserSpeed(NewSpeedPresetNumberBox.Text, out candidate))
            {
                ViewModel.SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
                return;
            }
        }
        else if (!double.IsNaN(NewSpeedPresetNumberBox.Value))
        {
            candidate = NewSpeedPresetNumberBox.Value;
        }
        else
        {
            ViewModel.SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
            return;
        }

        if (ViewModel.AddPlaybackSpeedPreset(candidate))
        {
            NewSpeedPresetNumberBox.Value = double.NaN;
            NewSpeedPresetNumberBox.Text = string.Empty;
        }
    }

    private void EditSpeedPresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PlaybackSpeedPresetItem item } anchor || item.IsDefault)
        {
            return;
        }

        _editingPreset = item;
        EditSpeedPresetNumberBox.Value = item.Value;
        EditSpeedPresetNumberBox.Text = item.Value.ToString("0.##", CultureInfo.CurrentCulture);
        EditSpeedPresetErrorText.Text = string.Empty;
        EditSpeedPresetErrorText.Visibility = Visibility.Collapsed;

        _editSpeedPresetFlyout.ShowAt(anchor);
    }

    private void EditSpeedPresetNumberBox_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SaveEditSpeedPreset();
            e.Handled = true;
        }
    }

    private void SaveEditSpeedPresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        SaveEditSpeedPreset();
    }

    private void CancelEditSpeedPresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        _editingPreset = null;
        _editSpeedPresetFlyout.Hide();
    }

    private void SaveEditSpeedPreset()
    {
        if (_editingPreset is null)
        {
            return;
        }

        double candidate;
        if (!string.IsNullOrWhiteSpace(EditSpeedPresetNumberBox.Text))
        {
            if (!PlaybackSpeedHelper.TryParseUserSpeed(EditSpeedPresetNumberBox.Text, out candidate))
            {
                ShowEditPresetError(PlaybackSpeedPresetError.InvalidRange);
                return;
            }
        }
        else if (!double.IsNaN(EditSpeedPresetNumberBox.Value))
        {
            candidate = EditSpeedPresetNumberBox.Value;
        }
        else
        {
            ShowEditPresetError(PlaybackSpeedPresetError.InvalidRange);
            return;
        }

        if (ViewModel.UpdatePlaybackSpeedPreset(_editingPreset, candidate))
        {
            _editingPreset = null;
            _editSpeedPresetFlyout.Hide();
        }
        else
        {
            ShowEditPresetError(ViewModel.SpeedPresetError);
        }
    }

    private void ShowEditPresetError(PlaybackSpeedPresetError error)
    {
        string text = GetSpeedPresetErrorText(error);
        EditSpeedPresetErrorText.Text = text;
        EditSpeedPresetErrorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MoveSpeedPresetUpButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlaybackSpeedPresetItem item })
        {
            ViewModel.MovePlaybackSpeedPresetUp(item);
        }
    }

    private void MoveSpeedPresetDownButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlaybackSpeedPresetItem item })
        {
            ViewModel.MovePlaybackSpeedPresetDown(item);
        }
    }

    private void RemoveSpeedPresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlaybackSpeedPresetItem item })
        {
            ViewModel.RemovePlaybackSpeedPreset(item);
        }
    }

    private void PlaybackSpeedPresetsListView_OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        ViewModel.CommitSpeedPresetOrder();
    }

    private string GetSpeedPresetErrorText(PlaybackSpeedPresetError error) => error switch
    {
        PlaybackSpeedPresetError.InvalidRange => Strings.Resources.SpeedPresetRangeError,
        PlaybackSpeedPresetError.Duplicate => Strings.Resources.SpeedPresetDuplicateError,
        PlaybackSpeedPresetError.CannotRemoveDefault or PlaybackSpeedPresetError.CannotEditDefault
            => Strings.Resources.SpeedPresetDefaultProtectedError,
        _ => string.Empty,
    };

    private Visibility GetSpeedPresetErrorVisibility(PlaybackSpeedPresetError error)
    {
        return error == PlaybackSpeedPresetError.None ? Visibility.Collapsed : Visibility.Visible;
    }
}
