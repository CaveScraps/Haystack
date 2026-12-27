using Haystack.Core.Models;
using Haystack.Core.Processing;

namespace Haystack.Tests;

public sealed class BurstAndSelectionTests
{
    [Fact]
    public void PerceptualHash_IsInvariantToBlur_AndSeparatesDifferentScenes()
    {
        var sceneA = TestImageFactory.CreateSceneGradient(240, 160, flipHorizontal: false);
        var sceneABlurred = TestImageFactory.BoxBlur(sceneA, radius: 4, passes: 2);
        var sceneB = TestImageFactory.CreateSceneGradient(240, 160, flipHorizontal: true);

        ulong hashA = PerceptualHash.ComputeDifferenceHash(sceneA);
        ulong hashABlur = PerceptualHash.ComputeDifferenceHash(sceneABlurred);
        ulong hashB = PerceptualHash.ComputeDifferenceHash(sceneB);

        int blurDist = PerceptualHash.HammingDistance(hashA, hashABlur);
        int sceneDist = PerceptualHash.HammingDistance(hashA, hashB);

        Assert.True(blurDist <= 4, $"Expected sharp and blurred versions of same scene to match closely, got distance {blurDist}.");
        Assert.True(sceneDist >= 30, $"Expected opposite scenes to differ strongly, got distance {sceneDist}.");
    }

    [Fact]
    public void BurstGrouper_TimeMode_GroupsBySubSecondGap_AndRanksSharpestFirst()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var evals = new[]
        {
            MakeEval("IMG_0001", t0.AddMilliseconds(0), raw: 40, norm: 0.4, dir: "c:\\shoot"),
            MakeEval("IMG_0002", t0.AddMilliseconds(150), raw: 120, norm: 0.8, dir: "c:\\shoot"),
            MakeEval("IMG_0003", t0.AddMilliseconds(300), raw: 60, norm: 0.5, dir: "c:\\shoot"),
            // Next burst 5 seconds later
            MakeEval("IMG_0004", t0.AddSeconds(5), raw: 90, norm: 0.7, dir: "c:\\shoot"),
            MakeEval("IMG_0005", t0.AddSeconds(5.2), raw: 150, norm: 0.85, dir: "c:\\shoot")
        };

        var bursts = BurstGrouper.Group(evals, new BurstGroupingOptions
        {
            Mode = BurstGroupingMode.Time,
            MaxGap = TimeSpan.FromSeconds(1.5)
        });

        Assert.Equal(2, bursts.Count);
        Assert.Equal(3, bursts[0].Evaluations.Count);
        Assert.Equal("IMG_0002", bursts[0].Evaluations[0].Asset.BaseName);
        Assert.Equal(1.0, bursts[0].Evaluations[0].BurstRelativeScore, precision: 6);
        Assert.Equal(0.5, bursts[0].Evaluations[1].BurstRelativeScore, precision: 6);

