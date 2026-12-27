using System;
using System.Collections.Generic;
using System.Text;
using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Core.Models;
using Screenbox.Core.ViewModels;
using Screenbox.Helpers;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Screenbox.Controls;

public sealed partial class PropertiesView : UserControl
{
    public static readonly DependencyProperty MediaProperty = DependencyProperty.Register(
        nameof(Media),
        typeof(MediaViewModel),
        typeof(PropertiesView),
        new PropertyMetadata(null, OnMediaChanged));

    public MediaViewModel? Media
    {
        get => (MediaViewModel?)GetValue(MediaProperty);
        set => SetValue(MediaProperty, value);
    }

    internal PropertyViewModel ViewModel => (PropertyViewModel)DataContext;

    public PropertiesView()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<PropertyViewModel>();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Media == null) return;
        await ViewModel.LoadPropertiesAsync(Media);
        Bindings.Update();
    }

    private static void OnMediaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        PropertiesView view = (PropertiesView)d;
        MediaViewModel? media = (MediaViewModel?)e.NewValue;
        if (media == null) return;

        view.ViewModel.UpdateProperties(media);
    }

    private async void CopyAllButton_OnClick(object sender, RoutedEventArgs e)
    {
        StringBuilder sb = new();
        AppendSection(sb, Strings.Resources.Media, ViewModel.MediaProperties);
        AppendTrackGroups(sb, Strings.Resources.Video, ViewModel.VideoTrackGroups);
        AppendTrackGroups(sb, Strings.Resources.Audio, ViewModel.AudioTrackGroups);
        AppendTrackGroups(sb, Strings.Resources.Subtitles, ViewModel.SubtitleTrackGroups);
        AppendSection(sb, Strings.Resources.File, ViewModel.FileProperties);
        if (Media is not null && !string.IsNullOrEmpty(Media.Location))
        {
            sb.AppendLine($"{Strings.Resources.PropertyFileLocation}: {Media.Location}");
        }

        DataPackage package = new();
        package.SetText(sb.ToString().TrimEnd());
        Clipboard.SetContent(package);
        Clipboard.Flush();

        CopyAllButtonText.Text = Strings.Resources.Copied;
        await System.Threading.Tasks.Task.Delay(1500);
        CopyAllButtonText.Text = Strings.Resources.CopyAll;
    }

    private static void AppendSection(StringBuilder sb, string title, IReadOnlyList<MediaMetadata> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine($"[{title}]");
        foreach (MediaMetadata item in items)
        {
            sb.AppendLine($"{ItemLabelHelper.GetMediaPropertyResourceString(item.Key)}: {item.Value}");
        }

        sb.AppendLine();
    }

    private static void AppendTrackGroups(StringBuilder sb, string title, IReadOnlyList<TrackPropertyGroup> groups)
    {
        if (groups.Count == 0)
        {
            return;
        }

        foreach (TrackPropertyGroup group in groups)
        {
            string header = groups.Count > 1 ? $"{title} #{group.Index}" : title;
            if (!string.IsNullOrEmpty(group.Subtitle))
            {
                header = $"{header} ({group.Subtitle})";
            }

            AppendSection(sb, header, group.Properties);
        }
    }
}
