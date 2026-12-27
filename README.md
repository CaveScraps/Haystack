# Haystack

Bulk photo culling tool for burst sessions, built in **.NET 10** with native **Canon RAW (`.CR2` / `.CR3`)** decoding via LibRaw and a modular criteria pipeline so new selection rules can be added cleanly.

## Features

- **RAW-only pipeline**: Decodes `.CR3`, `.CR2`, `.CRW`, `.DNG`, `.NEF`, `.ARW`, `.RAF`, `.ORF`, `.RW2`, `.PEF`, `.SRW` directly via `Sdcb.LibRaw` (LibRaw 0.21.1). Non-RAW files (such as companion JPEGs) are ignored.
  - Default mode (`raw-half`) uses super-pixel half-size 16-bit decoding: fast, low memory, no demosaic zipper artifacts, and `NoAutoBright = true` so exposure scaling stays consistent across burst frames.
  - Also supports `raw-full` (AHD full-resolution demosaic).
- **Shallow-DOF / Bokeh-aware sharpness**: Combines tiled **Variance of Laplacian** and **Tenengrad (Sobel gradient energy)** across a configurable grid (default `12x8`) and averages the sharpest top 10% tiles. A crisp subject eye against creamy bokeh still scores high.
  - Includes a subtle 3x3 binomial pre-filter (toggleable via `--no-denoise`) to reduce high-ISO noise inflation.
- **Smart burst grouping (`hybrid`, `time`, `visual`, `off`)**:
  - `hybrid` (default): Orders by EXIF capture timestamp (using trailing filename sequence numbers like `IMG_0042` to break whole-second ties) and groups frames that are both within `--burst-gap` seconds **and** visually similar via a fast 64-bit perceptual difference hash (`dHash`, Hamming distance <= `--hash-distance`). If you pan to a different subject inside the same second, it cleanly splits the burst!
  - `visual`: Groups purely by perceptual similarity (`dHash`), ordered by filename sequence — ideal when timestamps are missing or unreliable.
  - `time`: Groups strictly by capture timestamp gap (with filename sequence tie-breaking).
  - `off`: Evaluates every RAW file independently.
- **Modular criteria architecture**: Implement `IImageCriterion` and add it to `CriterionPipeline` with custom weights, hard pass/fail gates, and optional threshold overrides. Criteria share per-image derived buffers through `CriterionContext.GetOrCreate(...)`.
- **Non-destructive outputs**: Console table (including `dHash` distance from the previous frame for tuning), JSON report (`--json`), CSV report (`--csv`), copy selected RAW files (`--copy-to`), and Adobe/Lightroom/Darktable/Bridge-compatible XMP sidecars (`--xmp`).

## Usage

### Desktop GUI (Cross-platform Avalonia)

```powershell
dotnet run --project src/Haystack.App
```

Open a folder containing RAW files to scan, browse bursts, zoom/pan to 100%, toggle the sharpness tile heatmap (`H`), compare top burst frames side-by-side with synchronized zoom (`C`), apply manual Keep/Skip overrides (`P`/`Space` and `X`), tweak thresholds live without re-decoding, and export XMP sidecars / keepers / CSV / JSON.

### CLI

```powershell
# Analyze a session folder of Canon RAW bursts (hybrid time + visual grouping, keep sharpest 1 per burst)
dotnet run --project src/Haystack.Cli -- "D:\Photos\Session"

# Pure visual burst grouping (ignores timestamps, uses filename order + dHash similarity)
dotnet run --project src/Haystack.Cli -- "D:\Photos\Session" --burst-mode visual --hash-distance 12

# Keep top 2 per burst, plus near-ties >= 92% of the burst's sharpest frame,
# write non-destructive XMP sidecars (5 stars, Green label) and a CSV report
dotnet run --project src/Haystack.Cli -- "D:\Photos\Session" `
  --top 2 --min-burst-pct 92 --xmp --csv "D:\Photos\Session\report.csv"

# Copy selected RAW files to a separate folder
dotnet run --project src/Haystack.Cli -- "D:\Photos\Session" --copy-to "D:\Photos\Keepers"

# Use an absolute minimum sharpness gate with no burst cap
dotnet run --project src/Haystack.Cli -- "D:\Photos\Session" --top 0 --min-score 40
```

Run `dotnet run --project src/Haystack.Cli -- --help` for all options, or `--list-criteria` to view registered criteria.

## Adding a New Selection Criterion

1. Implement `IImageCriterion` in `Haystack.Core.Criteria`:

```csharp
public sealed class ExposureCriterion : IImageCriterion
{
    public string Id => "exposure";
    public string DisplayName => "Exposure";
    public string Description => "Rejects severely clipped highlights or crushed shadows.";
    public bool RequiresRgb => false;

    public CriterionResult Evaluate(CriterionContext context)
    {
        float[] lum = context.Image.Luminance;
        double clipped = lum.Count(p => p >= 0.99f) / (double)lum.Length;
        double norm = Math.Clamp(1.0 - (clipped * 5.0), 0.0, 1.0);
        return new CriterionResult
        {
            CriterionId = Id,
            DisplayName = DisplayName,
            RawScore = 1.0 - clipped,
            NormalizedScore = norm,
            Passed = clipped < 0.10,
            Summary = $"Clipped highlights: {clipped * 100:F1}%"
        };
    }
}
```

2. Add it to the pipeline (weighted composite score + optional hard gate):

```csharp
var pipeline = new CriterionPipeline()
    .Add(new SharpnessCriterion(), weight: 3.0, isRequiredGate: true)
    .Add(new ExposureCriterion(), weight: 1.0, isRequiredGate: true);
```

## Notes on Canon `.CR3` Compatibility

`Sdcb.LibRaw.runtime.win64` ships **LibRaw 0.21.1**, which supports `.CR2` and most `.CR3` bodies (e.g., EOS R, R5, R6, R7, R10, M50, 90D). Unsupported RAW files are reported cleanly as errors in the summary table and JSON/CSV reports without halting the batch.

## Tests

```powershell
dotnet test
```
