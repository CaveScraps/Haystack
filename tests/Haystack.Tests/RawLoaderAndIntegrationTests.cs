using Haystack.Core.Criteria;
using Haystack.Core.IO;
using Haystack.Core.Processing;

namespace Haystack.Tests;

public sealed class RawLoaderAndIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "HaystackInt_" + Guid.NewGuid().ToString("N"));

    public RawLoaderAndIntegrationTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LibRaw_NativeRuntimeLoadsSuccessfully()
    {
        var version = RawImageLoader.TryGetLibRawVersion();
        Assert.False(string.IsNullOrWhiteSpace(version), "Expected Sdcb.LibRaw native runtime (raw_r.dll) to load on win-x64.");
    }

    [Fact]
    public void SessionAnalyzer_ReportsCorruptRawAsError_WithoutHaltingBatch()
    {
        var corrupt1 = Path.Combine(_tempDir, "IMG_0001.CR3");
        var corrupt2 = Path.Combine(_tempDir, "IMG_0002.CR3");
        var ignoredJpg = Path.Combine(_tempDir, "IMG_0001.JPG");

        File.WriteAllBytes(corrupt1, [0xDE, 0xAD, 0xBE, 0xEF]);
        File.WriteAllBytes(corrupt2, [0x01, 0x02, 0x03, 0x04]);
        File.WriteAllBytes(ignoredJpg, [0xFF, 0xD8, 0xFF, 0xE0]);

        var pipeline = new CriterionPipeline().Add(new SharpnessCriterion());
        var analyzer = new SessionAnalyzer(pipeline);

        var report = analyzer.AnalyzeDirectory(_tempDir);

        Assert.Equal(2, report.TotalAssets);
        Assert.Equal(2, report.ErrorCount);
        Assert.Equal(0, report.SelectedCount);
        Assert.All(report.Evaluations, e => Assert.NotNull(e.Error));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
