namespace Screenbox.Core.Models;

/// <summary>
/// Engine-agnostic live playback diagnostics snapshot for the Stats for Nerds overlay.
/// </summary>
public sealed record PlaybackStatsSnapshot(
    int ReadBytes,
    float InputBitrate,
    int DemuxReadBytes,
    float DemuxBitrate,
    int DemuxCorrupted,
    int DemuxDiscontinuity,
    int DecodedVideo,
    int DisplayedPictures,
    int LostPictures,
    int DecodedAudio,
    int PlayedAudioBuffers,
    int LostAudioBuffers,
    int SentPackets,
    int SentBytes,
    float SendBitrate,
    string VideoCodec,
    string VideoFourCc,
    uint VideoWidth,
    uint VideoHeight,
    double VideoFps,
    string AudioCodec,
    string AudioFourCc,
    uint AudioChannels,
    uint AudioSampleRate,
    uint AudioBitrate,
    string ContainerFormat);
