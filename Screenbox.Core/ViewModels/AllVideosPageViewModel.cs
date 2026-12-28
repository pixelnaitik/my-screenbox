using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Screenbox.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using CommunityToolkit.WinUI;
using Screenbox.Core.Contexts;
using Screenbox.Core.Helpers;
using Screenbox.Core.Models;
using Windows.System;

namespace Screenbox.Core.ViewModels;

public sealed partial class AllVideosPageViewModel : ObservableRecipient,
    IRecipient<PropertyChangedMessage<VideosLibrary>>
{
    [ObservableProperty] public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial MediaViewModel? ContextMedia { get; set; }

    private readonly BulkObservableCollection<MediaViewModel> _videos = new();

    public ObservableCollection<MediaViewModel> Videos => _videos;

    private readonly LibraryContext _libraryContext;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly DispatcherQueueTimer _timer;

    private readonly IPlaybackProgressTracker _progress;
    private readonly GeneralSettingsContext _settings;
    private readonly IDatabaseService _database;
    private int _revision;

    public enum CollectionKind { All, Series, Recent, InProgress, Bookmarked }

    [ObservableProperty] public partial int CollectionIndex { get; set; }
    [ObservableProperty] public partial string[] SeriesNames { get; private set; } = [];
    [ObservableProperty] public partial string? SelectedSeries { get; set; }
    [ObservableProperty] public partial bool IsSeriesView { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial bool LoadFailed { get; private set; }

    partial void OnCollectionIndexChanged(int value)
    {
        if (value >= 0) UpdateVideos();
    }

    partial void OnSelectedSeriesChanged(string? value)
    {
        if (value is not null && IsSeriesView) UpdateVideos();
    }

    public AllVideosPageViewModel(LibraryContext libraryContext, IPlaybackProgressTracker progress,
        GeneralSettingsContext settings, IDatabaseService database)
    {
        _libraryContext = libraryContext;
        _progress = progress;
        _settings = settings;
        _database = database;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _timer = _dispatcherQueue.CreateTimer();

        Messenger.Register<PropertyChangedMessage<VideosLibrary>>(this);
    }

    public void Receive(PropertyChangedMessage<VideosLibrary> message)
    {
        _dispatcherQueue.TryEnqueue(UpdateVideos);
    }

    public async void UpdateVideos()
    {
        int revision = ++_revision;
        var kind = (CollectionKind)CollectionIndex;
        IsSeriesView = kind == CollectionKind.Series;
        LoadFailed = IsEmpty = false;
        IsLoading = true;
        IReadOnlyList<MediaViewModel> videos = _libraryContext.Videos.Videos;
        try
        {
            switch (kind)
            {
                case CollectionKind.Series:
                    string[] names = videos.Select(v => v.Episode?.Series).OfType<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                    if (!SeriesNames.SequenceEqual(names) || (SelectedSeries is null && names.Length > 0))
                    {
                        string? previous = SelectedSeries;
                        SeriesNames = names;
                        SelectedSeries = names.FirstOrDefault(n => n == previous) ?? names.FirstOrDefault();
                        if (revision != _revision) return;
                    }

                    videos = EpisodesFor(videos, SelectedSeries);
                    break;
                case CollectionKind.Recent:
                    var cutoff = DateTimeOffset.Now.AddDays(-30);
                    videos = videos.Where(v => v.DateAdded >= cutoff).OrderByDescending(v => v.DateAdded).ToArray();
                    break;
                case CollectionKind.InProgress:
                    if (!_progress.IsLoaded) await _progress.LoadFromDiskAsync();
                    videos = _settings.PrivateSession ? Array.Empty<MediaViewModel>() : _progress.GetAllProgress()
                        .Where(entry => !entry.Hidden)
                        .Select(entry => _libraryContext.Videos.FindVideoByLocation(entry.Location))
                        .OfType<MediaViewModel>().ToArray();
                    break;
                case CollectionKind.Bookmarked:
                    var locations = await Task.Run(_database.GetBookmarkedLocationsAsync);
                    videos = videos.Where(v => locations.Contains(v.Location)).ToArray();
                    break;
            }
        }
        catch (Exception)
        {
            if (revision != _revision) return;
            LoadFailed = true;
            videos = Array.Empty<MediaViewModel>();
        }

        if (revision != _revision) return;
        IsLoading = _libraryContext.IsLoadingVideos;
        IsEmpty = !IsLoading && !LoadFailed && videos.Count == 0;
        if (videos.Count < 5000)
        {
            // Only sync when the number of items is low enough
            // Sync on too many items can cause UI hang
            _videos.SyncItems(videos);
        }
        else
        {
            _videos.ReplaceAll(videos);
        }

        // Progressively update when it's still loading
        if (IsLoading)
        {
            _timer.Debounce(UpdateVideos, TimeSpan.FromSeconds(5));
        }
        else
        {
            _timer.Stop();
        }
    }

    /// <summary>Use numeric ordering so episode 10 follows episode 9 across different filename formats.</summary>
    public static MediaViewModel[] EpisodesFor(IEnumerable<MediaViewModel> videos, string? series) =>
        videos.Where(v => v.Episode is { } episode && string.Equals(episode.Series, series, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => v.Episode!.Season).ThenBy(v => v.Episode!.Number).ThenBy(v => v.Name).ToArray();

    [RelayCommand]
    private void Play(MediaViewModel media)
    {
        if (Videos.Count == 0) return;
        IReadOnlyList<MediaViewModel> queue = Videos;
        if (media.Episode is { } episode)
        {
            queue = CollectionIndex == (int)CollectionKind.Series ? Videos : EpisodesFor(_libraryContext.Videos.Videos, episode.Series);
            if (!queue.Contains(media)) return;
        }

        var origin = QueueOrigin.ForLibraryQueue(media);
        if (CollectionIndex == (int)CollectionKind.InProgress)
        {
            if (_settings.PrivateSession) return;
            var session = new QueueSession(media, queue, origin: origin);
            if (session.CurrentItem is { } item)
            {
                item.RequestedStart = _progress.GetPosition(media.Location);
                Messenger.Send(new Messages.SetQueueMessage(session, shouldPlay: true));
            }

            return;
        }

        Messenger.SendQueueAndPlay(media, queue, true, origin);
    }
}
