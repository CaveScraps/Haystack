using Haystack.Core.Models;

namespace Haystack.Core.Criteria;

public enum SharpnessScoringMode
{
    /// <summary>
    /// Score sharpness directly inside the camera's AF focus region(s) when available,
    /// falling back automatically to TopTiles when no AF metadata is present.
    /// </summary>
    AutoFocusRegion,

    /// <summary>
    /// Always score by averaging the sharpest top-N% tiles across the entire frame.
    /// </summary>
    TopTiles
}

public sealed record SharpnessOptions
{
    /// <summary>Controls whether camera AF focus regions are used when available.</summary>
    public SharpnessScoringMode ScoringMode { get; init; } = SharpnessScoringMode.AutoFocusRegion;

    /// <summary>
    /// Optional flat full-weight margin added around each side of a camera AF box
    /// before the smooth halo falloff begins (default 0.0 so solid box = 100% weight).
    /// </summary>
    public double FocusRegionPadding { get; init; } = 0.0;

    /// <summary>
    /// Smooth distance-weighted halo extending beyond the AF box edge (as a multiple of box width/height).
    /// Pixels inside the box have weight 1.0, tapering smoothly via raised-cosine to 0.0 at the outer halo edge.
    /// Set to 0.0 to score strictly inside the AF box with no surrounding context.
    /// </summary>
    public double FocusRegionHalo { get; init; } = 0.75;

    /// <summary>Number of horizontal tiles for regional focus scoring.</summary>
    public int GridColumns { get; init; } = 12;

    /// <summary>Number of vertical tiles for regional focus scoring.</summary>
    public int GridRows { get; init; } = 8;

    /// <summary>
    /// Fraction of highest-scoring tiles averaged for the subject/peak sharpness score.
    /// Small values (e.g. 0.08–0.15) handle shallow depth-of-field shots where only the subject is sharp.
    /// </summary>
    public double TopTileFraction { get; init; } = 0.10;

    /// <summary>Minimum number of tiles included in the peak average.</summary>
    public int MinTopTiles { get; init; } = 3;

    /// <summary>Weight given to Variance of Laplacian vs Tenengrad (0 = Tenengrad only, 1 = Laplacian only).</summary>
    public double LaplacianWeight { get; init; } = 0.55;

    /// <summary>
    /// Apply a subtle 3x3 binomial smoothing filter before computing edge derivatives
    /// so high-ISO sensor noise does not inflate sharpness scores.
    /// </summary>
    public bool SuppressNoise { get; init; } = true;

    /// <summary>
    /// Optional center bias in [0, 1]. 0 treats all regions equally; higher values gently favor center/rule-of-thirds subjects.
    /// </summary>
    public double CenterBias { get; init; } = 0.0;

    /// <summary>Optional minimum raw sharpness score to pass this criterion as a hard gate.</summary>
    public double? MinRawScore { get; init; }

    /// <summary>
    /// Half-saturation reference value for mapping raw score to (0, 1) via raw / (raw + ref).
    /// Higher reference spreads sharp DSLR/mirrorless RAW frames across the middle of the [0, 1] range.
    /// </summary>
    public double NormalizationReference { get; init; } = 80.0;

    /// <summary>
    /// When true, attaches a <see cref="SharpnessTileMap"/> to <see cref="CriterionResult.Details"/>
    /// for rendering focus heatmap overlays in the GUI.
    /// </summary>
    public bool IncludeTileMap { get; init; } = false;
}

/// <summary>
/// Per-tile sharpness scores returned when <see cref="SharpnessOptions.IncludeTileMap"/> is enabled.
/// </summary>
public sealed record SharpnessTileMap
{
    public required int Columns { get; init; }
    public required int Rows { get; init; }
    public required double[] TileScores { get; init; }
    public required bool[] IsTopTile { get; init; }
    public required double MaxScore { get; init; }
    public required double PeakScore { get; init; }
    public double FocusHalo { get; init; }
    public bool UsedFocusRegion { get; init; }
}

/// <summary>
/// Measures optical focus sharpness using regional (tiled) Variance of Laplacian and Tenengrad (Sobel gradient energy).
/// Regional top-tile aggregation avoids misclassifying tack-sharp shallow depth-of-field shots with bokeh backgrounds as blurry.
/// </summary>
public sealed class SharpnessCriterion : IImageCriterion
{
    public const string CriterionIdentifier = "sharpness";

