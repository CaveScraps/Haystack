using Haystack.Core.Criteria;
using Haystack.Core.IO;
using Haystack.Core.Models;

namespace Haystack.Tests;

public sealed class FocusRegionTests
{
    [Fact]
    public void ParseAfInfo2_DecodesCanonEosR7LayoutCorrectly()
    {
        // Minimal AFInfo2 layout matching Canon EOS R7: NumAFPoints=2, ValidAFPoints=2, 6960x4640.
        int numPoints = 2;
        int wordsPerMask = 1;
        var arr = new int[8 + (numPoints * 4) + (wordsPerMask * 3)];
        arr[0] = arr.Length * 2;
        arr[1] = 22; // AFAreaMode
        arr[2] = numPoints;
        arr[3] = 2;
        arr[4] = 6960;
        arr[5] = 4640;
        arr[6] = 6960;
        arr[7] = 4640;

        // Widths, Heights, X, Y (point 0 active at (-968, +644) size 304x304; point 1 inactive)
        arr[8] = 304; arr[9] = 200;
        arr[10] = 304; arr[11] = 200;
        arr[12] = unchecked((ushort)(short)-968); arr[13] = 500;
        arr[14] = 644; arr[15] = 0;

        // Bitmask: only point 0 in focus and selected
        arr[16] = 0b01;
        arr[17] = 0b01;

        var regions = CanonFocusRegionProvider.ParseAfInfo2(arr, exifOrientation: 1);

        Assert.Single(regions);
        var r = regions[0];
        Assert.True(r.IsInFocus);
        Assert.True(r.IsSelected);
        Assert.Equal("Canon AFInfo2", r.Source);
        Assert.InRange(r.CenterX, 0.360, 0.362);
        Assert.InRange(r.CenterY, 0.360, 0.362);
        Assert.InRange(r.Width, 0.043, 0.045);
        Assert.InRange(r.Height, 0.065, 0.067);
    }

    [Fact]
    public void ApplyExifOrientation_TransformsPortraitRotationsCorrectly()
    {
        var r = new FocusRegion
        {
            CenterX = 0.2,
            CenterY = 0.3,
            Width = 0.1,
            Height = 0.2
        };

        var rot90Cw = r.ApplyExifOrientation(6);
        Assert.Equal(0.7, rot90Cw.CenterX, precision: 6);
        Assert.Equal(0.2, rot90Cw.CenterY, precision: 6);
        Assert.Equal(0.2, rot90Cw.Width, precision: 6);
        Assert.Equal(0.1, rot90Cw.Height, precision: 6);

        var rot180 = r.ApplyExifOrientation(3);
        Assert.Equal(0.8, rot180.CenterX, precision: 6);
        Assert.Equal(0.7, rot180.CenterY, precision: 6);

        var rot270Cw = r.ApplyExifOrientation(8);
        Assert.Equal(0.3, rot270Cw.CenterX, precision: 6);
        Assert.Equal(0.8, rot270Cw.CenterY, precision: 6);
    }

    [Fact]
    public void SharpnessCriterion_AutoFocusRegion_IgnoresSharpDecoyOutsideAfBox()
    {
        // Build two frames with a razor-sharp decoy in the top-left corner,
        // while the AF box sits on the bottom-right subject patch (sharp vs blurred).
        var afBox = new FocusRegion
        {
            CenterX = 0.78,
            CenterY = 0.72,
            Width = 0.18,
            Height = 0.22,
            IsInFocus = true,
            IsSelected = true,
            Source = "Canon AFInfo2"
        };

        var sharpSubject = CreateSceneWithDecoyAndSubject(subjectBlurred: false, afBox);
        var blurredSubject = CreateSceneWithDecoyAndSubject(subjectBlurred: true, afBox);

        var afCriterion = new SharpnessCriterion(new SharpnessOptions
        {
            ScoringMode = SharpnessScoringMode.AutoFocusRegion,
            FocusRegionPadding = 0.10,
            IncludeTileMap = true
        });

        var sharpRes = afCriterion.Evaluate(sharpSubject);
        var blurRes = afCriterion.Evaluate(blurredSubject);

        Assert.Equal(1.0, sharpRes.Metrics["focus_region_used"]);
        Assert.Equal(1.0, blurRes.Metrics["focus_region_used"]);
        Assert.True(sharpRes.RawScore > blurRes.RawScore * 4.0,
            $"Expected sharp AF subject ({sharpRes.RawScore:F1}) to far exceed blurred AF subject ({blurRes.RawScore:F1}) despite sharp decoy.");
        Assert.IsType<SharpnessTileMap>(sharpRes.Details);
    }

