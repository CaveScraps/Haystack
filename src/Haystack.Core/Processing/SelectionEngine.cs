using Haystack.Core.Models;

namespace Haystack.Core.Processing;

public sealed record SelectionOptions
{
    /// <summary>
    /// Number of top-ranked passing frames to select per burst.
    /// Set to 0 to disable per-burst capping and select every frame that passes all gates.
    /// </summary>
    public int TopPerBurst { get; init; } = 1;

    /// <summary>
    /// Optional minimum composite score in [0, 1] required for selection.
    /// </summary>
    public double? MinCompositeScore { get; init; }

    /// <summary>
    /// Optional minimum fraction (0..1) of the best raw score within the same burst.
    /// When set alongside TopPerBurst &gt; 0, additional frames meeting this relative bar are also kept (e.g., 0.92).
    /// </summary>
    public double? MinBurstRelativeFraction { get; init; }
}

/// <summary>
/// Applies gate checks, absolute thresholds, and per-burst ranking policies to choose keeper images.
/// </summary>
public static class SelectionEngine
{
    public static (IReadOnlyList<BurstGroup> Bursts, IReadOnlyList<ImageEvaluation> Evaluations) Apply(
        IReadOnlyList<BurstGroup> bursts,
        SelectionOptions? options = null)
    {
        options ??= new SelectionOptions();

        var updatedBursts = new List<BurstGroup>(bursts.Count);
        var allEvaluations = new List<ImageEvaluation>();

        foreach (var burst in bursts)
        {
            var updatedItems = new List<ImageEvaluation>(burst.Evaluations.Count);
            int frameCount = burst.Evaluations.Count;

            foreach (var eval in burst.Evaluations)
            {
                bool selected;
                string reason;

                if (eval.Error is not null)
                {
                    selected = false;
                    reason = $"Error: {eval.Error}";
                }
                else if (!eval.PassedAllGates)
                {
                    var failed = eval.CriteriaResults.Values
                        .Where(c => !c.Passed)
                        .Select(c => c.DisplayName);
                    selected = false;
                    reason = $"Failed gate: {string.Join(", ", failed)}";
                }
                else if (options.MinCompositeScore.HasValue && eval.CompositeScore < options.MinCompositeScore.Value)
                {
                    selected = false;
                    reason = $"Below min composite ({eval.CompositeScore:F3} < {options.MinCompositeScore.Value:F3})";
                }
                else if (options.TopPerBurst <= 0)
                {
                    selected = true;
                    reason = "Passed all criteria";
                }
                else if (eval.RankInBurst <= options.TopPerBurst)
                {
                    selected = true;
                    reason = frameCount > 1
                        ? $"Top {eval.RankInBurst}/{frameCount} in burst #{burst.BurstId}"
                        : "Passed (single shot)";
                }
                else if (options.MinBurstRelativeFraction.HasValue &&
                         eval.BurstRelativeScore >= options.MinBurstRelativeFraction.Value)
                {
                    selected = true;
                    reason = $"Near-best in burst #{burst.BurstId} ({eval.BurstRelativeScore * 100:F1}%)";
                }
                else
                {
                    selected = false;
                    reason = $"Ranked #{eval.RankInBurst}/{frameCount} in burst #{burst.BurstId} ({eval.BurstRelativeScore * 100:F1}% of best)";
                }

                var updated = eval with
                {
                    Selected = selected,
                    SelectionReason = reason
                };

                updatedItems.Add(updated);
                allEvaluations.Add(updated);
            }

            updatedBursts.Add(burst with { Evaluations = updatedItems });
        }

        // Order flat list by burst then rank for easy reading and exporting.
        var orderedEvaluations = allEvaluations
            .OrderBy(e => e.BurstId)
            .ThenBy(e => e.RankInBurst)
            .ToList();

        return (updatedBursts, orderedEvaluations);
    }
}
