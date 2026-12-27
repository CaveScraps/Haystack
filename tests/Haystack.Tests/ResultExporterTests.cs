using System.Xml.Linq;
using Haystack.Core.IO;
using Haystack.Core.Models;

namespace Haystack.Tests;

public sealed class ResultExporterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "HaystackExport_" + Guid.NewGuid().ToString("N"));

    public ResultExporterTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Export_JsonCsvCopyAndXmp_WorkNonDestructively()
    {
        var raw1 = Path.Combine(_tempDir, "IMG_01.CR3");
        var raw2 = Path.Combine(_tempDir, "IMG_02.CR3");
        File.WriteAllBytes(raw1, [10, 20]);
        File.WriteAllBytes(raw2, [50, 60]);

        var e1 = new ImageEvaluation
        {
            Asset = new PhotoAsset { Id = raw1, RawPath = raw1, BaseName = "IMG_01", DirectoryPath = _tempDir, FilenameSequence = 1 },
            BurstId = 1,
            RankInBurst = 1,
            BurstRelativeScore = 1.0,
            PerceptualHash = 0x123456789abcdef0UL,
            HashDistanceFromPrevious = null,
            CompositeScore = 0.85,
            PrimaryRawScore = 140.5,
            PassedAllGates = true,
            Selected = true,
            SelectionReason = "Top 1/2 in burst #1",
            CriteriaResults = new Dictionary<string, CriterionResult>
            {
                ["sharpness"] = new() { CriterionId = "sharpness", DisplayName = "Sharpness", RawScore = 140.5, NormalizedScore = 0.85, Passed = true }
            }
        };

        var e2 = new ImageEvaluation
        {
            Asset = new PhotoAsset { Id = raw2, RawPath = raw2, BaseName = "IMG_02", DirectoryPath = _tempDir, FilenameSequence = 2 },
            BurstId = 1,
            RankInBurst = 2,
            BurstRelativeScore = 0.35,
            PerceptualHash = 0x123456789abcdef1UL,
            HashDistanceFromPrevious = 1,
            CompositeScore = 0.30,
            PrimaryRawScore = 49.0,
            PassedAllGates = true,
            Selected = false,
            SelectionReason = "Ranked #2/2 in burst #1",
            CriteriaResults = new Dictionary<string, CriterionResult>
            {
                ["sharpness"] = new() { CriterionId = "sharpness", DisplayName = "Sharpness", RawScore = 49.0, NormalizedScore = 0.30, Passed = true }
            }
        };

        var report = new SessionReport
        {
            InputDirectory = _tempDir,
            AnalyzedAt = DateTimeOffset.UtcNow,
            Evaluations = [e1, e2],
            Bursts = [new BurstGroup { BurstId = 1, Evaluations = [e1, e2] }],
            Duration = TimeSpan.FromSeconds(1.2)
        };

        var jsonPath = Path.Combine(_tempDir, "out", "report.json");
        var csvPath = Path.Combine(_tempDir, "out", "report.csv");
        var copyDir = Path.Combine(_tempDir, "keepers");

        ResultExporter.WriteJson(report, jsonPath);
        ResultExporter.WriteCsv(report, csvPath);
        int copied = ResultExporter.CopySelected(report, copyDir);
        int xmpCount = ResultExporter.WriteXmpSidecars(report, new XmpOptions { SelectedRating = 5, SelectedLabel = "Green" });

        Assert.True(File.Exists(jsonPath));
        var jsonText = File.ReadAllText(jsonPath);
        Assert.Contains("IMG_01", jsonText);
        Assert.Contains("123456789abcdef0", jsonText);
        Assert.True(File.Exists(csvPath));
        Assert.Contains("HashDistPrev", File.ReadLines(csvPath).First());
        Assert.Equal(1, copied);
        Assert.True(File.Exists(Path.Combine(copyDir, "IMG_01.CR3")));
        Assert.False(File.Exists(Path.Combine(copyDir, "IMG_02.CR3")));

        Assert.Equal(1, xmpCount);
        var xmpPath = Path.Combine(_tempDir, "IMG_01.xmp");
        Assert.True(File.Exists(xmpPath));
        var doc = XDocument.Load(xmpPath);
        XNamespace xmpNs = "http://ns.adobe.com/xap/1.0/";
        XNamespace rdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        var desc = doc.Descendants(rdfNs + "Description").Single();
        Assert.Equal("5", desc.Attribute(xmpNs + "Rating")?.Value);
        Assert.Equal("Green", desc.Attribute(xmpNs + "Label")?.Value);

        // Existing XMP sidecars should be updated without removing unrelated attributes.
        desc.SetAttributeValue("custom", "keep-me");
        doc.Save(xmpPath);
        ResultExporter.WriteXmpSidecars(report, new XmpOptions { SelectedRating = 4, SelectedLabel = "Blue" });
        var updated = XDocument.Load(xmpPath).Descendants(rdfNs + "Description").Single();
        Assert.Equal("4", updated.Attribute(xmpNs + "Rating")?.Value);
        Assert.Equal("Blue", updated.Attribute(xmpNs + "Label")?.Value);
        Assert.Equal("keep-me", updated.Attribute("custom")?.Value);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
