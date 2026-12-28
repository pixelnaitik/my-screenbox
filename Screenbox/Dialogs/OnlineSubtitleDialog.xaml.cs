using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Screenbox.Core.ViewModels;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Labels = Screenbox.Strings.Resources;

namespace Screenbox.Dialogs;

public sealed partial class OnlineSubtitleDialog : ContentDialog
{
    private const string VaultResource = "Screenbox.SubDL";
    private const string LanguageKey = "OnlineSubtitleLanguage";
    private readonly CompositeTrackPickerViewModel _viewModel;
    private readonly IPlaybackItem? _item;
    private readonly CancellationTokenSource _closed = new();
    private readonly CultureInfo[] _languages;
    private readonly Dictionary<string, SubtitleMatch> _results = new();
    private string _savedKey = string.Empty;
    private bool _busy;

    public OnlineSubtitleDialog(CompositeTrackPickerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _item = viewModel.CurrentPlaybackItem;
        Automatic.IsChecked = !viewModel.HasOnlineSubtitle;
        _languages = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Where(c => c.TwoLetterISOLanguageName.Length == 2 && c.Name.Length == 2)
            .OrderBy(c => c.DisplayName).ToArray();
        Languages.ItemsSource = _languages.Select(c => c.DisplayName).ToArray();
        string preferred = ApplicationData.Current.LocalSettings.Values[LanguageKey] as string ?? viewModel.PreferredLanguage;
        int index = Array.FindIndex(_languages, c => c.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        Languages.SelectedIndex = index >= 0 ? index : Array.FindIndex(_languages, c => c.Name == "en");
        Filename.Text = _item?.Source is IFileMediaSource file ? file.Name : string.Empty;
        Filename.TextChanged += (_, _) => ClearResults();
        Languages.SelectionChanged += (_, _) => ClearResults();
    }

    private async void Dialog_OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        try
        {
            PasswordCredential credential = new PasswordVault().Retrieve(VaultResource, "api");
            credential.RetrievePassword();
            _savedKey = credential.Password;
            Setup.Visibility = Visibility.Collapsed;
            Forget.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            // The first lookup has no saved credential.
        }

        if (Filename.Text.Length == 0)
        {
            Status.Text = Labels.SubdlLocalOnly;
            return;
        }

        if (_savedKey.Length > 0) await RunAsync(null);
    }

    private void Dialog_OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _closed.Cancel();
        ApiKey.Password = string.Empty;
        _savedKey = string.Empty;
    }

    private void ClearResults()
    {
        _results.Clear();
        Choices.ItemsSource = null;
        Status.Text = string.Empty;
    }

    private void Forget_OnClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve(VaultResource, "api"));
            _savedKey = string.Empty;
            ApiKey.Password = string.Empty;
            Setup.Visibility = Visibility.Visible;
            Forget.Visibility = Visibility.Collapsed;
            ClearResults();
        }
        catch (Exception)
        {
            Status.Text = Labels.SubdlVaultError;
        }
    }

    private async void Search_OnClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await RunAsync(null);
    }

    private async void Choices_OnItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is string label && _results.TryGetValue(label, out SubtitleMatch? match))
        {
            await RunAsync(match);
        }
    }

    private async Task RunAsync(SubtitleMatch? selected)
    {
        if (_busy || _closed.IsCancellationRequested) return;
        if (_item is null || !ReferenceEquals(_item, _viewModel.CurrentPlaybackItem))
        {
            Status.Text = Labels.SubdlChanged;
            return;
        }

        string key = _savedKey.Length > 0 ? _savedKey : ApiKey.Password.Trim();
        if (key.Length == 0 || string.IsNullOrWhiteSpace(Filename.Text) || Languages.SelectedIndex < 0)
        {
            Status.Text = Labels.SubdlMissing;
            return;
        }

        SetBusy(true);
        CancellationToken token = _closed.Token;
        try
        {
            string language = _languages[Languages.SelectedIndex].Name;
            if (selected is null)
            {
                ClearResults();
                Status.Text = Labels.SubdlSearching;
                var matches = await _viewModel.SearchOnlineAsync(Filename.Text.Trim(), language, key, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_item, _viewModel.CurrentPlaybackItem))
                {
                    Status.Text = Labels.SubdlChanged;
                    return;
                }

                ApplicationData.Current.LocalSettings.Values[LanguageKey] = language;
                Status.Text = matches.Count == 0 ? Labels.SubdlNone : Labels.SubdlChoose;
                if (_savedKey.Length == 0)
                {
                    try
                    {
                        new PasswordVault().Add(new PasswordCredential(VaultResource, "api", key));
                        _savedKey = key;
                        ApiKey.Password = string.Empty;
                        Setup.Visibility = Visibility.Collapsed;
                        Forget.Visibility = Visibility.Visible;
                    }
                    catch (Exception)
                    {
                        Status.Text = Labels.SubdlVaultError;
                    }
                }

                foreach (SubtitleMatch match in matches)
                {
                    _results.Add($"{_results.Count + 1}.  {match.Release}   {match.Score:P0}", match);
                }

                Choices.ItemsSource = _results.Keys.ToArray();
                if (Automatic.IsChecked != true || matches.Count == 0 || !matches[0].AutoSelect) return;
                selected = matches[0];
            }

            Status.Text = Labels.SubdlLoading;
            if (await _viewModel.LoadOnlineSubtitleAsync(_item, selected, key, language, token))
            {
                Automatic.IsChecked = false;
                Status.Text = Labels.SubdlChoose;
                Hide();
            }
            else Status.Text = Labels.SubdlChanged;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            Status.Text = Labels.SubdlInvalid;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            Status.Text = Labels.SubdlRate;
        }
        catch (Exception)
        {
            Status.Text = selected is null ? Labels.SubdlFailed : Labels.SubdlBadFile;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        IsPrimaryButtonEnabled = !busy;
        Filename.IsEnabled = Languages.IsEnabled = ApiKey.IsEnabled = Forget.IsEnabled = Choices.IsEnabled = !busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
