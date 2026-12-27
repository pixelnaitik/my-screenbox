using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Screenbox.Core.Contexts;
using Screenbox.Core.Enums;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Windows.Storage;

namespace Screenbox.Core.ViewModels;

public sealed partial class PropertyViewModel : ObservableObject
{
    public IReadOnlyList<MediaMetadata> MediaProperties { get; private set; } = Array.Empty<MediaMetadata>();

    public IReadOnlyList<MediaMetadata> VideoProperties { get; private set; } = Array.Empty<MediaMetadata>();

    public IReadOnlyList<MediaMetadata> AudioProperties { get; private set; } = Array.Empty<MediaMetadata>();

    public IReadOnlyList<MediaMetadata> SubtitleProperties { get; private set; } = Array.Empty<MediaMetadata>();

    public IReadOnlyList<TrackPropertyGroup> VideoTrackGroups { get; private set; } = Array.Empty<TrackPropertyGroup>();

    public IReadOnlyList<TrackPropertyGroup> AudioTrackGroups { get; private set; } = Array.Empty<TrackPropertyGroup>();

    public IReadOnlyList<TrackPropertyGroup> SubtitleTrackGroups { get; private set; } = Array.Empty<TrackPropertyGroup>();

    public IReadOnlyList<MediaMetadata> FileProperties { get; private set; } = Array.Empty<MediaMetadata>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFileLocationCommand))]
    public partial bool CanNavigateToFile { get; set; }

    private readonly IFilesService _filesService;
    private readonly ISourceMetadataService _sourceMetadataService;
    private readonly IPlaybackMetadataService _playbackMetadataService;
    private readonly PlayerContext _playerContext;
    private readonly IPlayerService _playerService;
    private readonly IPlayQueueBufferManager _bufferManager;
    private StorageFile? _mediaFile;
    private Uri? _mediaUri;
    private string? _mediaFilePath;

    public PropertyViewModel(
        IFilesService filesService,
        ISourceMetadataService sourceMetadataService,
        IPlaybackMetadataService playbackMetadataService,
        PlayerContext playerContext,
        IPlayerService playerService,
        IPlayQueueBufferManager bufferManager)
    {
        _filesService = filesService;
        _sourceMetadataService = sourceMetadataService;
        _playbackMetadataService = playbackMetadataService;
        _playerContext = playerContext;
        _playerService = playerService;
        _bufferManager = bufferManager;
    }

    /// <summary>
    /// Loads media metadata on demand for the specified <paramref name="media"/> item
    /// and refreshes the property collections.
    /// </summary>
    /// <param name="media">The media view model whose properties are being inspected.</param>
    public async Task LoadPropertiesAsync(MediaViewModel media)
    {
        if (!media.DetailsLoaded)
        {
            await media.LoadDetailsAsync(_sourceMetadataService);
        }

        int chapterCount = 0;
        if (_bufferManager.TryGetPlaybackItem(media, out IPlaybackItem? bufferedItem))
        {
            await media.LoadDetailsAsync(_playbackMetadataService, bufferedItem);
            chapterCount = bufferedItem.Chapters.Count;
        }
        else if (_playerContext.MediaPlayer is { } mediaPlayer)
        {
            if (mediaPlayer.PlaybackItem is { } activeItem && ReferenceEquals(activeItem.Source, media.Source))
            {
                await media.LoadDetailsAsync(_playbackMetadataService, activeItem);
                chapterCount = activeItem.Chapters.Count;
            }
            else
            {
                try
                {
                    using IPlaybackItem tempItem = _playerService.CreatePlaybackItem(
                        mediaPlayer,
                        media.Source,
                        media.Options.Count > 0 ? media.Options.ToArray() : Array.Empty<string>());
                    await media.LoadDetailsAsync(_playbackMetadataService, tempItem);
                    chapterCount = tempItem.Chapters.Count;
                }
                catch (Exception)
                {
                    // Ignore playback item creation failures during property inspection
                }
            }
        }

        StorageFile? resolvedFile = media.Source is IFileMediaSource fileSource
            ? await _filesService.ResolveFileAsync(fileSource)
            : null;

        UpdateProperties(media, resolvedFile, chapterCount);
    }

    /// <summary>
    /// Populates the property collections with metadata keys and values from the given <paramref name="media"/> item.
    /// </summary>
    public void UpdateProperties(MediaViewModel media) => UpdateProperties(media, resolvedFile: null, chapterCount: 0);

    private void UpdateProperties(MediaViewModel media, StorageFile? resolvedFile, int chapterCount)
    {
        List<MediaMetadata> mediaEntries = [];
        List<MediaMetadata> videoEntries = [];
        List<MediaMetadata> audioEntries = [];
        List<MediaMetadata> subtitleEntries = [];
        List<TrackPropertyGroup> videoGroups = [];
        List<TrackPropertyGroup> audioGroups = [];
        List<TrackPropertyGroup> subtitleGroups = [];
        List<MediaMetadata> fileEntries = [];

        MediaTechnicalDetails? details = media.MediaInfo.TechnicalDetails;
        TimeSpan duration = media.MediaType == MediaPlaybackType.Video
            ? media.MediaInfo.VideoProperties.Duration
            : media.MediaInfo.MusicProperties.Duration;
        if (duration <= TimeSpan.Zero)
        {
            duration = media.Duration;
        }

        switch (media.MediaType)
        {
            case MediaPlaybackType.Video:
                AddIfNotEmpty(mediaEntries, MediaProperty.Title, string.IsNullOrEmpty(media.MediaInfo.VideoProperties.Title)
                    ? media.Name
                    : media.MediaInfo.VideoProperties.Title);
                AddIfNotEmpty(mediaEntries, MediaProperty.Subtitle, media.MediaInfo.VideoProperties.Subtitle);
                AddIfNotEmpty(mediaEntries, MediaProperty.ShowName, media.MediaInfo.VideoProperties.ShowName);
                AddIfNotEmpty(mediaEntries, MediaProperty.Season, media.MediaInfo.VideoProperties.Season);
                AddIfNotEmpty(mediaEntries, MediaProperty.Episode, media.MediaInfo.VideoProperties.Episode);
                AddIfNotEmpty(mediaEntries, MediaProperty.Year, media.MediaInfo.VideoProperties.Year > 0
                    ? media.MediaInfo.VideoProperties.Year.ToString(CultureInfo.CurrentCulture)
                    : string.Empty);
                AddIfNotEmpty(mediaEntries, MediaProperty.Producers, media.MediaInfo.VideoProperties.Producers);
                AddIfNotEmpty(mediaEntries, MediaProperty.Writers, media.MediaInfo.VideoProperties.Writers);
                AddIfNotEmpty(mediaEntries, MediaProperty.Director, details?.Director);
                AddIfNotEmpty(mediaEntries, MediaProperty.Actors, details?.Actors);
                if (duration > TimeSpan.Zero)
                {
                    mediaEntries.Add(new MediaMetadata(MediaProperty.Length, Humanizer.ToDuration(duration)));
                }
                break;

            case MediaPlaybackType.Music:
                AddIfNotEmpty(mediaEntries, MediaProperty.Title, string.IsNullOrEmpty(media.MediaInfo.MusicProperties.Title)
                    ? media.Name
                    : media.MediaInfo.MusicProperties.Title);
                AddIfNotEmpty(mediaEntries, MediaProperty.ContributingArtists, media.MediaInfo.MusicProperties.Artist);
                AddIfNotEmpty(mediaEntries, MediaProperty.Album, media.MediaInfo.MusicProperties.Album);
                AddIfNotEmpty(mediaEntries, MediaProperty.AlbumArtist, media.MediaInfo.MusicProperties.AlbumArtist);
                AddIfNotEmpty(mediaEntries, MediaProperty.Composers, media.MediaInfo.MusicProperties.Composers);
                AddIfNotEmpty(mediaEntries, MediaProperty.Genre, media.MediaInfo.MusicProperties.Genre);
                if (media.MediaInfo.MusicProperties.TrackNumber > 0)
                {
                    string trackText = details is { TrackTotal: > 0 }
                        ? $"{media.MediaInfo.MusicProperties.TrackNumber} / {details.TrackTotal}"
                        : media.MediaInfo.MusicProperties.TrackNumber.ToString(CultureInfo.CurrentCulture);
                    mediaEntries.Add(new MediaMetadata(MediaProperty.Track, trackText));
                }
                if (details is { DiscNumber: > 0 })
                {
                    string discText = details.DiscTotal > 0
                        ? $"{details.DiscNumber} / {details.DiscTotal}"
                        : details.DiscNumber.ToString(CultureInfo.CurrentCulture);
                    mediaEntries.Add(new MediaMetadata(MediaProperty.Disc, discText));
                }
                AddIfNotEmpty(mediaEntries, MediaProperty.Year, media.MediaInfo.MusicProperties.Year > 0
                    ? media.MediaInfo.MusicProperties.Year.ToString(CultureInfo.CurrentCulture)
                    : string.Empty);
                if (duration > TimeSpan.Zero)
                {
                    mediaEntries.Add(new MediaMetadata(MediaProperty.Length, Humanizer.ToDuration(duration)));
                }
                break;
        }

        // Extra container metadata available from LibVLC
        if (details is not null)
        {
            if (media.MediaType == MediaPlaybackType.Video)
            {
                AddIfNotEmpty(mediaEntries, MediaProperty.Genre, media.MediaInfo.MusicProperties.Genre);
            }

            if (!string.Equals(details.Description, media.MediaInfo.VideoProperties.Subtitle, StringComparison.Ordinal))
            {
                AddIfNotEmpty(mediaEntries, MediaProperty.Description, details.Description);
            }

            if (!string.IsNullOrEmpty(details.Date) && details.Date.Length > 4)
            {
                AddIfNotEmpty(mediaEntries, MediaProperty.Date, details.Date);
            }

            AddIfNotEmpty(mediaEntries, MediaProperty.Language, details.Language);
            AddIfNotEmpty(mediaEntries, MediaProperty.Rating, details.Rating);
            AddIfNotEmpty(mediaEntries, MediaProperty.Copyright, details.Copyright);
            AddIfNotEmpty(mediaEntries, MediaProperty.Publisher, details.Publisher);
            AddIfNotEmpty(mediaEntries, MediaProperty.EncodedBy, details.EncodedBy);
            AddIfNotEmpty(mediaEntries, MediaProperty.EncoderSettings, details.Setting);
            AddIfNotEmpty(mediaEntries, MediaProperty.ContainerFormat, details.ContainerFormat);

            if (details.HasEmbeddedArtwork)
            {
                mediaEntries.Add(new MediaMetadata(MediaProperty.EmbeddedArtwork, "Yes"));
            }
        }

        if (chapterCount > 0)
        {
            mediaEntries.Add(new MediaMetadata(MediaProperty.Chapters, chapterCount.ToString(CultureInfo.CurrentCulture)));
        }

        if (media.MediaInfo.Size > 0 && duration > TimeSpan.Zero)
        {
            double overallBps = (media.MediaInfo.Size * 8.0) / duration.TotalSeconds;
            if (overallBps is > 0 and < uint.MaxValue)
            {
                AddIfNotEmpty(mediaEntries, MediaProperty.OverallBitRate, MediaTechnicalDetails.FormatBitrate((uint)overallBps));
            }
        }

        // Video tracks
        if (details is { VideoTracks.Count: > 0 })
        {
            for (int i = 0; i < details.VideoTracks.Count; i++)
            {
                VideoTrackDetails vt = details.VideoTracks[i];
                List<MediaMetadata> entries = BuildVideoTrackProperties(vt);
                if (entries.Count == 0)
                {
                    continue;
                }

                string subtitle = BuildTrackHeaderSubtitle(vt.Codec, vt.Language, vt.Description);
                videoGroups.Add(new TrackPropertyGroup(i + 1, subtitle, entries));
                if (i == 0)
                {
                    videoEntries.AddRange(entries);
                }
            }
        }
        else if (media.MediaType == MediaPlaybackType.Video)
        {
            if (media.MediaInfo.VideoProperties.Width > 0 && media.MediaInfo.VideoProperties.Height > 0)
            {
                videoEntries.Add(new MediaMetadata(MediaProperty.Resolution, $"{media.MediaInfo.VideoProperties.Width}×{media.MediaInfo.VideoProperties.Height}"));
            }

            AddIfNotEmpty(videoEntries, MediaProperty.BitRate, MediaTechnicalDetails.FormatBitrate(media.MediaInfo.VideoProperties.Bitrate));
            if (videoEntries.Count > 0)
            {
                videoGroups.Add(new TrackPropertyGroup(1, string.Empty, videoEntries));
            }
        }

        // Audio tracks
        if (details is { AudioTracks.Count: > 0 })
        {
            for (int i = 0; i < details.AudioTracks.Count; i++)
            {
                AudioTrackDetails at = details.AudioTracks[i];
                List<MediaMetadata> entries = BuildAudioTrackProperties(at);
                if (entries.Count == 0)
                {
                    continue;
                }

                string subtitle = BuildTrackHeaderSubtitle(at.Codec, at.Language, at.Description);
                audioGroups.Add(new TrackPropertyGroup(i + 1, subtitle, entries));
                if (i == 0)
                {
                    audioEntries.AddRange(entries);
                }
            }
        }
        else
        {
            AddIfNotEmpty(audioEntries, MediaProperty.BitRate, MediaTechnicalDetails.FormatBitrate(media.MediaInfo.MusicProperties.Bitrate));
            if (audioEntries.Count > 0)
            {
                audioGroups.Add(new TrackPropertyGroup(1, string.Empty, audioEntries));
            }
        }

        // Subtitle tracks
        if (details is { SubtitleTracks.Count: > 0 })
        {
            for (int i = 0; i < details.SubtitleTracks.Count; i++)
            {
                SubtitleTrackDetails st = details.SubtitleTracks[i];
                List<MediaMetadata> entries = BuildSubtitleTrackProperties(st);
                if (entries.Count == 0)
                {
                    continue;
                }

                string subtitle = BuildTrackHeaderSubtitle(st.Codec, st.Language, st.Description);
                subtitleGroups.Add(new TrackPropertyGroup(i + 1, subtitle, entries));
                if (i == 0)
                {
                    subtitleEntries.AddRange(entries);
                }
            }
        }

        // File properties
        switch (media.Source)
        {
            case IFileMediaSource fileSource:
                _mediaFile = resolvedFile ?? (fileSource.TryGetStorageFile(out StorageFile? cachedFile) ? cachedFile : null);
                _mediaFilePath = fileSource.Path;
                _mediaUri = null;
                CanNavigateToFile = true;

                string fileName = _mediaFile?.Name ?? (!string.IsNullOrEmpty(fileSource.Path) ? Path.GetFileName(fileSource.Path) : string.Empty);
                AddIfNotEmpty(fileEntries, MediaProperty.FileName, fileName);
                AddIfNotEmpty(fileEntries, MediaProperty.FileType, fileSource.FileType);
                if (_mediaFile != null)
                {
                    AddIfNotEmpty(fileEntries, MediaProperty.ContentType, _mediaFile.ContentType);
                }
                if (media.MediaInfo.Size > 0)
                {
                    fileEntries.Add(new MediaMetadata(MediaProperty.Size, BytesToHumanReadable((long)media.MediaInfo.Size)));
                }
                if (_mediaFile != null && _mediaFile.DateCreated != default)
                {
                    fileEntries.Add(new MediaMetadata(MediaProperty.Created, _mediaFile.DateCreated.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)));
                }
                if (media.MediaInfo.DateModified != default)
                {
                    fileEntries.Add(new MediaMetadata(MediaProperty.LastModified, media.MediaInfo.DateModified.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)));
                }
                break;

            case IUriMediaSource uriSource:
                _mediaFile = null;
                _mediaFilePath = null;
                _mediaUri = uriSource.Uri;
                CanNavigateToFile = uriSource.Uri.IsFile;
                break;
        }

        MediaProperties = mediaEntries;
        VideoProperties = videoEntries;
        AudioProperties = audioEntries;
        SubtitleProperties = subtitleEntries;
        VideoTrackGroups = videoGroups;
        AudioTrackGroups = audioGroups;
        SubtitleTrackGroups = subtitleGroups;
        FileProperties = fileEntries;
    }

    private static List<MediaMetadata> BuildVideoTrackProperties(VideoTrackDetails vt)
    {
        List<MediaMetadata> entries = [];
        AddIfNotEmpty(entries, MediaProperty.TrackTitle, vt.Description);
        AddIfNotEmpty(entries, MediaProperty.Language, vt.Language);
        AddIfNotEmpty(entries, MediaProperty.Codec, vt.Codec);
        AddIfNotEmpty(entries, MediaProperty.FourCc, vt.FourCc);
        if (vt.Profile > 0) entries.Add(new MediaMetadata(MediaProperty.Profile, vt.Profile.ToString(CultureInfo.CurrentCulture)));
        if (vt.Level > 0) entries.Add(new MediaMetadata(MediaProperty.Level, vt.Level.ToString(CultureInfo.CurrentCulture)));
        if (vt.Width > 0 && vt.Height > 0)
        {
            entries.Add(new MediaMetadata(MediaProperty.Resolution, $"{vt.Width}×{vt.Height}"));
        }

        AddIfNotEmpty(entries, MediaProperty.AspectRatio, MediaTechnicalDetails.FormatRatio(vt.SarNum, vt.SarDen));
        AddIfNotEmpty(entries, MediaProperty.FrameRate, MediaTechnicalDetails.FormatFrameRate(vt.FrameRateNum, vt.FrameRateDen));
        AddIfNotEmpty(entries, MediaProperty.BitRate, MediaTechnicalDetails.FormatBitrate(vt.Bitrate));
        AddIfNotEmpty(entries, MediaProperty.Orientation, vt.Orientation);
        AddIfNotEmpty(entries, MediaProperty.Projection, vt.Projection);
        if (vt.Id >= 0) entries.Add(new MediaMetadata(MediaProperty.TrackId, vt.Id.ToString(CultureInfo.CurrentCulture)));
        return entries;
    }

    private static List<MediaMetadata> BuildAudioTrackProperties(AudioTrackDetails at)
    {
        List<MediaMetadata> entries = [];
        AddIfNotEmpty(entries, MediaProperty.TrackTitle, at.Description);
        AddIfNotEmpty(entries, MediaProperty.Language, at.Language);
        AddIfNotEmpty(entries, MediaProperty.Codec, at.Codec);
        AddIfNotEmpty(entries, MediaProperty.FourCc, at.FourCc);
        if (at.Profile > 0) entries.Add(new MediaMetadata(MediaProperty.Profile, at.Profile.ToString(CultureInfo.CurrentCulture)));
        if (at.Level > 0) entries.Add(new MediaMetadata(MediaProperty.Level, at.Level.ToString(CultureInfo.CurrentCulture)));
        AddIfNotEmpty(entries, MediaProperty.Channels, MediaTechnicalDetails.FormatChannelLayout(at.Channels));
        if (at.SampleRate > 0)
        {
            entries.Add(new MediaMetadata(MediaProperty.SampleRate, $"{at.SampleRate.ToString("N0", CultureInfo.CurrentCulture)} Hz"));
        }

        AddIfNotEmpty(entries, MediaProperty.BitRate, MediaTechnicalDetails.FormatBitrate(at.Bitrate));
        if (at.Id >= 0) entries.Add(new MediaMetadata(MediaProperty.TrackId, at.Id.ToString(CultureInfo.CurrentCulture)));
        return entries;
    }

    private static List<MediaMetadata> BuildSubtitleTrackProperties(SubtitleTrackDetails st)
    {
        List<MediaMetadata> entries = [];
        AddIfNotEmpty(entries, MediaProperty.TrackTitle, st.Description);
        AddIfNotEmpty(entries, MediaProperty.Language, st.Language);
        AddIfNotEmpty(entries, MediaProperty.Codec, st.Codec);
        AddIfNotEmpty(entries, MediaProperty.FourCc, st.FourCc);
        AddIfNotEmpty(entries, MediaProperty.Encoding, st.Encoding);
        if (st.Id >= 0) entries.Add(new MediaMetadata(MediaProperty.TrackId, st.Id.ToString(CultureInfo.CurrentCulture)));
        return entries;
    }

    private static string BuildTrackHeaderSubtitle(string codec, string language, string description)
    {
        List<string> parts = [];
        if (!string.IsNullOrWhiteSpace(description)) parts.Add(description.Trim());
        if (!string.IsNullOrWhiteSpace(language)) parts.Add(language.Trim());
        if (!string.IsNullOrWhiteSpace(codec)) parts.Add(codec.Trim());
        return string.Join(" • ", parts);
    }

    private static void AddIfNotEmpty(List<MediaMetadata> list, MediaProperty key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            list.Add(new MediaMetadata(key, value.Trim()));
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateToFile))]
    private void OpenFileLocation()
    {
        if (_mediaFile != null)
            _filesService.OpenFileLocationAsync(_mediaFile);
        else if (!string.IsNullOrEmpty(_mediaFilePath))
            _filesService.OpenFileLocationAsync(_mediaFilePath);
        else if (_mediaUri != null)
            _filesService.OpenFileLocationAsync(_mediaUri.OriginalString);
    }

    // https://stackoverflow.com/a/11124118
    private static string BytesToHumanReadable(long byteCount)
    {
        long absCount = byteCount < 0 ? -byteCount : byteCount;
        string suffix;
        double readable;
        if (absCount >= 0x1000000000000000)
        {
            suffix = "EB";
            readable = byteCount >> 50;
        }
        else if (absCount >= 0x4000000000000)
        {
            suffix = "PB";
            readable = byteCount >> 40;
        }
        else if (absCount >= 0x10000000000)
        {
            suffix = "TB";
            readable = byteCount >> 30;
        }
        else if (absCount >= 0x40000000)
        {
            suffix = "GB";
            readable = byteCount >> 20;
        }
        else if (absCount >= 0x100000)
        {
            suffix = "MB";
            readable = byteCount >> 10;
        }
        else if (absCount >= 0x400)
        {
            suffix = "KB";
            readable = byteCount;
        }
        else
        {
            return byteCount.ToString("0 B");
        }

        readable /= 1024;
        return readable.ToString("0.## ") + suffix;
    }
}
