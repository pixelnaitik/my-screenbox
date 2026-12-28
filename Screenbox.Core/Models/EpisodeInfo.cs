using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Screenbox.Core.Models;

/// <summary>Series identity and numeric ordering inferred from a video filename.</summary>
public sealed partial record EpisodeInfo(string Series, int Season, int Number)
{
    public string DisplayName => $"{Series} · S{Season:D2}E{Number:D2}";

    [GeneratedRegex(@"(?:^|[\s._\-\[])(?:s(?:eason)?[\s._-]*(?<season>[0-9]{1,3})[\s._-]*e(?:pisode|p)?[\s._-]*|(?<season>[0-9]{1,2})x)(?<episode>[0-9]{1,3})(?![0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodePattern();

    [GeneratedRegex(@"[\s._]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"^(?:s|season)[\s._-]*[0-9]{1,3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolder();

    public static EpisodeInfo? Parse(string filename, string? path = null)
    {
        Match match = EpisodePattern().Match(filename);
        if (!match.Success) return null;

        string title = filename[..match.Index];
        if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrEmpty(path))
        {
            string? directory = Path.GetDirectoryName(path);
            if (SeasonFolder().IsMatch(Path.GetFileName(directory) ?? string.Empty))
            {
                directory = Path.GetDirectoryName(directory);
            }

            title = Path.GetFileName(directory) ?? string.Empty;
        }

        title = Separators().Replace(title, " ").Trim(' ', '-');
        if (title.Length == 0) return null;
        return new EpisodeInfo(title,
            int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture));
    }

    public bool SameSeries(EpisodeInfo? other) =>
        string.Equals(Series, other?.Series, StringComparison.OrdinalIgnoreCase);

    public bool Follows(EpisodeInfo previous) => SameSeries(previous) &&
        (Season == previous.Season && Number == previous.Number + 1 ||
         Season == previous.Season + 1 && Number == 1);
}