    /// <summary>
    /// Conservative default minimum raw sharpness score for UI workflows.
    /// Tuned for AF-box + halo scoring on RAW frames (NoAutoBright), rejecting flat
    /// and severely out-of-focus shots while preserving low-contrast / shallow-DOF subjects.
    /// </summary>
    public const double DefaultMinRawScore = 1.5;

    private const string SmoothedLuminanceCacheKey = "haystack.luminance.smoothed3x3";
    private const double MetricScale = 10_000.0;

    public SharpnessOptions Options { get; }

    public SharpnessCriterion(SharpnessOptions? options = null)
    {
        Options = options ?? new SharpnessOptions();
    }

    public string Id => CriterionIdentifier;
    public string DisplayName => "Sharpness";
    public string Description => "Regional Variance of Laplacian + Tenengrad focus metric (bokeh/shallow-DOF aware).";
    public bool RequiresRgb => false;

    public CriterionResult Evaluate(CriterionContext context)
    {
        var image = context.Image;
        int width = image.Width;
        int height = image.Height;

        if (width < 4 || height < 4)
        {
            return new CriterionResult
            {
                CriterionId = Id,
                DisplayName = DisplayName,
                RawScore = 0,
                NormalizedScore = 0,
                Passed = !Options.MinRawScore.HasValue,
                Summary = "Image too small for sharpness analysis."
            };
        }

        // Reuse lightly smoothed luminance across criteria via the shared context cache.
        var lum = Options.SuppressNoise
            ? context.GetOrCreate(SmoothedLuminanceCacheKey, ctx => ApplyBinomial3x3(ctx.Image.Luminance, ctx.Image.Width, ctx.Image.Height))
            : image.Luminance;

        int cols = Math.Clamp(Options.GridColumns, 1, Math.Max(1, (width - 2) / 2));
        int rows = Math.Clamp(Options.GridRows, 1, Math.Max(1, (height - 2) / 2));
        int tileCount = cols * rows;

        var tileScores = new double[tileCount];
        var tileLaplacian = new double[tileCount];
        var tileTenengrad = new double[tileCount];

        double totalLapSum = 0;
        double totalLapSqSum = 0;
        double totalTenSum = 0;
        long totalPixels = 0;

        double lapWeight = Math.Clamp(Options.LaplacianWeight, 0.0, 1.0);
        double tenWeight = 1.0 - lapWeight;
        double centerBias = Math.Clamp(Options.CenterBias, 0.0, 1.0);

        int innerWidth = width - 2;
        int innerHeight = height - 2;

        for (int ty = 0; ty < rows; ty++)
        {
            int y0 = 1 + (int)((long)ty * innerHeight / rows);
            int y1 = 1 + (int)((long)(ty + 1) * innerHeight / rows);
            if (y1 <= y0) y1 = Math.Min(height - 1, y0 + 1);

            for (int tx = 0; tx < cols; tx++)
            {
                int x0 = 1 + (int)((long)tx * innerWidth / cols);
                int x1 = 1 + (int)((long)(tx + 1) * innerWidth / cols);
                if (x1 <= x0) x1 = Math.Min(width - 1, x0 + 1);

                double lapSum = 0;
                double lapSqSum = 0;
                double tenSum = 0;
                int count = 0;

                for (int y = y0; y < y1; y++)
                {
                    int row = y * width;
                    int rowUp = row - width;
                    int rowDown = row + width;

                    for (int x = x0; x < x1; x++)
                    {
                        float c = lum[row + x];
                        float l = lum[row + x - 1];
                        float r = lum[row + x + 1];
                        float u = lum[rowUp + x];
                        float d = lum[rowDown + x];

                        // Discrete 3x3 Laplacian: u + d + l + r - 4*c
                        double lap = (u + d + l + r) - (4.0 * c);
                        lapSum += lap;
                        lapSqSum += lap * lap;

                        // Sobel gradients for Tenengrad
                        float ul = lum[rowUp + x - 1];
                        float ur = lum[rowUp + x + 1];
                        float dl = lum[rowDown + x - 1];
                        float dr = lum[rowDown + x + 1];

                        double gx = (ur + (2.0 * r) + dr) - (ul + (2.0 * l) + dl);
                        double gy = (dl + (2.0 * d) + dr) - (ul + (2.0 * u) + ur);
                        // Divide by 16 to align gradient energy magnitude with Laplacian variance
                        tenSum += ((gx * gx) + (gy * gy)) * 0.0625;

                        count++;
                    }
                }

                int tIdx = (ty * cols) + tx;
                if (count > 0)
                {
                    double meanLap = lapSum / count;
                    double lapVar = Math.Max(0.0, (lapSqSum / count) - (meanLap * meanLap)) * MetricScale;
                    double tenMean = (tenSum / count) * MetricScale;

                    double combined = (lapVar * lapWeight) + (tenMean * tenWeight);

                    if (centerBias > 0)
                    {
                        double nx = ((tx + 0.5) / cols - 0.5) * 2.0; // -1..1
                        double ny = ((ty + 0.5) / rows - 0.5) * 2.0; // -1..1
                        double distSq = (nx * nx) + (ny * ny); // 0 center .. 2 corners
                        double weight = 1.0 - (centerBias * 0.5 * Math.Clamp(distSq / 2.0, 0.0, 1.0));
                        combined *= weight;
                    }

                    tileLaplacian[tIdx] = lapVar;
                    tileTenengrad[tIdx] = tenMean;
                    tileScores[tIdx] = combined;

                    totalLapSum += lapSum;
                    totalLapSqSum += lapSqSum;
                    totalTenSum += tenSum;
                    totalPixels += count;
                }
            }
        }

        double frameLapMean = totalPixels > 0 ? totalLapSum / totalPixels : 0;
        double frameLapVar = totalPixels > 0
            ? Math.Max(0.0, (totalLapSqSum / totalPixels) - (frameLapMean * frameLapMean)) * MetricScale
            : 0;
        double frameTenMean = totalPixels > 0 ? (totalTenSum / totalPixels) * MetricScale : 0;
        double frameCombined = (frameLapVar * lapWeight) + (frameTenMean * tenWeight);

        int topK = Math.Clamp(
            Math.Max(Options.MinTopTiles, (int)Math.Ceiling(tileCount * Math.Clamp(Options.TopTileFraction, 0.01, 1.0))),
            1,
            tileCount);

        var indices = Enumerable.Range(0, tileCount)
            .OrderByDescending(i => tileScores[i])
            .Take(topK)
            .ToArray();

        double peakLap = indices.Average(i => tileLaplacian[i]);
        double peakTen = indices.Average(i => tileTenengrad[i]);
        double peakCombined = indices.Average(i => tileScores[i]);
        double maxTile = tileScores[indices[0]];

        // When AutoFocusRegion is enabled and camera AF metadata exists, score directly at pixel resolution
        // inside the padded AF focus region(s) so background textures cannot hijack the score.
        IReadOnlyList<FocusRegion> activeAfRegions = [];
        bool usedFocusRegion = false;
        double finalScore = peakCombined;
        double finalLap = peakLap;
        double finalTen = peakTen;

        if (Options.ScoringMode == SharpnessScoringMode.AutoFocusRegion && context.Metadata.FocusRegions.Count > 0)
        {
            var allAf = context.Metadata.FocusRegions;
            activeAfRegions = allAf.Where(r => r.IsInFocus).ToList();
            if (activeAfRegions.Count == 0)
            {
                activeAfRegions = allAf.Where(r => r.IsSelected).ToList();
            }
            if (activeAfRegions.Count == 0)
            {
                activeAfRegions = allAf;
            }

            double pad = Math.Max(0.0, Options.FocusRegionPadding);
            double halo = Math.Max(0.0, Options.FocusRegionHalo);
            if (TryComputeWeightedRegionSharpness(lum, width, height, activeAfRegions, pad, halo, lapWeight, tenWeight, out double afLap, out double afTen, out double afCombined))
            {
                usedFocusRegion = true;
                finalLap = afLap;
                finalTen = afTen;
                finalScore = afCombined;
            }
        }

        double reference = Math.Max(1e-6, Options.NormalizationReference);
        double normalized = finalScore / (finalScore + reference);
        bool passed = !Options.MinRawScore.HasValue || finalScore >= Options.MinRawScore.Value;

        double subjectToFrameRatio = frameCombined > 1e-6 ? finalScore / frameCombined : 1.0;

        var metrics = new Dictionary<string, double>
        {
            ["peak_laplacian"] = finalLap,
            ["peak_tenengrad"] = finalTen,
            ["frame_laplacian"] = frameLapVar,
            ["frame_tenengrad"] = frameTenMean,
            ["max_tile_score"] = maxTile,
            ["subject_to_frame_ratio"] = subjectToFrameRatio,
            ["top_tile_count"] = topK,
            ["focus_region_used"] = usedFocusRegion ? 1.0 : 0.0,
            ["focus_region_count"] = activeAfRegions.Count,
            ["focus_region_halo"] = usedFocusRegion ? Math.Max(0.0, Options.FocusRegionHalo) : 0.0
        };

        string modeLabel = usedFocusRegion
            ? (Options.FocusRegionHalo > 0 ? "AF Box+Halo" : "AF Box")
            : "Top 10%";
        var summary = passed
            ? $"{modeLabel}={finalScore:F1} (Lap={finalLap:F1}, Ten={finalTen:F1}, Frame={frameCombined:F1})"
            : $"Below threshold ({finalScore:F1} < {Options.MinRawScore:F1})";

        SharpnessTileMap? tileMap = null;
        if (Options.IncludeTileMap)
        {
            var isTop = new bool[tileCount];
            if (usedFocusRegion)
            {
                double outerExpand = Math.Max(0.0, Options.FocusRegionPadding) + Math.Max(0.0, Options.FocusRegionHalo);
                var outerRegions = activeAfRegions.Select(r => r.WithPadding(outerExpand)).ToList();
                int marked = 0;
                for (int ty = 0; ty < rows; ty++)
                {
                    double tTop = ty / (double)rows;
                    double tBot = (ty + 1) / (double)rows;
                    for (int tx = 0; tx < cols; tx++)
                    {
                        double tLeft = tx / (double)cols;
                        double tRight = (tx + 1) / (double)cols;
                        if (outerRegions.Any(r => r.Right > tLeft && r.Left < tRight && r.Bottom > tTop && r.Top < tBot))
                        {
                            isTop[(ty * cols) + tx] = true;
                            marked++;
                        }
                    }
                }
                if (marked == 0)
                {
                    foreach (var idx in indices) isTop[idx] = true;
                }
            }
            else
            {
                foreach (var idx in indices)
                {
                    isTop[idx] = true;
                }
            }

            tileMap = new SharpnessTileMap
            {
                Columns = cols,
                Rows = rows,
                TileScores = tileScores,
                IsTopTile = isTop,
                MaxScore = maxTile,
                PeakScore = finalScore,
                FocusHalo = Math.Max(0.0, Options.FocusRegionHalo),
                UsedFocusRegion = usedFocusRegion
            };
        }

        return new CriterionResult
        {
            CriterionId = Id,
            DisplayName = DisplayName,
            RawScore = finalScore,
            NormalizedScore = Math.Clamp(normalized, 0.0, 1.0),
            Passed = passed,
            Metrics = metrics,
            Summary = summary,
            Details = tileMap
        };
    }