        Assert.Equal(2, bursts[1].Evaluations.Count);
        Assert.Equal("IMG_0005", bursts[1].Evaluations[0].Asset.BaseName);
    }

    [Fact]
    public void BurstGrouper_HybridMode_SplitsSameSecondPanToDifferentScene()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        ulong sceneA = PerceptualHash.ComputeDifferenceHash(TestImageFactory.CreateSceneGradient(160, 120, flipHorizontal: false));
        ulong sceneB = PerceptualHash.ComputeDifferenceHash(TestImageFactory.CreateSceneGradient(160, 120, flipHorizontal: true));

        // Whole-second timestamps are tied; filename sequence keeps order, and dHash splits sceneA vs sceneB!
        var evals = new[]
        {
            MakeEval("IMG_0003", t0, raw: 110, norm: 0.8, dir: "c:\\shoot", hash: sceneB, seq: 3),
            MakeEval("IMG_0001", t0, raw: 90, norm: 0.7, dir: "c:\\shoot", hash: sceneA, seq: 1),
            MakeEval("IMG_0002", t0, raw: 130, norm: 0.85, dir: "c:\\shoot", hash: sceneA, seq: 2),
            MakeEval("IMG_0004", t0, raw: 80, norm: 0.65, dir: "c:\\shoot", hash: sceneB, seq: 4),
        };

        var bursts = BurstGrouper.Group(evals, new BurstGroupingOptions
        {
            Mode = BurstGroupingMode.Hybrid,
            MaxGap = TimeSpan.FromSeconds(2),
            MaxHashDistance = 12
        });

        Assert.Equal(2, bursts.Count);
        Assert.Equal(["IMG_0002", "IMG_0001"], bursts[0].Evaluations.Select(e => e.Asset.BaseName));
        Assert.Equal(["IMG_0003", "IMG_0004"], bursts[1].Evaluations.Select(e => e.Asset.BaseName));
    }

    [Fact]
    public void BurstGrouper_VisualMode_GroupsWithoutTimestampsUsingFilenameSequence()
    {
        ulong sceneA = PerceptualHash.ComputeDifferenceHash(TestImageFactory.CreateSceneGradient(160, 120, flipHorizontal: false));
        ulong sceneB = PerceptualHash.ComputeDifferenceHash(TestImageFactory.CreateSceneGradient(160, 120, flipHorizontal: true));

        var evals = new[]
        {
            MakeEval("IMG_0010", time: null, raw: 50, norm: 0.5, dir: "c:\\shoot", hash: sceneA, seq: 10),
            MakeEval("IMG_0011", time: null, raw: 120, norm: 0.8, dir: "c:\\shoot", hash: sceneA, seq: 11),
            MakeEval("IMG_0012", time: null, raw: 90, norm: 0.7, dir: "c:\\shoot", hash: sceneB, seq: 12),
        };

        var bursts = BurstGrouper.Group(evals, new BurstGroupingOptions
        {
            Mode = BurstGroupingMode.Visual,
            MaxHashDistance = 12
        });

        Assert.Equal(2, bursts.Count);
        Assert.Equal("IMG_0011", bursts[0].Evaluations[0].Asset.BaseName);
        Assert.Equal("IMG_0012", bursts[1].Evaluations[0].Asset.BaseName);
    }

    [Fact]
    public void SelectionEngine_TopPerBurstAndNearTie_SelectsExpectedShots()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var evals = new[]
        {
            MakeEval("A1", t0, raw: 100, norm: 0.8, dir: "d"),
            MakeEval("A2", t0.AddMilliseconds(100), raw: 95, norm: 0.78, dir: "d"),
            MakeEval("A3", t0.AddMilliseconds(200), raw: 50, norm: 0.5, dir: "d"),
        };

        var bursts = BurstGrouper.Group(evals, new BurstGroupingOptions { Mode = BurstGroupingMode.Time });

        var (_, selectedTop1) = SelectionEngine.Apply(bursts, new SelectionOptions { TopPerBurst = 1 });
        Assert.Equal(["A1"], selectedTop1.Where(e => e.Selected).Select(e => e.Asset.BaseName));

        var (_, selectedWithTies) = SelectionEngine.Apply(bursts, new SelectionOptions
        {
            TopPerBurst = 1,
            MinBurstRelativeFraction = 0.92
        });
        Assert.Equal(["A1", "A2"], selectedWithTies.Where(e => e.Selected).Select(e => e.Asset.BaseName));
    }

    [Fact]
    public void SelectionEngine_ZeroTopPerBurst_SelectsAllPassing()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var evals = new[]
        {
            MakeEval("PASS1", t0, raw: 100, norm: 0.8, dir: "d", passed: true),
            MakeEval("FAIL1", t0.AddMilliseconds(100), raw: 20, norm: 0.2, dir: "d", passed: false),
            MakeEval("PASS2", t0.AddMilliseconds(200), raw: 80, norm: 0.7, dir: "d", passed: true)
        };

        var bursts = BurstGrouper.Group(evals, new BurstGroupingOptions { Mode = BurstGroupingMode.Time });
        var (_, selected) = SelectionEngine.Apply(bursts, new SelectionOptions { TopPerBurst = 0 });

        Assert.Equal(["PASS1", "PASS2"], selected.Where(e => e.Selected).Select(e => e.Asset.BaseName).OrderBy(x => x));
    }

    [Fact]
    public void BurstGrouper_DoesNotMergeDifferentDirectories()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var evals = new[]
        {
            MakeEval("IMG_1", t0, raw: 100, norm: 0.8, dir: "c:\\folderA", hash: 0UL),
            MakeEval("IMG_2", t0.AddMilliseconds(100), raw: 90, norm: 0.7, dir: "c:\\folderB", hash: 0UL)
        };

        var bursts = BurstGrouper.Group(evals);
        Assert.Equal(2, bursts.Count);
    }

    private static ImageEvaluation MakeEval(
        string name,
        DateTimeOffset? time,
        double raw,
        double norm,
        string dir,
        bool passed = true,
        ulong? hash = null,
        long? seq = null) =>
        new()
        {
            Asset = new PhotoAsset
            {
                Id = Path.Combine(dir, name + ".CR3"),
                RawPath = Path.Combine(dir, name + ".CR3"),
                BaseName = name,
                DirectoryPath = dir,
                FilenameSequence = seq
            },
            Metadata = new PhotoMetadata
            {
                CapturedAt = time,
                HasSubSecondTimestamp = time.HasValue
            },
            PerceptualHash = hash,
            PrimaryRawScore = raw,
            CompositeScore = norm,
            PassedAllGates = passed,
            CriteriaResults = new Dictionary<string, CriterionResult>
            {
                ["sharpness"] = new()
                {
                    CriterionId = "sharpness",
                    DisplayName = "Sharpness",
                    RawScore = raw,
                    NormalizedScore = norm,
                    Passed = passed
                }
            }
        };
}
