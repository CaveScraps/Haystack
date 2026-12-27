using Haystack.Core.Models;

namespace Haystack.Core.Criteria;

/// <summary>
/// Configures how an <see cref="IImageCriterion"/> participates in a <see cref="CriterionPipeline"/>.
/// </summary>
public sealed record CriterionEntry
{
    public required IImageCriterion Criterion { get; init; }

    /// <summary>Relative weight when computing the weighted composite score.</summary>
    public double Weight { get; init; } = 1.0;

    /// <summary>When true, a failing result disqualifies the image regardless of its composite score.</summary>
    public bool IsRequiredGate { get; init; } = true;

    /// <summary>Whether this criterion is currently active.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Optional pipeline-level override threshold on <see cref="CriterionResult.RawScore"/>.</summary>
    public double? MinRawScore { get; init; }

    /// <summary>Optional pipeline-level override threshold on <see cref="CriterionResult.NormalizedScore"/>.</summary>
    public double? MinNormalizedScore { get; init; }
}

/// <summary>
/// Registry mapping criterion IDs to factories so future criteria can be plugged in via config or CLI.
/// </summary>
public sealed class CriterionRegistry
{
    private readonly Dictionary<string, Func<IImageCriterion>> _factories = new(StringComparer.OrdinalIgnoreCase);

    public CriterionRegistry Register(string id, Func<IImageCriterion> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(factory);
        _factories[id] = factory;
        return this;
    }

    public CriterionRegistry Register<T>(Func<T> factory) where T : IImageCriterion
    {
        var probe = factory();
        return Register(probe.Id, () => factory());
    }

    public IImageCriterion Create(string id)
    {
        if (!_factories.TryGetValue(id, out var factory))
        {
            var available = string.Join(", ", _factories.Keys.OrderBy(k => k));
            throw new KeyNotFoundException($"Unknown criterion '{id}'. Registered criteria: {available}");
        }

        return factory();
    }

    public IReadOnlyCollection<string> RegisteredIds => _factories.Keys.OrderBy(k => k).ToList();

    public static CriterionRegistry CreateDefault()
    {
        return new CriterionRegistry()
            .Register("sharpness", () => new SharpnessCriterion());
    }
}

/// <summary>
/// Executes a modular set of <see cref="IImageCriterion"/> instances and combines them
/// into a single composite score and gate pass/fail decision.
/// </summary>
public sealed class CriterionPipeline
{
    private readonly List<CriterionEntry> _entries = [];

    public IReadOnlyList<CriterionEntry> Entries => _entries;

    /// <summary>True if any enabled criterion needs the 8-bit RGB buffer.</summary>
    public bool RequiresRgb => _entries.Any(e => e.Enabled && e.Criterion.RequiresRgb);

    /// <summary>Primary criterion ID used for convenience display/reporting (defaults to first enabled criterion).</summary>
    public string? PrimaryCriterionId { get; init; }

    public CriterionPipeline Add(
        IImageCriterion criterion,
        double weight = 1.0,
        bool isRequiredGate = true,
        double? minRawScore = null,
        double? minNormalizedScore = null,
        bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(criterion);
        if (weight < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(weight), "Weight cannot be negative.");
        }

        _entries.Add(new CriterionEntry
        {
            Criterion = criterion,
            Weight = weight,
            IsRequiredGate = isRequiredGate,
            MinRawScore = minRawScore,
            MinNormalizedScore = minNormalizedScore,
            Enabled = enabled
        });

        return this;
    }

    public CriterionPipeline AddEntry(CriterionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
        return this;
    }

    public ImageEvaluation Evaluate(CriterionContext context)
    {
        var results = new Dictionary<string, CriterionResult>(StringComparer.OrdinalIgnoreCase);
        double weightedSum = 0;
        double totalWeight = 0;
        bool passedAllGates = true;

        var enabledEntries = _entries.Where(e => e.Enabled).ToList();
        if (enabledEntries.Count == 0)
        {
            throw new InvalidOperationException("CriterionPipeline has no enabled criteria.");
        }

        foreach (var entry in enabledEntries)
        {
            var result = entry.Criterion.Evaluate(context);

            // Apply optional pipeline-level threshold overrides.
            bool passed = result.Passed;
            if (entry.MinRawScore.HasValue && result.RawScore < entry.MinRawScore.Value)
            {
                passed = false;
            }
            if (entry.MinNormalizedScore.HasValue && result.NormalizedScore < entry.MinNormalizedScore.Value)
            {
                passed = false;
            }

            if (passed != result.Passed)
            {
                result = result with
                {
                    Passed = passed,
                    Summary = string.IsNullOrWhiteSpace(result.Summary)
                        ? "Failed pipeline threshold"
                        : $"{result.Summary} (failed pipeline threshold)"
                };
            }

            results[result.CriterionId] = result;

            if (entry.IsRequiredGate && !result.Passed)
            {
                passedAllGates = false;
            }

            if (entry.Weight > 0)
            {
                weightedSum += Math.Clamp(result.NormalizedScore, 0, 1) * entry.Weight;
                totalWeight += entry.Weight;
            }
        }

        double compositeScore = totalWeight > 0 ? weightedSum / totalWeight : 0;

        var primaryId = PrimaryCriterionId ?? enabledEntries[0].Criterion.Id;
        double primaryRaw = results.TryGetValue(primaryId, out var primaryResult)
            ? primaryResult.RawScore
            : results.Values.First().RawScore;

        return new ImageEvaluation
        {
            Asset = context.Asset,
            Metadata = context.Metadata,
            CompositeScore = compositeScore,
            PassedAllGates = passedAllGates,
            PrimaryRawScore = primaryRaw,
            CriteriaResults = results
        };
    }
}
