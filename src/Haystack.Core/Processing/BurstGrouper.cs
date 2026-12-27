using Haystack.Core.Models;

namespace Haystack.Core.Processing;

public enum BurstGroupingMode
{
    /// <summary>
    /// Combine capture timestamps (with filename sequence tie-breaking) and perceptual visual similarity (dHash).
    /// Splits bursts if either the time gap is too large OR the framing changes sharply.
    /// </summary>
    Hybrid,

    /// <summary>Group strictly by capture timestamp gap (filename sequence breaks same-second ties).</summary>
    Time,

    /// <summary>Group strictly by perceptual visual similarity (dHash), ordered by filename sequence / timestamp.</summary>
    Visual,

    /// <summary>Disable burst grouping; treat every photo independently.</summary>
    Off
}

public sealed record BurstGroupingOptions
{
    public BurstGroupingMode Mode { get; init; } = BurstGroupingMode.Hybrid;

    /// <summary>
    /// Maximum gap between consecutive shots to remain in the same burst (used in Hybrid and Time modes).
    /// </summary>
    public TimeSpan MaxGap { get; init; } = TimeSpan.FromSeconds(2.0);

    /// <summary>
    /// Maximum 64-bit dHash Hamming distance (0..64) between consecutive shots to consider them the same scene
    /// (used in Hybrid and Visual modes). Typical burst frames fall around 0–10; 12–16 allows mild panning.
    /// </summary>
    public int MaxHashDistance { get; init; } = 12;
}

/// <summary>
/// Groups adjacent shots into burst sequences using timestamps, filename sequence ordering,
/// and/or perceptual image similarity (64-bit dHash).
/// </summary>
public static class BurstGrouper
{
    public static IReadOnlyList<BurstGroup> Group(
        IReadOnlyList<ImageEvaluation> evaluations,
        BurstGroupingOptions? options = null)
    {
        options ??= new BurstGroupingOptions();

        if (evaluations.Count == 0)
        {
            return [];
        }

        // Order deterministically so frames within a burst sit next to each other.
        var ordered = OrderEvaluations(evaluations, options.Mode);

        // Record perceptual distance to the immediately preceding frame for diagnostics and tuning.
        var withDistances = new List<ImageEvaluation>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var cur = ordered[i];
            int? dist = null;
            if (i > 0)
            {
                var prev = ordered[i - 1];
                if (string.Equals(cur.Asset.DirectoryPath, prev.Asset.DirectoryPath, StringComparison.OrdinalIgnoreCase) &&
                    cur.PerceptualHash.HasValue && prev.PerceptualHash.HasValue)
                {
                    dist = PerceptualHash.HammingDistance(prev.PerceptualHash.Value, cur.PerceptualHash.Value);
                }
            }

            withDistances.Add(cur with { HashDistanceFromPrevious = dist });
        }

        var groups = new List<List<ImageEvaluation>>();
        List<ImageEvaluation>? current = null;
        ImageEvaluation? prevEval = null;

        foreach (var eval in withDistances)
        {
            bool startNew = current is null || prevEval is null || !BelongsToSameBurst(prevEval, eval, options);
            if (startNew)
            {
                current = [];
                groups.Add(current);
            }

            current!.Add(eval);
            prevEval = eval;
        }

        var bursts = new List<BurstGroup>(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            int burstId = i + 1;
            var items = groups[i];

            var ranked = items
                .OrderByDescending(e => e.Error is null ? 1 : 0)
                .ThenByDescending(e => e.PassedAllGates ? 1 : 0)
                .ThenByDescending(e => e.CompositeScore)
                .ThenByDescending(e => e.PrimaryRawScore)
                .ThenBy(e => e.Asset.BaseName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            double bestRaw = ranked.Where(e => e.Error is null).Select(e => e.PrimaryRawScore).DefaultIfEmpty(0).Max();

            var updated = new List<ImageEvaluation>(ranked.Count);
            for (int r = 0; r < ranked.Count; r++)
            {
                var item = ranked[r];
                double rel = (item.Error is null && bestRaw > 1e-6)
                    ? Math.Clamp(item.PrimaryRawScore / bestRaw, 0.0, 1.0)
                    : 0.0;

                updated.Add(item with
                {
                    BurstId = burstId,
                    RankInBurst = r + 1,
                    BurstRelativeScore = rel
                });
            }

            var times = items.Where(e => e.Metadata?.CapturedAt is not null)
                .Select(e => e.Metadata!.CapturedAt!.Value)
                .ToList();

            bursts.Add(new BurstGroup
            {
                BurstId = burstId,
                StartTime = times.Count > 0 ? times.Min() : null,
                EndTime = times.Count > 0 ? times.Max() : null,
                Evaluations = updated
            });
        }

        return bursts;
    }

    private static List<ImageEvaluation> OrderEvaluations(IReadOnlyList<ImageEvaluation> evaluations, BurstGroupingMode mode)
    {
        if (mode == BurstGroupingMode.Visual)
        {
            // Visual mode respects directory + filename sequence order first so stripped timestamps don't scramble bursts.
            return evaluations
                .OrderBy(e => e.Asset.DirectoryPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Asset.FilenameSequence is null ? 1 : 0)
                .ThenBy(e => e.Asset.FilenameSequence ?? long.MaxValue)
                .ThenBy(e => e.Asset.BaseName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Metadata?.CapturedAt ?? DateTimeOffset.MaxValue)
                .ToList();
        }

        // Hybrid / Time / Off: timestamp first, then filename sequence to break whole-second EXIF ties!
        return evaluations
            .OrderBy(e => e.Asset.DirectoryPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Metadata?.CapturedAt is null ? 1 : 0)
            .ThenBy(e => e.Metadata?.CapturedAt ?? DateTimeOffset.MaxValue)
            .ThenBy(e => e.Asset.FilenameSequence is null ? 1 : 0)
            .ThenBy(e => e.Asset.FilenameSequence ?? long.MaxValue)
            .ThenBy(e => e.Asset.BaseName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool BelongsToSameBurst(ImageEvaluation prev, ImageEvaluation cur, BurstGroupingOptions options)
    {
        if (options.Mode == BurstGroupingMode.Off)
        {
            return false;
        }

        if (!string.Equals(prev.Asset.DirectoryPath, cur.Asset.DirectoryPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool hasTime = prev.Metadata?.CapturedAt is not null && cur.Metadata?.CapturedAt is not null;
        bool timeClose = hasTime && (cur.Metadata!.CapturedAt!.Value - prev.Metadata!.CapturedAt!.Value) <= options.MaxGap;

        bool hasHash = cur.HashDistanceFromPrevious.HasValue;
        bool visuallySimilar = hasHash && cur.HashDistanceFromPrevious!.Value <= options.MaxHashDistance;

        return options.Mode switch
        {
            BurstGroupingMode.Time => options.MaxGap > TimeSpan.Zero && timeClose,
            BurstGroupingMode.Visual => visuallySimilar,
            BurstGroupingMode.Hybrid => (hasTime, hasHash) switch
            {
                (true, true) => (options.MaxGap <= TimeSpan.Zero || timeClose) && visuallySimilar,
                (true, false) => options.MaxGap > TimeSpan.Zero && timeClose,
                (false, true) => visuallySimilar,
                (false, false) => false
            },
            _ => false
        };
    }
}
