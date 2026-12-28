using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Screenbox.Core.Services;

namespace Screenbox.Core.Tests.Services;

public class OnlineSubtitleServiceTests
{
    [Test]
    public async Task Search_RanksReleasesAndRejectsUntrustedDownloads()
    {
        var results = OnlineSubtitleService.ParseMatches("""
            {"files":[{"match":{"confidence":"high"},"subtitles":[
                {"release_name":"Other","url":"/subtitle/1.zip","match_score":0.53},
                {"release_name":"Unsafe","url":"https://subdl.com.example.org/file","match_score":1},
                {"release_name":"Best","n_id":"abc","match_score":0.95}
            ]}]}
            """);
        await Assert.That(results.Count).IsEqualTo(2);
        await Assert.That(results[0].AutoSelect).IsTrue();
        await Assert.That(results[0].Download.AbsoluteUri).IsEqualTo("https://api.subdl.com/api/v2/subtitles/abc/download");
        await Assert.That(results[1].AutoSelect).IsFalse();
    }

    [Test]
    public async Task Search_UncertainTitleRequiresChoice()
    {
        var results = OnlineSubtitleService.ParseMatches("""
            {"match":{"confidence":"low"},"subtitles":[{"release_name":"Movie","url":"/file.zip","match_score":1}]}
            """);
        await Assert.That(results[0].AutoSelect).IsFalse();
        await Assert.That(OnlineSubtitleService.ParseMatches("""{"files":[{"match":null,"subtitles":[]}]}""")).IsEmpty();
    }

    [Test]
    public async Task Download_ReadsSingleTextTrackWithoutUsingArchivePath()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("../example.srt").Open());
            writer.Write("1\n00:00:01,000 --> 00:00:02,000\nExample\n");
        }

        var result = OnlineSubtitleService.ReadSubtitle(bytes.ToArray());
        await Assert.That(result.Extension).IsEqualTo(".srt");
        await Assert.That(Encoding.UTF8.GetString(result.Bytes)).Contains("Example");
    }

    [Test]
    public async Task Download_RejectsHtmlAndOversizedResponses()
    {
        await Assert.That(() => OnlineSubtitleService.ReadSubtitle("<html>error</html>"u8.ToArray())).Throws<InvalidDataException>();
        await Assert.That(() => OnlineSubtitleService.ReadSubtitle(new byte[4194305])).Throws<InvalidDataException>();
    }
}
