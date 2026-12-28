using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Screenbox.Core.Services;

/// <summary>One release returned by SubDL for a particular filename and language.</summary>
public sealed record SubtitleMatch(string Release, double Score, Uri Download, bool AutoSelect);

/// <summary>Looks up release names and downloads bounded text subtitles without extracting archive paths.</summary>
public sealed class OnlineSubtitleService
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly Uri Api = new("https://api.subdl.com/");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = MaxBytes,
    };

    public async Task<IReadOnlyList<SubtitleMatch>> SearchAsync(string filename, string language, string key, CancellationToken token)
    {
        var body = new JsonObject
        {
            ["filenames"] = new JsonArray(JsonValue.Create(Path.GetFileName(filename))),
            ["languages"] = language,
            ["engine"] = "local",
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Api, "api/v2/files/search"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return ParseMatches(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }

    public static IReadOnlyList<SubtitleMatch> ParseMatches(string json)
    {
        var root = JsonNode.Parse(json);
        var file = root?["files"] is JsonArray { Count: > 0 } files ? files[0] : root;
        if (file?["subtitles"] is not JsonArray subtitles) return [];
        bool confident = file["match"]?["confidence"]?.ToString() == "high";
        var matches = new List<SubtitleMatch>();
        foreach (var sub in subtitles)
        {
            if (sub is null) continue;
            string? release = sub["release_name"]?.ToString() ?? sub["name"]?.ToString();
            string? link = sub["url"]?.ToString();
            if (sub["n_id"]?.ToString() is { Length: > 0 } id)
            {
                link = $"https://api.subdl.com/api/v2/subtitles/{Uri.EscapeDataString(id)}/download";
            }

            if (string.IsNullOrWhiteSpace(release) || string.IsNullOrWhiteSpace(link) ||
                !Uri.TryCreate(new Uri("https://dl.subdl.com/"), link, out Uri? uri) || !IsTrusted(uri)) continue;

            double.TryParse(sub["match_score"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double score);
            matches.Add(new SubtitleMatch(release, score, uri, confident && score >= 0.8));
        }

        return matches.OrderByDescending(m => m.Score).Take(12).ToArray();
    }

    private static bool IsTrusted(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host is "api.subdl.com" or "dl.subdl.com" or "subdl.com";

    public async Task<(byte[] Bytes, string Extension)> DownloadAsync(SubtitleMatch match, string key, CancellationToken token)
    {
        Uri uri = match.Download;
        for (int redirects = 0; redirects <= 3 && IsTrusted(uri); redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (uri.Host == Api.Host) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                uri = new Uri(uri, next);
                continue;
            }

            response.EnsureSuccessStatusCode();
            return ReadSubtitle(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        }

        throw new InvalidDataException();
    }

    public static (byte[] Bytes, string Extension) ReadSubtitle(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException();
        if (bytes.AsSpan().StartsWith("PK"u8))
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var candidates = archive.Entries.Where(entry =>
                Path.GetExtension(entry.Name).ToLowerInvariant() is ".srt" or ".vtt" or ".ass").Take(2).ToArray();
            // Avoid silently attaching the wrong episode from a season pack.
            if (candidates.Length != 1 || candidates[0].Length is 0 or > MaxBytes) throw new InvalidDataException();
            using var stream = candidates[0].Open();
            bytes = new byte[(int)candidates[0].Length];
            stream.ReadExactly(bytes);
        }

        string sample = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 8192)).TrimStart('\uFEFF', ' ', '\r', '\n');
        if (sample.StartsWith("WEBVTT", StringComparison.Ordinal)) return (bytes, ".vtt");
        if (sample.StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase)) return (bytes, ".ass");
        if (sample.Contains(" --> ", StringComparison.Ordinal) && !sample.StartsWith('<')) return (bytes, ".srt");
        throw new InvalidDataException();
    }
}
