using System.Diagnostics;
using Haystack.Core.Criteria;
using Haystack.Core.IO;
using Haystack.Core.Models;

namespace Haystack.Core.Processing;

public sealed record SessionOptions
{
    public DiscoveryOptions Discovery { get; init; } = new();
    public DecodeOptions Decode { get; init; } = new();
    public BurstGroupingOptions BurstGrouping { get; init; } = new();
    public SelectionOptions Selection { get; init; } = new();

    /// <summary>Maximum concurrent decode + evaluate workers (0 = automatic based on CPU cores).</summary>
    public int MaxDegreeOfParallelism { get; init; } = 0;
}

public sealed record AnalysisProgress(int Completed, int Total, string CurrentFile);

/// <summary>
/// Orchestrates bulk RAW discovery, parallel LibRaw decoding, perceptual hashing,
/// modular criteria evaluation, burst grouping, and final keeper selection.
/// </summary>
public sealed class SessionAnalyzer
{
    private readonly CriterionPipeline _pipeline;
    private readonly RawImageLoader _loader;

    public SessionAnalyzer(CriterionPipeline pipeline, RawImageLoader? loader = null)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        _pipeline = pipeline;
        _loader = loader ?? new RawImageLoader();
    }

    public SessionReport AnalyzeDirectory(
        string directoryPath,
        SessionOptions? options = null,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        options ??= new SessionOptions();
        var assets = AssetDiscovery.Discover(fullDir, options.Discovery);
        return AnalyzeAssets(fullDir, assets, options, progress, cancellationToken);
    }

    public SessionReport AnalyzeAssets(
        string inputDirectory,
        IReadOnlyList<PhotoAsset> assets,
        SessionOptions? options = null,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new SessionOptions();
        var sw = Stopwatch.StartNew();

        var decodeOpts = _pipeline.RequiresRgb && !options.Decode.IncludeRgbBuffer
            ? options.Decode with { IncludeRgbBuffer = true }
            : options.Decode;

        // Default parallelism balances throughput and RAM usage for large Canon RAW files.
        int maxWorkers = options.MaxDegreeOfParallelism > 0
            ? options.MaxDegreeOfParallelism
            : Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

        var evaluations = new ImageEvaluation[assets.Count];
        int completed = 0;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxWorkers,
            CancellationToken = cancellationToken
        };

        Parallel.For(0, assets.Count, parallelOptions, i =>
        {
            var asset = assets[i];
            var itemSw = Stopwatch.StartNew();
            ImageEvaluation eval;

            try
            {
                var image = _loader.Load(asset, decodeOpts);
                ulong? hash = options.BurstGrouping.Mode is BurstGroupingMode.Hybrid or BurstGroupingMode.Visual
                    ? PerceptualHash.ComputeDifferenceHash(image)
                    : null;

                var context = new CriterionContext
                {
                    Asset = asset,
                    Image = image
                };

                eval = _pipeline.Evaluate(context) with
                {
                    PerceptualHash = hash,
                    ElapsedMs = itemSw.Elapsed.TotalMilliseconds
                };
            }
            catch (Exception ex)
            {
                var meta = ExifReader.TryReadFile(asset.RawPath);
                eval = new ImageEvaluation
                {
                    Asset = asset,
                    Metadata = meta,
                    CompositeScore = 0,
                    PassedAllGates = false,
                    PrimaryRawScore = 0,
                    Error = ex.Message,
                    ElapsedMs = itemSw.Elapsed.TotalMilliseconds
                };
            }

            evaluations[i] = eval;
            int done = Interlocked.Increment(ref completed);
            progress?.Report(new AnalysisProgress(done, assets.Count, Path.GetFileName(asset.RawPath)));
        });

        var bursts = BurstGrouper.Group(evaluations, options.BurstGrouping);
        var (finalBursts, finalEvaluations) = SelectionEngine.Apply(bursts, options.Selection);
        sw.Stop();

        return new SessionReport
        {
            InputDirectory = inputDirectory,
            AnalyzedAt = DateTimeOffset.Now,
            Evaluations = finalEvaluations,
            Bursts = finalBursts,
            Duration = sw.Elapsed
        };
    }

    /// <summary>
    /// Instantly re-applies burst grouping, selection policies, optional sharpness gate, and manual Keep/Skip overrides
    /// on already-evaluated photos without re-decoding RAW files.
    /// </summary>
    public static SessionReport ReGroupAndSelect(
        SessionReport existing,
        BurstGroupingOptions burstOptions,
        SelectionOptions selectionOptions,
        double? minPrimaryRawScore = null,
        IReadOnlyDictionary<string, bool>? manualOverrides = null,
        IReadOnlyDictionary<string, (double Weight, bool IsRequiredGate, bool Enabled, double? MinRawScore)>? criterionOverrides = null)
    {
        var adjusted = new List<ImageEvaluation>(existing.Evaluations.Count);

        foreach (var eval in existing.Evaluations)
        {
            if (eval.Error is not null)
            {
                adjusted.Add(eval);
                continue;
            }

            bool passedAll = true;
            double weightedSum = 0;
            double totalWeight = 0;
            var updatedCriteria = new Dictionary<string, CriterionResult>(StringComparer.OrdinalIgnoreCase);

            foreach (var (id, res) in eval.CriteriaResults)
            {
                double weight = 1.0;
                bool isGate = true;
                bool enabled = true;
                double? minRaw = null;

                if (criterionOverrides is not null && criterionOverrides.TryGetValue(id, out var cfg))
                {
                    weight = cfg.Weight;
                    isGate = cfg.IsRequiredGate;
                    enabled = cfg.Enabled;
                    minRaw = cfg.MinRawScore;
                }

                if (!minRaw.HasValue && minPrimaryRawScore.HasValue &&
                    string.Equals(id, SharpnessCriterion.CriterionIdentifier, StringComparison.OrdinalIgnoreCase))
                {
                    minRaw = minPrimaryRawScore.Value;
                }

                bool passed = !minRaw.HasValue || res.RawScore >= minRaw.Value;
                var nextRes = passed == res.Passed ? res : res with { Passed = passed };
                updatedCriteria[id] = nextRes;

                if (!enabled)
                {
                    continue;
                }

                if (isGate && !passed)
                {
                    passedAll = false;
                }

                if (weight > 0)
                {
                    weightedSum += Math.Clamp(nextRes.NormalizedScore, 0, 1) * weight;
                    totalWeight += weight;
                }
            }

            double composite = totalWeight > 0 ? weightedSum / totalWeight : eval.CompositeScore;

            adjusted.Add(eval with
            {
                CriteriaResults = updatedCriteria,
                CompositeScore = composite,
                PassedAllGates = passedAll
            });
        }

        var bursts = BurstGrouper.Group(adjusted, burstOptions);
        var (finalBursts, finalEvaluations) = SelectionEngine.Apply(bursts, selectionOptions);

        if (manualOverrides is { Count: > 0 })
        {
            var patchedBursts = new List<BurstGroup>(finalBursts.Count);
            var patchedEvals = new List<ImageEvaluation>(finalEvaluations.Count);

            foreach (var b in finalBursts)
            {
                var items = new List<ImageEvaluation>(b.Evaluations.Count);
                foreach (var e in b.Evaluations)
                {
                    if (manualOverrides.TryGetValue(e.Asset.Id, out bool keep))
                    {
                        var patched = e with
                        {
                            Selected = keep,
                            SelectionReason = keep ? "Manual override: Keep" : "Manual override: Skip"
                        };
                        items.Add(patched);
                        patchedEvals.Add(patched);
                    }
                    else
                    {
                        items.Add(e);
                        patchedEvals.Add(e);
                    }
                }
                patchedBursts.Add(b with { Evaluations = items });
            }

            finalBursts = patchedBursts;
            finalEvaluations = patchedEvals
                .OrderBy(e => e.BurstId)
                .ThenBy(e => e.RankInBurst)
                .ToList();
        }

        return existing with
        {
            Bursts = finalBursts,
            Evaluations = finalEvaluations
        };
    }

    /// <summary>
    /// Re-evaluates a single already-decoded image (for example, after dragging the AF target box or adjusting halo)
    /// while preserving existing metadata such as capture timestamp and perceptual hash.
    /// </summary>
    public ImageEvaluation EvaluateDecoded(
        ImageEvaluation existing,
        DecodedImage decodedImage,
        IReadOnlyList<FocusRegion>? overrideFocusRegions = null)
    {
        var meta = existing.Metadata ?? decodedImage.Metadata;
        if (overrideFocusRegions is not null)
        {
            meta = meta with { FocusRegions = overrideFocusRegions };
        }

        var patchedImage = DecodedImage.FromLuminance(
            decodedImage.Width,
            decodedImage.Height,
            decodedImage.Luminance,
            meta,
            decodedImage.SourceFilePath,
            decodedImage.Rgb8);

        var context = new CriterionContext
        {
            Asset = existing.Asset,
            Image = patchedImage
        };

        return _pipeline.Evaluate(context) with
        {
            PerceptualHash = existing.PerceptualHash
        };
    }

    /// <summary>
    /// Replaces one or more evaluations in a session report and re-runs grouping/selection instantly.
    /// </summary>
    public static SessionReport ReplaceEvaluations(
        SessionReport existing,
        IReadOnlyDictionary<string, ImageEvaluation> replacements,
        BurstGroupingOptions burstOptions,
        SelectionOptions selectionOptions,
        double? minPrimaryRawScore = null,
        IReadOnlyDictionary<string, bool>? manualOverrides = null,
        IReadOnlyDictionary<string, (double Weight, bool IsRequiredGate, bool Enabled, double? MinRawScore)>? criterionOverrides = null)
    {
        var merged = existing.Evaluations
            .Select(e => replacements.TryGetValue(e.Asset.Id, out var rep) ? rep : e)
            .ToList();

        return ReGroupAndSelect(
            existing with { Evaluations = merged },
            burstOptions,
            selectionOptions,
            minPrimaryRawScore,
            manualOverrides,
            criterionOverrides);
    }
}
