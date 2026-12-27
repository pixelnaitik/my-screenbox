using System.Globalization;
using System.Linq;
using Screenbox.Core.Helpers;

namespace Screenbox.Core.Tests.Helpers;

public class PlaybackSpeedHelperTests
{
    [Test]
    public async Task DefaultPresets_MatchesExpectedAscendingValuesAndIncludesOneX()
    {
        double[] expected = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0, 2.25, 2.5, 3.0];

        await Assert.That(PlaybackSpeedHelper.DefaultPresets.SequenceEqual(expected)).IsTrue();
        await Assert.That(PlaybackSpeedHelper.MatchesPreset(1.0, PlaybackSpeedHelper.DefaultPresets)).IsTrue();
        await Assert.That(PlaybackSpeedHelper.MatchesPreset(2.25, PlaybackSpeedHelper.DefaultPresets)).IsTrue();
        await Assert.That(PlaybackSpeedHelper.MatchesPreset(2.5, PlaybackSpeedHelper.DefaultPresets)).IsTrue();
        await Assert.That(PlaybackSpeedHelper.MatchesPreset(3.0, PlaybackSpeedHelper.DefaultPresets)).IsTrue();
    }

    [Test]
    public async Task Normalize_ClampsRoundsAndHandlesNonFinite()
    {
        await Assert.That(PlaybackSpeedHelper.Normalize(0.05)).IsEqualTo(0.25);
        await Assert.That(PlaybackSpeedHelper.Normalize(5.5)).IsEqualTo(4.0);
        await Assert.That(PlaybackSpeedHelper.Normalize(2.354)).IsEqualTo(2.35);
        await Assert.That(PlaybackSpeedHelper.Normalize(3.75)).IsEqualTo(3.75);
        await Assert.That(PlaybackSpeedHelper.Normalize(double.NaN)).IsEqualTo(1.0);
        await Assert.That(PlaybackSpeedHelper.Normalize(double.PositiveInfinity)).IsEqualTo(1.0);
        await Assert.That(PlaybackSpeedHelper.Normalize(double.NegativeInfinity)).IsEqualTo(1.0);
    }

    [Test]
    public async Task SanitizePresets_RemovesDuplicatesInvalidValuesAndPreservesDefaultAndOrder()
    {
        double[] raw = [2.5, 0.1, 1.5, 2.5, 4.5, double.NaN, 1.256, 1.26];
        var sanitized = PlaybackSpeedHelper.SanitizePresets(raw);

        double[] expected = [1.0, 2.5, 1.5, 1.26];
        await Assert.That(sanitized.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task SerializeAndParsePresets_RoundTripsCustomOrder()
    {
        double[] custom = [3.0, 1.0, 2.35, 0.5, 3.75];
        string serialized = PlaybackSpeedHelper.SerializePresets(custom);
        var parsed = PlaybackSpeedHelper.ParsePresets(serialized);

        await Assert.That(parsed.SequenceEqual(custom)).IsTrue();
    }

    [Test]
    public async Task ParsePresets_EmptyOrCorrupt_FallsBackToDefaults()
    {
        var emptyParsed = PlaybackSpeedHelper.ParsePresets("");
        var corruptParsed = PlaybackSpeedHelper.ParsePresets("abc, -5, 99");

        await Assert.That(emptyParsed.SequenceEqual(PlaybackSpeedHelper.DefaultPresets)).IsTrue();
        await Assert.That(corruptParsed.SequenceEqual(PlaybackSpeedHelper.DefaultPresets)).IsTrue();
    }

    [Test]
    public async Task TryParseUserSpeed_AcceptsExactValuesAndRejectsOutOfRange()
    {
        await Assert.That(PlaybackSpeedHelper.TryParseUserSpeed("2.35", out double s1, CultureInfo.InvariantCulture)).IsTrue();
        await Assert.That(s1).IsEqualTo(2.35);

        await Assert.That(PlaybackSpeedHelper.TryParseUserSpeed("3.75×", out double s2, CultureInfo.InvariantCulture)).IsTrue();
        await Assert.That(s2).IsEqualTo(3.75);

        await Assert.That(PlaybackSpeedHelper.TryParseUserSpeed("0.24", out _, CultureInfo.InvariantCulture)).IsFalse();
        await Assert.That(PlaybackSpeedHelper.TryParseUserSpeed("4.01", out _, CultureInfo.InvariantCulture)).IsFalse();
        await Assert.That(PlaybackSpeedHelper.TryParseUserSpeed("fast", out _, CultureInfo.InvariantCulture)).IsFalse();
    }

    [Test]
    public async Task GetAdjacentPreset_StepsAndClampsAcrossSortedPresets()
    {
        double[] presets = [3.0, 1.0, 1.5, 0.5, 2.25];

        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(1.0, presets, increase: true)).IsEqualTo(1.5);
        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(1.0, presets, increase: false)).IsEqualTo(0.5);
        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(1.3, presets, increase: true)).IsEqualTo(1.5);
        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(1.3, presets, increase: false)).IsEqualTo(1.0);
        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(3.0, presets, increase: true)).IsEqualTo(3.0);
        await Assert.That(PlaybackSpeedHelper.GetAdjacentPreset(0.5, presets, increase: false)).IsEqualTo(0.5);
    }
}