    private static bool TryComputeWeightedRegionSharpness(
        float[] lum,
        int width,
        int height,
        IReadOnlyList<FocusRegion> regions,
        double paddingFraction,
        double haloFraction,
        double lapWeight,
        double tenWeight,
        out double lapVar,
        out double tenMean,
        out double combined)
    {
        double wSum = 0;
        double wLapSum = 0;
        double wLapSqSum = 0;
        double wTenSum = 0;

        // Build core + outer bounds once per region with inverse squared halo extents.
        var expanded = new List<(FocusRegion Core, FocusRegion Outer, double InvHaloWSq, double InvHaloHSq)>(regions.Count);
        int unionX0 = width - 1;
        int unionX1 = 1;
        int unionY0 = height - 1;
        int unionY1 = 1;

        foreach (var r in regions)
        {
            var core = paddingFraction > 0 ? r.WithPadding(paddingFraction) : r;
            var outer = haloFraction > 0 ? core.WithPadding(haloFraction) : core;
            double haloW = core.Width * haloFraction;
            double haloH = core.Height * haloFraction;
            double invHaloWSq = haloW > 1e-6 ? 1.0 / (haloW * haloW) : 0.0;
            double invHaloHSq = haloH > 1e-6 ? 1.0 / (haloH * haloH) : 0.0;
            expanded.Add((core, outer, invHaloWSq, invHaloHSq));

            unionX0 = Math.Min(unionX0, Math.Clamp((int)Math.Floor(outer.Left * width), 1, width - 2));
            unionX1 = Math.Max(unionX1, Math.Clamp((int)Math.Ceiling(outer.Right * width), 2, width - 1));
            unionY0 = Math.Min(unionY0, Math.Clamp((int)Math.Floor(outer.Top * height), 1, height - 2));
            unionY1 = Math.Max(unionY1, Math.Clamp((int)Math.Ceiling(outer.Bottom * height), 2, height - 1));
        }

        if (unionX1 <= unionX0 || unionY1 <= unionY0)
        {
            lapVar = 0;
            tenMean = 0;
            combined = 0;
            return false;
        }

        double invW = 1.0 / width;
        double invH = 1.0 / height;

        for (int y = unionY0; y < unionY1; y++)
        {
            double ny = (y + 0.5) * invH;
            int row = y * width;
            int rowUp = row - width;
            int rowDown = row + width;

            for (int x = unionX0; x < unionX1; x++)
            {
                double nx = (x + 0.5) * invW;
                double weight = 0.0;

                for (int i = 0; i < expanded.Count; i++)
                {
                    var (core, outer, invHaloWSq, invHaloHSq) = expanded[i];
                    if (nx >= core.Left && nx <= core.Right && ny >= core.Top && ny <= core.Bottom)
                    {
                        weight = 1.0;
                        break;
                    }

                    if (haloFraction <= 0 || nx < outer.Left || nx > outer.Right || ny < outer.Top || ny > outer.Bottom)
                    {
                        continue;
                    }

                    double dx = nx < core.Left ? (core.Left - nx) : (nx > core.Right ? (nx - core.Right) : 0.0);
                    double dy = ny < core.Top ? (core.Top - ny) : (ny > core.Bottom ? (ny - core.Bottom) : 0.0);
                    double distSq = (dx * dx * invHaloWSq) + (dy * dy * invHaloHSq);

                    if (distSq < 1.0)
                    {
                        // Smooth biweight falloff (1 - d²)²: 1.0 at AF box edge, 0.0 with zero slope at halo boundary.
                        double t = 1.0 - distSq;
                        double w = t * t;
                        if (w > weight) weight = w;
                    }
                }

                if (weight <= 1e-4)
                {
                    continue;
                }

                float c = lum[row + x];
                float l = lum[row + x - 1];
                float rr = lum[row + x + 1];
                float u = lum[rowUp + x];
                float d = lum[rowDown + x];

                double lap = (u + d + l + rr) - (4.0 * c);

                float ul = lum[rowUp + x - 1];
                float ur = lum[rowUp + x + 1];
                float dl = lum[rowDown + x - 1];
                float dr = lum[rowDown + x + 1];

                double gx = (ur + (2.0 * rr) + dr) - (ul + (2.0 * l) + dl);
                double gy = (dl + (2.0 * d) + dr) - (ul + (2.0 * u) + ur);
                double ten = ((gx * gx) + (gy * gy)) * 0.0625;

                wSum += weight;
                wLapSum += weight * lap;
                wLapSqSum += weight * lap * lap;
                wTenSum += weight * ten;
            }
        }

        if (wSum <= 1e-6)
        {
            lapVar = 0;
            tenMean = 0;
            combined = 0;
            return false;
        }

        double meanLap = wLapSum / wSum;
        lapVar = Math.Max(0.0, (wLapSqSum / wSum) - (meanLap * meanLap)) * MetricScale;
        tenMean = (wTenSum / wSum) * MetricScale;
        combined = (lapVar * lapWeight) + (tenMean * tenWeight);
        return true;
    }

    private static float[] ApplyBinomial3x3(float[] src, int width, int height)
    {
        var dst = new float[src.Length];

        // Copy border row/col untouched
        Array.Copy(src, 0, dst, 0, width);
        Array.Copy(src, (height - 1) * width, dst, (height - 1) * width, width);

        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            int rowUp = row - width;
            int rowDown = row + width;

            dst[row] = src[row];
            dst[row + width - 1] = src[row + width - 1];

            for (int x = 1; x < width - 1; x++)
            {
                // [1 2 1; 2 4 2; 1 2 1] / 16
                float sum =
                    src[rowUp + x - 1] + (2f * src[rowUp + x]) + src[rowUp + x + 1] +
                    (2f * src[row + x - 1]) + (4f * src[row + x]) + (2f * src[row + x + 1]) +
                    src[rowDown + x - 1] + (2f * src[rowDown + x]) + src[rowDown + x + 1];

                dst[row + x] = sum * 0.0625f;
            }
        }

        return dst;
    }
}