    [Fact]
    public void SharpnessCriterion_AutoFocusRegion_FallsBackToTopTilesWhenNoRegions()
    {
        var img = TestImageFactory.CreateSharpPattern(240, 180);
        var ctx = new CriterionContext
        {
            Asset = new PhotoAsset { Id = "a", RawPath = "a.cr3", BaseName = "a", DirectoryPath = "." },
            Image = img
        };

        var res = new SharpnessCriterion(new SharpnessOptions
        {
            ScoringMode = SharpnessScoringMode.AutoFocusRegion
        }).Evaluate(ctx);

        Assert.Equal(0.0, res.Metrics["focus_region_used"]);
        Assert.True(res.RawScore > 0);
    }

    [Fact]
    public void SharpnessCriterion_FocusRegionHalo_CapturesNearbyDetailAndIgnoresFarDetail()
    {
        // Put a sharp patch just to the right of the AF box (inside halo=0.75, outside halo=0.0).
        int w = 320, h = 240;
        var baseImg = TestImageFactory.CreateLocalizedSharpPatch(w, h, centerX: 196, centerY: 120, patchSize: 36);
        var afBox = new FocusRegion
        {
            CenterX = 0.45, // x=144, box spans ~120..168
            CenterY = 0.50,
            Width = 0.15,
            Height = 0.20,
            IsInFocus = true,
            IsSelected = true,
            Source = "Canon AFInfo2"
        };

        var ctx = new CriterionContext
        {
            Asset = new PhotoAsset { Id = "h", RawPath = "h.cr3", BaseName = "h", DirectoryPath = "." },
            Image = DecodedImage.FromLuminance(w, h, baseImg.Luminance, new PhotoMetadata { Width = w, Height = h, FocusRegions = [afBox] })
        };

        var strict = new SharpnessCriterion(new SharpnessOptions
        {
            ScoringMode = SharpnessScoringMode.AutoFocusRegion,
            FocusRegionPadding = 0.0,
            FocusRegionHalo = 0.0
        }).Evaluate(ctx);

        var withHalo = new SharpnessCriterion(new SharpnessOptions
        {
            ScoringMode = SharpnessScoringMode.AutoFocusRegion,
            FocusRegionPadding = 0.0,
            FocusRegionHalo = 0.75
        }).Evaluate(ctx);

        Assert.Equal(0.0, strict.RawScore, precision: 4);
        Assert.True(withHalo.RawScore > 20.0, $"Expected halo to capture nearby sharp detail, got {withHalo.RawScore:F2}.");
        Assert.Equal(0.75, withHalo.Metrics["focus_region_halo"]);
    }

