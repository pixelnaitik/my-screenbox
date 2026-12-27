using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using Screenbox.Core.Enums;
using Screenbox.Core.Models;

namespace Screenbox.Core.Helpers;

internal static class VlcMediaExtensions
{
    public static async Task ParseAsync(this Media media, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        // Check if media is already parsed
        if (media.CheckParsed() && media.ParsedStatus is MediaParsedStatus.Done or MediaParsedStatus.Failed)
            return;

        await media.Parse(MediaParseOptions.ParseNetwork, (int)timeout.TotalMilliseconds, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // Media may not be parsed even after calling Parse()
        // This can happen if the media is being open at the same time.
        if (media.CheckParsed() && media.ParsedStatus != MediaParsedStatus.Skipped)
            return;

        // Wait for the ParsedStatus to change again.
        TaskCompletionSource<MediaParsedStatus> tsc = new();
        Task task = tsc.Task;

        media.ParsedChanged += MediaOnParsedChanged;
        try
        {
            if (await Task.WhenAny(tsc.Task, Task.Delay(timeout, cancellationToken)) != task && !task.IsCompleted)
            {
                tsc.SetCanceled();
            }
        }
        finally
        {
            media.ParsedChanged -= MediaOnParsedChanged;
        }

        return;

        void MediaOnParsedChanged(object? sender, MediaParsedChangedEventArgs e)
        {
            tsc.TrySetResult(e.ParsedStatus);
        }
    }

    public static async Task WaitForParsed(this Media media, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (media.CheckParsed()) return;
        TaskCompletionSource<bool> tcs = new();
        Task task = tcs.Task;

        media.ParsedChanged += OnMediaOnParsedChanged;
        try
        {
            if (await Task.WhenAny(tcs.Task, Task.Delay(timeout, cancellationToken)) != task && !task.IsCompleted)
            {
                tcs.SetCanceled();
            }
        }
        finally
        {
            media.ParsedChanged -= OnMediaOnParsedChanged;
        }

        return;

        void OnMediaOnParsedChanged(object? sender, MediaParsedChangedEventArgs args)
        {
            tcs.TrySetResult(args.ParsedStatus == MediaParsedStatus.Done);
        }
    }

    public static bool CheckParsed(this Media media) =>
        media.IsParsed || media.ParsedStatus != 0 || media.State == VLCState.Playing;

    /// <summary>
    /// Extracts a <see cref="MediaInfo"/> snapshot from a LibVLC <see cref="Media"/> instance.
    /// </summary>
    /// <param name="media">The LibVLC media instance to read metadata and track information from.</param>
    /// <returns>A <see cref="MediaInfo"/> populated with the parsed metadata and track properties.</returns>
    public static MediaInfo GetMediaInfo(this Media media)
    {
        MediaPlaybackType mediaType = MediaPlaybackType.Unknown;
        uint videoWidth = 0;
        uint videoHeight = 0;
        uint videoBitrate = 0;
        uint audioBitrate = 0;
        bool hasVideoTrack = false;
        List<VideoTrackDetails> videoTracks = [];
        List<AudioTrackDetails> audioTracks = [];
        List<SubtitleTrackDetails> subtitleTracks = [];

        foreach (var track in media.Tracks)
        {
            string codecName = string.Empty;
            try
            {
                codecName = media.CodecDescription(track.TrackType, track.Codec) ?? string.Empty;
            }
            catch (Exception)
            {
                // Codec description lookup may be unavailable for custom/unknown streams.
            }

            string fourCc = MediaTechnicalDetails.FormatFourCc(track.OriginalFourcc != 0 ? track.OriginalFourcc : track.Codec);
            string language = track.Language ?? string.Empty;
            string trackDescription = track.Description ?? string.Empty;

            switch (track.TrackType)
            {
                case TrackType.Video:
                    hasVideoTrack = true;
                    VideoTrack vt = track.Data.Video;
                    if (videoWidth == 0 && vt.Width > 0)
                    {
                        videoWidth = vt.Width;
                        videoHeight = vt.Height;
                    }

                    if (videoBitrate == 0 && track.Bitrate > 0)
                    {
                        videoBitrate = track.Bitrate;
                    }

                    videoTracks.Add(new VideoTrackDetails(
                        track.Id,
                        codecName,
                        fourCc,
                        track.Profile,
                        track.Level,
                        vt.Width,
                        vt.Height,
                        vt.SarNum,
                        vt.SarDen,
                        vt.FrameRateNum,
                        vt.FrameRateDen,
                        track.Bitrate,
                        FormatOrientation(vt.Orientation),
                        FormatProjection(vt.Projection),
                        language,
                        trackDescription));
                    break;

                case TrackType.Audio:
                    AudioTrack at = track.Data.Audio;
                    if (audioBitrate == 0 && track.Bitrate > 0)
                    {
                        audioBitrate = track.Bitrate;
                    }

                    audioTracks.Add(new AudioTrackDetails(
                        track.Id,
                        codecName,
                        fourCc,
                        track.Profile,
                        track.Level,
                        at.Channels,
                        at.Rate,
                        track.Bitrate,
                        language,
                        trackDescription));
                    break;

                case TrackType.Text:
                    SubtitleTrack st = track.Data.Subtitle;
                    subtitleTracks.Add(new SubtitleTrackDetails(
                        track.Id,
                        codecName,
                        fourCc,
                        st.Encoding ?? string.Empty,
                        language,
                        trackDescription));
                    break;
            }
        }

        if (hasVideoTrack)
        {
            mediaType = MediaPlaybackType.Video;
        }
        else if (media.ParsedStatus == MediaParsedStatus.Done || media.State == VLCState.Playing || media.Tracks.Length > 0)
        {
            mediaType = MediaPlaybackType.Music;
        }

        TimeSpan duration = media.Duration > 0
            ? TimeSpan.FromMilliseconds(media.Duration)
            : TimeSpan.Zero;
        string title = NormalizeTitle(media.Meta(MetadataType.Title), media.Mrl);
        string artist = media.Meta(MetadataType.Artist) ?? string.Empty;
        string album = media.Meta(MetadataType.Album) ?? string.Empty;
        string albumArtist = media.Meta(MetadataType.AlbumArtist) ?? string.Empty;
        string genre = media.Meta(MetadataType.Genre) ?? string.Empty;
        string rawDate = media.Meta(MetadataType.Date) ?? string.Empty;
        uint trackNumber = ParseTrackNumber(media.Meta(MetadataType.TrackNumber));
        uint trackTotal = ParseTrackNumber(media.Meta(MetadataType.TrackTotal));
        uint discNumber = ParseTrackNumber(media.Meta(MetadataType.DiscNumber));
        uint discTotal = ParseTrackNumber(media.Meta(MetadataType.DiscTotal));
        uint year = ParseYear(rawDate);
        string description = media.Meta(MetadataType.Description) ?? string.Empty;
        string showName = media.Meta(MetadataType.ShowName) ?? string.Empty;
        string season = media.Meta(MetadataType.Season) ?? string.Empty;
        string episode = media.Meta(MetadataType.Episode) ?? string.Empty;
        string rating = media.Meta(MetadataType.Rating) ?? string.Empty;
        string copyright = media.Meta(MetadataType.Copyright) ?? string.Empty;
        string languageMeta = media.Meta(MetadataType.Language) ?? string.Empty;
        string publisher = media.Meta(MetadataType.Publisher) ?? string.Empty;
        string encodedBy = media.Meta(MetadataType.EncodedBy) ?? string.Empty;
        string setting = media.Meta(MetadataType.Setting) ?? string.Empty;
        string director = media.Meta(MetadataType.Director) ?? string.Empty;
        string actors = media.Meta(MetadataType.Actors) ?? string.Empty;
        string? artworkUrl = media.Meta(MetadataType.ArtworkURL);

        Uri? artworkUri = null;
        if (artworkUrl is not null &&
            Uri.TryCreate(artworkUrl, UriKind.Absolute, out Uri? parsedArtworkUri) &&
            !parsedArtworkUri.IsFile)
        {
            artworkUri = parsedArtworkUri;
        }

        MusicInfo musicInfo = new()
        {
            Title = title,
            Artist = artist,
            Album = album,
            AlbumArtist = albumArtist,
            Genre = genre,
            TrackNumber = trackNumber,
            Year = year,
            Duration = duration,
            Bitrate = audioBitrate
        };

        VideoInfo videoInfo = new()
        {
            Title = title,
            Subtitle = description,
            Year = year,
            Duration = duration,
            Width = videoWidth,
            Height = videoHeight,
            Bitrate = videoBitrate,
            ShowName = showName,
            Season = season,
            Episode = episode
        };

        MediaTechnicalDetails technicalDetails = new()
        {
            ContainerFormat = InferContainerFormat(media.Mrl),
            Description = description,
            Date = rawDate,
            Rating = rating,
            Copyright = copyright,
            Language = languageMeta,
            Publisher = publisher,
            EncodedBy = encodedBy,
            Setting = setting,
            Director = director,
            Actors = actors,
            TrackTotal = trackTotal,
            DiscNumber = discNumber,
            DiscTotal = discTotal,
            HasEmbeddedArtwork = !string.IsNullOrEmpty(artworkUrl),
            VideoTracks = videoTracks,
            AudioTracks = audioTracks,
            SubtitleTracks = subtitleTracks,
        };

        return new MediaInfo(mediaType, musicInfo, videoInfo)
        {
            ArtworkUri = artworkUri,
            TechnicalDetails = technicalDetails,
        };
    }

    public static PlaybackStatsSnapshot? GetPlaybackStats(this MediaPlayer player)
    {
        Media? media = player.Media;
        if (media is null)
        {
            return null;
        }

        MediaStats stats = media.Statistics;
        int activeVideoId = player.VideoTrack;
        int activeAudioId = player.AudioTrack;

        string videoCodec = string.Empty;
        string videoFourCc = string.Empty;
        uint videoWidth = 0;
        uint videoHeight = 0;
        double videoFps = 0;
        string audioCodec = string.Empty;
        string audioFourCc = string.Empty;
        uint audioChannels = 0;
        uint audioSampleRate = 0;
        uint audioBitrate = 0;

        foreach (var track in media.Tracks)
        {
            if (track.TrackType == TrackType.Video && (track.Id == activeVideoId || (activeVideoId < 0 && videoWidth == 0)))
            {
                try
                {
                    videoCodec = media.CodecDescription(track.TrackType, track.Codec) ?? string.Empty;
                }
                catch (Exception)
                {
                    // Ignore codec description errors.
                }

                videoFourCc = MediaTechnicalDetails.FormatFourCc(track.OriginalFourcc != 0 ? track.OriginalFourcc : track.Codec);
                videoWidth = track.Data.Video.Width;
                videoHeight = track.Data.Video.Height;
                if (track.Data.Video.FrameRateNum > 0 && track.Data.Video.FrameRateDen > 0)
                {
                    videoFps = track.Data.Video.FrameRateNum / (double)track.Data.Video.FrameRateDen;
                }
            }
            else if (track.TrackType == TrackType.Audio && (track.Id == activeAudioId || (activeAudioId < 0 && audioSampleRate == 0)))
            {
                try
                {
                    audioCodec = media.CodecDescription(track.TrackType, track.Codec) ?? string.Empty;
                }
                catch (Exception)
                {
                    // Ignore codec description errors.
                }

                audioFourCc = MediaTechnicalDetails.FormatFourCc(track.OriginalFourcc != 0 ? track.OriginalFourcc : track.Codec);
                audioChannels = track.Data.Audio.Channels;
                audioSampleRate = track.Data.Audio.Rate;
                audioBitrate = track.Bitrate;
            }
        }

        return new PlaybackStatsSnapshot(
            stats.ReadBytes,
            stats.InputBitrate,
            stats.DemuxReadBytes,
            stats.DemuxBitrate,
            stats.DemuxCorrupted,
            stats.DemuxDiscontinuity,
            stats.DecodedVideo,
            stats.DisplayedPictures,
            stats.LostPictures,
            stats.DecodedAudio,
            stats.PlayedAudioBuffers,
            stats.LostAudioBuffers,
            stats.SentPackets,
            stats.SentBytes,
            stats.SendBitrate,
            videoCodec,
            videoFourCc,
            videoWidth,
            videoHeight,
            videoFps,
            audioCodec,
            audioFourCc,
            audioChannels,
            audioSampleRate,
            audioBitrate,
            InferContainerFormat(media.Mrl));
    }

    private static string InferContainerFormat(string? mrl)
    {
        if (string.IsNullOrEmpty(mrl))
        {
            return string.Empty;
        }

        string candidate = mrl;
        if (Uri.TryCreate(mrl, UriKind.Absolute, out Uri? uri))
        {
            if (uri.Scheme.Equals("winrt", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            candidate = uri.AbsolutePath;
        }

        string ext = Path.GetExtension(candidate);
        return string.IsNullOrEmpty(ext) ? string.Empty : ext.TrimStart('.').ToUpperInvariant();
    }

    private static string FormatOrientation(VideoOrientation orientation) => orientation switch
    {
        VideoOrientation.TopLeft => string.Empty,
        VideoOrientation.TopRight => "Top-Right (Mirrored)",
        VideoOrientation.BottomLeft => "Bottom-Left (Flipped)",
        VideoOrientation.BottomRight => "Bottom-Right (180°)",
        VideoOrientation.LeftTop => "Left-Top (Transposed)",
        VideoOrientation.LeftBottom => "Left-Bottom (270°)",
        VideoOrientation.RightTop => "Right-Top (90°)",
        VideoOrientation.RightBottom => "Right-Bottom (Anti-transposed)",
        _ => orientation.ToString(),
    };

    private static string FormatProjection(VideoProjection projection) => projection switch
    {
        VideoProjection.Rectangular => string.Empty,
        VideoProjection.Equirectangular => "360° Equirectangular",
        VideoProjection.CubemapLayoutStandard => "360° Cubemap",
        _ => projection.ToString(),
    };

    private static string NormalizeTitle(string? rawTitle, string? mrl)
    {
        if (string.IsNullOrWhiteSpace(rawTitle) || Guid.TryParse(rawTitle, out _))
        {
            return string.Empty;
        }

        if (!string.IsNullOrEmpty(mrl) &&
            Uri.TryCreate(mrl, UriKind.Absolute, out Uri? uri) &&
            uri.Segments.Length > 0)
        {
            string defaultSegmentName = Uri.UnescapeDataString(uri.Segments[^1]);
            if (string.Equals(rawTitle, defaultSegmentName, StringComparison.Ordinal))
            {
                return string.Empty;
            }
        }

        return rawTitle;
    }

    private static uint ParseTrackNumber(string? rawTrackNumber)
    {
        if (string.IsNullOrWhiteSpace(rawTrackNumber))
        {
            return 0;
        }

        ReadOnlySpan<char> span = rawTrackNumber.AsSpan().Trim();
        int slashIndex = span.IndexOf('/');
        if (slashIndex >= 0)
        {
            span = span[..slashIndex].Trim();
        }

        return uint.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint trackNumber)
            ? trackNumber
            : 0;
    }

    private static uint ParseYear(string? rawDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate))
        {
            return 0;
        }

        ReadOnlySpan<char> span = rawDate.AsSpan().Trim();
        if (uint.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint year))
        {
            return year;
        }

        if (span.Length >= 4 &&
            uint.TryParse(span[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint prefixYear))
        {
            return prefixYear;
        }

        if (DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset dto))
        {
            return (uint)dto.Year;
        }

        return 0;
    }
}
