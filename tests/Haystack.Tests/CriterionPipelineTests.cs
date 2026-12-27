using Haystack.Core.Criteria;
using Haystack.Core.Models;

namespace Haystack.Tests;

public sealed class CriterionPipelineTests
{
    private sealed class StubCriterion(string id, double raw, double norm, bool passed) : IImageCriterion
    {
        public string Id => id;
        public string DisplayName => id;
        public string Description => "Stub test criterion";
        public CriterionResult Evaluate(CriterionContext context) => new()
        {
            CriterionId = Id,
            DisplayName = DisplayName,
            RawScore = raw,
            NormalizedScore = norm,
            Passed = passed
        };
    }

    [Fact]
    public void Pipeline_CombinesMultipleCriteriaWithWeightsAndGates()
    {
        var pipeline = new CriterionPipeline()
            .Add(new StubCriterion("sharpness", raw: 100, norm: 0.8, passed: true), weight: 3.0, isRequiredGate: true)
            .Add(new StubCriterion("exposure", raw: 0.5, norm: 0.4, passed: true), weight: 1.0, isRequiredGate: false);

        var eval = pipeline.Evaluate(MakeContext());

        // Weighted average: (0.8 * 3 + 0.4 * 1) / 4 = 0.7
        Assert.Equal(0.7, eval.CompositeScore, precision: 6);
        Assert.True(eval.PassedAllGates);
        Assert.Equal(2, eval.CriteriaResults.Count);
        Assert.Equal(100, eval.PrimaryRawScore, precision: 6);
    }

    [Fact]
    public void Pipeline_RequiredGateFailure_SetsPassedAllGatesFalse()
    {
        var pipeline = new CriterionPipeline()
            .Add(new StubCriterion("sharpness", raw: 200, norm: 0.9, passed: true), weight: 1.0, isRequiredGate: true)
            .Add(new StubCriterion("eyes_open", raw: 0.1, norm: 0.1, passed: false), weight: 1.0, isRequiredGate: true);

        var eval = pipeline.Evaluate(MakeContext());

        Assert.False(eval.PassedAllGates);
        Assert.Equal(0.5, eval.CompositeScore, precision: 6);
    }

    [Fact]
    public void Pipeline_AppliesOverrideMinRawScore()
    {
        var pipeline = new CriterionPipeline()
            .Add(new StubCriterion("sharpness", raw: 40, norm: 0.5, passed: true), weight: 1.0, isRequiredGate: true, minRawScore: 50);

        var eval = pipeline.Evaluate(MakeContext());

        Assert.False(eval.PassedAllGates);
        Assert.False(eval.CriteriaResults["sharpness"].Passed);
    }

    [Fact]
    public void ContextCache_ComputesSharedArtifactOnce()
    {
        int calls = 0;
        var ctx = MakeContext();

        var first = ctx.GetOrCreate("key", _ =>
        {
            calls++;
            return new object();
        });
        var second = ctx.GetOrCreate("key", _ =>
        {
            calls++;
            return new object();
        });

        Assert.Same(first, second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Registry_SupportsDefaultAndCustomCriteria()
    {
        var registry = CriterionRegistry.CreateDefault()
            .Register("dummy", () => new StubCriterion("dummy", 1, 1, true));

        Assert.Contains("sharpness", registry.RegisteredIds);
        Assert.Contains("dummy", registry.RegisteredIds);
        Assert.IsType<SharpnessCriterion>(registry.Create("sharpness"));
        Assert.Equal("dummy", registry.Create("dummy").Id);
    }

    private static CriterionContext MakeContext() => new()
    {
        Asset = new PhotoAsset
        {
            Id = "id",
            RawPath = "a.cr3",
            BaseName = "a",
            DirectoryPath = "."
        },
        Image = TestImageFactory.CreateSharpPattern(32, 32)
    };
}
