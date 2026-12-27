using Haystack.Core.Criteria;
using Haystack.Core.Models;

namespace Haystack.Tests;

public sealed class SharpnessCriterionTests
{
    [Fact]
    public void CrispImage_ScoresMuchHigherThanBlurredImage()
    {
        var sharp = TestImageFactory.CreateSharpPattern(320, 240);
        var blurred = TestImageFactory.BoxBlur(sharp, radius: 3, passes: 2);

        var criterion = new SharpnessCriterion();
        var sharpRes = criterion.Evaluate(MakeContext(sharp));
        var blurRes = criterion.Evaluate(MakeContext(blurred));

        Assert.True(sharpRes.RawScore > blurRes.RawScore * 5.0,
            $"Expected sharp ({sharpRes.RawScore:F2}) to far exceed blurred ({blurRes.RawScore:F2}).");
        Assert.True(sharpRes.NormalizedScore > blurRes.NormalizedScore);
        Assert.True(sharpRes.Metrics["peak_laplacian"] > blurRes.Metrics["peak_laplacian"]);
        Assert.True(sharpRes.Metrics["peak_tenengrad"] > blurRes.Metrics["peak_tenengrad"]);
    }

    [Fact]
    public void ShallowDofSubject_BeatsWholeFrameSoftShot_ViaRegionalTopTiles()
    {
        // Only a small subject region (~12% area) has sharp texture; rest is creamy uniform bokeh.
        var sharpSubject = TestImageFactory.CreateShallowDofScene(360, 240, subjectBlurPasses: 0);
        var softSubject = TestImageFactory.CreateShallowDofScene(360, 240, subjectBlurPasses: 2);

        var criterion = new SharpnessCriterion(new SharpnessOptions
        {
            GridColumns = 12,
            GridRows = 8,
            TopTileFraction = 0.10
        });

        var sharpRes = criterion.Evaluate(MakeContext(sharpSubject));
        var softRes = criterion.Evaluate(MakeContext(softSubject));

        Assert.True(sharpRes.RawScore > softRes.RawScore * 3.0,
            $"Expected sharp subject ({sharpRes.RawScore:F2}) to strongly beat soft subject ({softRes.RawScore:F2}).");
        Assert.True(sharpRes.Metrics["subject_to_frame_ratio"] > 2.0,
            $"Expected localized sharp subject to have high subject-to-frame ratio, got {sharpRes.Metrics["subject_to_frame_ratio"]:F2}.");
    }

    [Fact]
    public void FlatUniformImage_ScoresZero()
    {
        var flat = DecodedImage.FromLuminance(128, 96, Enumerable.Repeat(0.5f, 128 * 96).ToArray());
        var criterion = new SharpnessCriterion(new SharpnessOptions { MinRawScore = 1.0 });

        var res = criterion.Evaluate(MakeContext(flat));

        Assert.Equal(0.0, res.RawScore, precision: 6);
        Assert.Equal(0.0, res.NormalizedScore, precision: 6);
        Assert.False(res.Passed);
    }

    [Fact]
    public void ThresholdGate_RespectsMinRawScore()
    {
        var sharp = TestImageFactory.CreateSharpPattern(240, 180);
        var blurred = TestImageFactory.BoxBlur(sharp, radius: 4, passes: 2);

        var probe = new SharpnessCriterion();
        double sharpScore = probe.Evaluate(MakeContext(sharp)).RawScore;
        double blurScore = probe.Evaluate(MakeContext(blurred)).RawScore;
        double threshold = (sharpScore + blurScore) / 2.0;

        var gated = new SharpnessCriterion(new SharpnessOptions { MinRawScore = threshold });
        Assert.True(gated.Evaluate(MakeContext(sharp)).Passed);
        Assert.False(gated.Evaluate(MakeContext(blurred)).Passed);
    }

    [Fact]
    public void CenterBias_PrefersCenteredSharpSubjectOverCornerSubject()
    {
        var centered = TestImageFactory.CreateLocalizedSharpPatch(360, 240, centerX: 180, centerY: 120, patchSize: 48);
        var corner = TestImageFactory.CreateLocalizedSharpPatch(360, 240, centerX: 30, centerY: 30, patchSize: 48);

        var neutral = new SharpnessCriterion(new SharpnessOptions { CenterBias = 0.0 });
        var biased = new SharpnessCriterion(new SharpnessOptions { CenterBias = 0.9 });

        double neutralRatio = neutral.Evaluate(MakeContext(centered)).RawScore /
                              neutral.Evaluate(MakeContext(corner)).RawScore;
        double biasedRatio = biased.Evaluate(MakeContext(centered)).RawScore /
                             biased.Evaluate(MakeContext(corner)).RawScore;

        Assert.True(biasedRatio > neutralRatio * 1.3,
            $"Expected center bias to raise centered/corner ratio ({biasedRatio:F2} vs {neutralRatio:F2}).");
    }