    [Fact]
    public void SessionAnalyzer_MoveFocusTargetAndReplaceEvaluations_UpdatesBurstWinner()
    {
        // Shot 1 has sharp patch on LEFT (x=70), Shot 2 has sharp patch on RIGHT (x=250).
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var img1 = TestImageFactory.CreateLocalizedSharpPatch(320, 240, centerX: 70, centerY: 120, patchSize: 60);
        var img2 = TestImageFactory.CreateLocalizedSharpPatch(320, 240, centerX: 250, centerY: 120, patchSize: 60);

        var leftBox = new FocusRegion { CenterX = 70 / 320.0, CenterY = 0.5, Width = 0.16, Height = 0.20, IsInFocus = true, IsSelected = true, Source = "Canon AFInfo2" };
        var rightBox = leftBox with { CenterX = 250 / 320.0, Source = "Manual target" };

        var pipeline = new Haystack.Core.Criteria.CriterionPipeline()
            .Add(new SharpnessCriterion(new SharpnessOptions { FocusRegionHalo = 0.5 }));
        var analyzer = new Haystack.Core.Processing.SessionAnalyzer(pipeline);

        var d1 = DecodedImage.FromLuminance(320, 240, img1.Luminance, new PhotoMetadata { Width = 320, Height = 240, CapturedAt = t0, FocusRegions = [leftBox] });
        var d2 = DecodedImage.FromLuminance(320, 240, img2.Luminance, new PhotoMetadata { Width = 320, Height = 240, CapturedAt = t0.AddMilliseconds(200), FocusRegions = [leftBox] });

        var eval1 = analyzer.EvaluateDecoded(new ImageEvaluation
        {
            Asset = new PhotoAsset { Id = "1", RawPath = "1.CR3", BaseName = "1", DirectoryPath = "d" },
            Metadata = d1.Metadata
        }, d1);

        var eval2 = analyzer.EvaluateDecoded(new ImageEvaluation
        {
            Asset = new PhotoAsset { Id = "2", RawPath = "2.CR3", BaseName = "2", DirectoryPath = "d" },
            Metadata = d2.Metadata
        }, d2);

        var initialBursts = Haystack.Core.Processing.BurstGrouper.Group([eval1, eval2], new Haystack.Core.Processing.BurstGroupingOptions { Mode = Haystack.Core.Processing.BurstGroupingMode.Time });
        var (b0, e0) = Haystack.Core.Processing.SelectionEngine.Apply(initialBursts);
        var report = new SessionReport { InputDirectory = "d", AnalyzedAt = t0, Bursts = b0, Evaluations = e0 };
        Assert.Equal("1", report.Evaluations.Single(e => e.Selected).Asset.BaseName);

        // Now move the target box to the RIGHT on both shots -> Shot 2 should win!
        var r1 = analyzer.EvaluateDecoded(eval1, d1, [rightBox]);
        var r2 = analyzer.EvaluateDecoded(eval2, d2, [rightBox]);
        var updated = Haystack.Core.Processing.SessionAnalyzer.ReplaceEvaluations(
            report,
            new Dictionary<string, ImageEvaluation> { ["1"] = r1, ["2"] = r2 },
            new Haystack.Core.Processing.BurstGroupingOptions { Mode = Haystack.Core.Processing.BurstGroupingMode.Time },
            new Haystack.Core.Processing.SelectionOptions { TopPerBurst = 1 });

        Assert.Equal("2", updated.Evaluations.Single(e => e.Selected).Asset.BaseName);
    }

    private static CriterionContext CreateSceneWithDecoyAndSubject(bool subjectBlurred, FocusRegion afBox)
    {
        int w = 320, h = 240;
        var baseImg = TestImageFactory.CreateLocalizedSharpPatch(w, h, centerX: 48, centerY: 44, patchSize: 60);
        var lum = (float[])baseImg.Luminance.Clone();

        // Add subject patch inside the AF box
        var subjectPatch = TestImageFactory.CreateSharpPattern(60, 56, cellSize: 3);
        if (subjectBlurred)
        {
            subjectPatch = TestImageFactory.BoxBlur(subjectPatch, radius: 3, passes: 2);
        }

        int sx0 = (int)(afBox.CenterX * w) - 30;
        int sy0 = (int)(afBox.CenterY * h) - 28;
        for (int y = 0; y < 56; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                lum[((sy0 + y) * w) + (sx0 + x)] = subjectPatch.GetLuminance(x, y);
            }
        }

        var meta = new PhotoMetadata
        {
            Width = w,
            Height = h,
            FocusRegions = [afBox]
        };

        return new CriterionContext
        {
            Asset = new PhotoAsset { Id = "t", RawPath = "t.cr3", BaseName = "t", DirectoryPath = "." },
            Image = DecodedImage.FromLuminance(w, h, lum, meta)
        };
    }
}
