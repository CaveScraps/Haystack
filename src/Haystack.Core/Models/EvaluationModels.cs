namespace Haystack.Core.Models;

/// <summary>
/// Result returned by a single modular <see cref="Criteria.IImageCriterion"/>.
/// </summary>
public sealed record CriterionResult
{
    public required string CriterionId { get; init; }
    public required string DisplayName { get; init; }

    /// <summary>Raw monotonic metric score in the criterion's native units (higher is better).</summary>
    public required double RawScore { get; init; }

    /// <summary>Normalized score bounded to [0, 1] so multiple criteria can be weighted cleanly.</summary>
    public required double NormalizedScore { get; init; }

    /// <summary>Whether the image passed this criterion's hard gate / minimum threshold.</summary>
    public required bool Passed { get; init; }

    /// <summary>Optional detailed sub-metrics for diagnostics, tuning, and CSV/JSON export.</summary>
    public IReadOnlyDictionary<string, double> Metrics { get; init; } = new Dictionary<string, double>();

    /// <summary>Short human-readable explanation of the evaluation.</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>
    /// Optional structured artifact returned by a criterion for UI visualization
    /// (for example, <see cref="Criteria.SharpnessTileMap"/> for focus heatmap overlays).
    /// </summary>
    public object? Details { get; init; }
}

/// <summary>
/// Complete evaluation of one RAW photo across all configured criteria.
/// </summary>
public sealed record ImageEvaluation
{
    public required PhotoAsset Asset { get; init; }
    public PhotoMetadata? Metadata { get; init; }

    /// <summary>64-bit perceptual difference hash (dHash) computed from luminance for visual burst grouping.</summary>
    public ulong? PerceptualHash { get; init; }

    /// <summary>Weighted composite score in [0, 1] across enabled criteria.</summary>
    public double CompositeScore { get; init; }

    /// <summary>True if all enabled hard-gate criteria passed and no fatal decode error occurred.</summary>
    public bool PassedAllGates { get; init; }

    /// <summary>Primary criterion raw score (convenience accessor, e.g., sharpness).</summary>
    public double PrimaryRawScore { get; init; }

    /// <summary>Results keyed by criterion ID.</summary>
    public IReadOnlyDictionary<string, CriterionResult> CriteriaResults { get; init; } =
        new Dictionary<string, CriterionResult>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Assigned burst group ID (1-based).</summary>
    public int BurstId { get; init; }

    /// <summary>1-based rank within the burst (1 = highest composite score in burst).</summary>
    public int RankInBurst { get; init; }

    /// <summary>Primary score relative to the best image in the same burst (0..1).</summary>
    public double BurstRelativeScore { get; init; }

    /// <summary>Hamming distance (0..64) from the previous frame in sequence when perceptual hashes are available.</summary>
    public int? HashDistanceFromPrevious { get; init; }

    /// <summary>Final selection decision produced by <see cref="Processing.SelectionEngine"/>.</summary>
    public bool Selected { get; init; }

    /// <summary>Explanation of why the image was selected or rejected.</summary>
    public string SelectionReason { get; init; } = string.Empty;

    /// <summary>Non-null if decoding or evaluating this image failed.</summary>
    public string? Error { get; init; }

    /// <summary>Processing duration in milliseconds.</summary>
    public double ElapsedMs { get; init; }
}

/// <summary>
/// A contiguous burst of shots grouped by timestamp, visual similarity, or both.
/// </summary>
public sealed record BurstGroup
{
    public required int BurstId { get; init; }
    public DateTimeOffset? StartTime { get; init; }
    public DateTimeOffset? EndTime { get; init; }
    public required IReadOnlyList<ImageEvaluation> Evaluations { get; init; }
    public int SelectedCount => Evaluations.Count(e => e.Selected);
    public double BestRawScore => Evaluations.Count == 0 ? 0 : Evaluations.Max(e => e.PrimaryRawScore);
    public double BestCompositeScore => Evaluations.Count == 0 ? 0 : Evaluations.Max(e => e.CompositeScore);
}

/// <summary>
/// Summary output of analyzing an entire photo session.
/// </summary>
public sealed record SessionReport
{
    public required string InputDirectory { get; init; }
    public required DateTimeOffset AnalyzedAt { get; init; }
    public required IReadOnlyList<ImageEvaluation> Evaluations { get; init; }
    public required IReadOnlyList<BurstGroup> Bursts { get; init; }
    public int TotalAssets => Evaluations.Count;
    public int SelectedCount => Evaluations.Count(e => e.Selected);
    public int ErrorCount => Evaluations.Count(e => e.Error is not null);
    public TimeSpan Duration { get; init; }
}