    [Fact]
    public void IncludeTileMap_PopulatesSharpnessTileMapOnlyWhenEnabled()
    {
        var scene = TestImageFactory.CreateShallowDofScene(240, 160, subjectBlurPasses: 0);

        var withoutMap = new SharpnessCriterion(new SharpnessOptions { IncludeTileMap = false }).Evaluate(MakeContext(scene));
        Assert.Null(withoutMap.Details);

        var withMap = new SharpnessCriterion(new SharpnessOptions { IncludeTileMap = true, GridColumns = 6, GridRows = 4 }).Evaluate(MakeContext(scene));
        var map = Assert.IsType<SharpnessTileMap>(withMap.Details);
        Assert.Equal(6, map.Columns);
        Assert.Equal(4, map.Rows);
        Assert.Equal(24, map.TileScores.Length);
        Assert.Equal(24, map.IsTopTile.Length);
        Assert.Contains(map.IsTopTile, b => b);
    }

    private static CriterionContext MakeContext(DecodedImage img) => new()
    {
        Asset = new PhotoAsset
        {
            Id = "test",
            RawPath = "test.cr3",
            BaseName = "test",
            DirectoryPath = "."
        },
        Image = img
    };
}

internal static class TestImageFactory
{
    public static DecodedImage CreateSharpPattern(int width, int height, int cellSize = 6)
    {
        var lum = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool white = ((x / cellSize) + (y / cellSize)) % 2 == 0;
                lum[(y * width) + x] = white ? 0.92f : 0.08f;
            }
        }
        return DecodedImage.FromLuminance(width, height, lum);
    }

    public static DecodedImage CreateSceneGradient(int width, int height, bool flipHorizontal)
    {
        var lum = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float nx = x / (float)(width - 1);
                float ny = y / (float)(height - 1);
                if (flipHorizontal) nx = 1f - nx;
                // Strictly monotonic horizontal ramp with slight vertical wave so flipping inverts all dHash bits.
                float v = (0.80f * nx) + (0.20f * ny);
                lum[(y * width) + x] = Math.Clamp(v, 0f, 1f);
            }
        }
        return DecodedImage.FromLuminance(width, height, lum);
    }

    public static DecodedImage CreateShallowDofScene(int width, int height, int subjectBlurPasses)
    {
        // Creamy gradient background
        var lum = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                lum[(y * width) + x] = 0.45f + (0.05f * (float)Math.Sin(x * 0.02)) + (0.05f * (float)Math.Cos(y * 0.03));
            }
        }

        // Small high-detail subject patch (approx 11% of frame area)
        int sx0 = width / 3;
        int sy0 = height / 3;
        int sw = width / 3;
        int sh = height / 3;
        var patch = CreateSharpPattern(sw, sh, cellSize: 4);
        if (subjectBlurPasses > 0)
        {
            patch = BoxBlur(patch, radius: 2, passes: subjectBlurPasses);
        }

        for (int y = 0; y < sh; y++)
        {
            for (int x = 0; x < sw; x++)
            {
                lum[((sy0 + y) * width) + (sx0 + x)] = patch.GetLuminance(x, y);
            }
        }

        return DecodedImage.FromLuminance(width, height, lum);
    }

    public static DecodedImage CreateLocalizedSharpPatch(int width, int height, int centerX, int centerY, int patchSize)
    {
        var lum = Enumerable.Repeat(0.5f, width * height).ToArray();
        int half = patchSize / 2;
        for (int y = Math.Max(0, centerY - half); y < Math.Min(height, centerY + half); y++)
        {
            for (int x = Math.Max(0, centerX - half); x < Math.Min(width, centerX + half); x++)
            {
                bool white = ((x / 3) + (y / 3)) % 2 == 0;
                lum[(y * width) + x] = white ? 0.95f : 0.05f;
            }
        }
        return DecodedImage.FromLuminance(width, height, lum);
    }

    public static DecodedImage BoxBlur(DecodedImage source, int radius, int passes)
    {
        var cur = (float[])source.Luminance.Clone();
        var next = new float[cur.Length];
        int w = source.Width;
        int h = source.Height;

        for (int p = 0; p < passes; p++)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float sum = 0;
                    int count = 0;
                    for (int ky = -radius; ky <= radius; ky++)
                    {
                        int sy = Math.Clamp(y + ky, 0, h - 1);
                        for (int kx = -radius; kx <= radius; kx++)
                        {
                            int sx = Math.Clamp(x + kx, 0, w - 1);
                            sum += cur[(sy * w) + sx];
                            count++;
                        }
                    }
                    next[(y * w) + x] = sum / count;
                }
            }
            (cur, next) = (next, cur);
        }

        return DecodedImage.FromLuminance(w, h, cur, source.Metadata, source.SourceFilePath);
    }
}
