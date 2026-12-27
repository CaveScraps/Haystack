using System.Globalization;
using Haystack.Core.Criteria;
using Haystack.Core.IO;
using Haystack.Core.Models;
using Haystack.Core.Processing;
using Spectre.Console;

namespace Haystack.Cli;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        if (args.Contains("--list-criteria"))
        {
            PrintCriteria();
            return 0;
        }

        CliConfig config;
        try
        {
            config = ParseArgs(args);
        }
        catch (ArgumentException ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            AnsiConsole.MarkupLine("Run with [cyan]--help[/] for usage.");
            return 1;
        }

        if (!Directory.Exists(config.InputDirectory))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Directory not found: {Markup.Escape(config.InputDirectory)}");
            return 1;
        }

        var libRawVer = RawImageLoader.TryGetLibRawVersion();
        AnsiConsole.MarkupLine($"[bold cyan]Haystack[/] — Bulk RAW burst sharpness selector");
        AnsiConsole.MarkupLine($"  Input:      [white]{Markup.Escape(Path.GetFullPath(config.InputDirectory))}[/]");
        AnsiConsole.MarkupLine($"  Decode:     [white]{config.DecodeMode}[/] (LibRaw: {(libRawVer ?? "[yellow]unavailable[/]")})");
        AnsiConsole.MarkupLine($"  Burst mode: [white]{config.BurstMode}[/] (gap: {config.BurstGapSeconds:F2}s, max dHash dist: {config.MaxHashDistance}) | Top/burst: [white]{(config.TopPerBurst > 0 ? config.TopPerBurst.ToString() : "all passing")}[/]");

        if (config.MinSharpness.HasValue)
        {
            AnsiConsole.MarkupLine($"  Min score:  [white]{config.MinSharpness.Value:F1}[/]");
        }

        if (config.MinBurstRelativePct.HasValue)
        {
            AnsiConsole.MarkupLine($"  Burst tie:  [white]>= {config.MinBurstRelativePct.Value:F1}% of best[/]");
        }

        AnsiConsole.WriteLine();

        var pipeline = new CriterionPipeline
        {
            PrimaryCriterionId = SharpnessCriterion.CriterionIdentifier
        };

        pipeline.Add(
            new SharpnessCriterion(new SharpnessOptions
            {
                GridColumns = config.GridColumns,
                GridRows = config.GridRows,
                TopTileFraction = config.TopTileFraction,
                SuppressNoise = !config.NoDenoise,
                CenterBias = config.CenterBias,
                MinRawScore = config.MinSharpness
            }),
            weight: 1.0,
            isRequiredGate: true);

        var sessionOptions = new SessionOptions
        {
            Discovery = new DiscoveryOptions
            {
                Recursive = !config.NoRecursive
            },
            Decode = new DecodeOptions
            {
                Mode = config.DecodeMode,
                MaxDimension = config.MaxDimension
            },
            BurstGrouping = new BurstGroupingOptions
            {
                Mode = config.BurstMode,
                MaxGap = config.BurstGapSeconds > 0 ? TimeSpan.FromSeconds(config.BurstGapSeconds) : TimeSpan.Zero,
                MaxHashDistance = config.MaxHashDistance
            },
            Selection = new SelectionOptions
            {
                TopPerBurst = config.TopPerBurst,
                MinBurstRelativeFraction = config.MinBurstRelativePct.HasValue
                    ? config.MinBurstRelativePct.Value / 100.0
                    : null
            },
            MaxDegreeOfParallelism = config.Threads
        };

        var analyzer = new SessionAnalyzer(pipeline);
        var assets = AssetDiscovery.Discover(config.InputDirectory, sessionOptions.Discovery);

        if (assets.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No supported RAW files found.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine($"Found [bold]{assets.Count}[/] RAW file(s).");

        SessionReport report;

        if (!Console.IsOutputRedirected)
        {
            report = AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new SpinnerColumn())
                .Start(ctx =>
                {
                    var task = ctx.AddTask("Analyzing RAW files", maxValue: assets.Count);
                    var progress = new Progress<AnalysisProgress>(p =>
                    {
                        task.Value = p.Completed;
                        task.Description = $"Analyzing [grey]{Markup.Escape(p.CurrentFile)}[/]";
                    });

                    return analyzer.AnalyzeAssets(Path.GetFullPath(config.InputDirectory), assets, sessionOptions, progress);
                });
        }
        else
        {
            report = analyzer.AnalyzeAssets(Path.GetFullPath(config.InputDirectory), assets, sessionOptions);
        }

        AnsiConsole.WriteLine();
        PrintResultsTable(report, config.ShowAll);
        PrintSummary(report);

        if (!string.IsNullOrWhiteSpace(config.JsonPath))
        {
            ResultExporter.WriteJson(report, config.JsonPath);
            AnsiConsole.MarkupLine($"[green]Saved JSON report:[/] {Markup.Escape(Path.GetFullPath(config.JsonPath))}");
        }

        if (!string.IsNullOrWhiteSpace(config.CsvPath))
        {
            ResultExporter.WriteCsv(report, config.CsvPath);
            AnsiConsole.MarkupLine($"[green]Saved CSV report:[/]  {Markup.Escape(Path.GetFullPath(config.CsvPath))}");
        }

        if (!string.IsNullOrWhiteSpace(config.CopyToDirectory))
        {
            int copied = ResultExporter.CopySelected(report, config.CopyToDirectory, config.PreserveStructure, overwrite: true);
            AnsiConsole.MarkupLine($"[green]Copied {copied} RAW file(s)[/] to {Markup.Escape(Path.GetFullPath(config.CopyToDirectory))}");
        }

        if (config.WriteXmp)
        {
            int xmpCount = ResultExporter.WriteXmpSidecars(report, new XmpOptions
            {
                SelectedRating = config.XmpRating,
                SelectedLabel = "Green"
            });
            AnsiConsole.MarkupLine($"[green]Wrote {xmpCount} XMP sidecar(s)[/] (rating={config.XmpRating}, label=Green)");
        }

        return report.ErrorCount > 0 && report.SelectedCount == 0 ? 2 : 0;
    }

    private static void PrintResultsTable(SessionReport report, bool showAll)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("File")
            .AddColumn("Burst")
            .AddColumn(new TableColumn("Sharpness").RightAligned())
            .AddColumn(new TableColumn("Rel%").RightAligned())
            .AddColumn(new TableColumn("dHash").RightAligned())
            .AddColumn("Status")
            .AddColumn("Reason");

        var rows = showAll
            ? report.Evaluations
            : report.Evaluations.Take(60).ToList();

        foreach (var e in rows)
        {
            string status = e.Error is not null
                ? "[red]ERR[/]"
                : e.Selected
                    ? "[green bold]KEEP[/]"
                    : "[grey]skip[/]";

            string rel = e.Error is not null ? "-" : $"{e.BurstRelativeScore * 100:F0}%";
            string sharp = e.Error is not null ? "-" : $"{e.PrimaryRawScore:F1}";
            string hashDist = e.HashDistanceFromPrevious?.ToString(CultureInfo.InvariantCulture) ?? "-";

            table.AddRow(
                Markup.Escape(e.Asset.BaseName),
                $"#{e.BurstId} ({e.RankInBurst})",
                sharp,
                rel,
                hashDist,
                status,
                Markup.Escape(e.SelectionReason));
        }

        AnsiConsole.Write(table);

        if (!showAll && report.Evaluations.Count > rows.Count)
        {
            AnsiConsole.MarkupLine($"[grey]Showing {rows.Count} of {report.Evaluations.Count} RAW files. Use --show-all or --csv/--json for full output.[/]");
        }
    }

    private static void PrintSummary(SessionReport report)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(
            $"Done in [bold]{report.Duration.TotalSeconds:F2}s[/] — " +
            $"[green bold]{report.SelectedCount}[/] selected / [bold]{report.TotalAssets}[/] RAW file(s) across [bold]{report.Bursts.Count}[/] burst(s)" +
            (report.ErrorCount > 0 ? $" | [red]{report.ErrorCount} error(s)[/]" : ""));
    }

    private static void PrintCriteria()
    {
        var registry = CriterionRegistry.CreateDefault();
        AnsiConsole.MarkupLine("[bold cyan]Registered selection criteria:[/]");
        foreach (var id in registry.RegisteredIds)
        {
            var c = registry.Create(id);
            AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(c.Id)}[/] ({Markup.Escape(c.DisplayName)}) — {Markup.Escape(c.Description)}");
        }
    }

    private static void PrintHelp()
    {
        AnsiConsole.WriteLine("""
            Haystack — Bulk RAW burst photo sharpness selector

            USAGE:
              haystack <input-dir> [options]

            OPTIONS:
              --decode <mode>        RAW decode mode: raw-half (default), raw-full
              --burst-mode <mode>    Burst grouping: hybrid (default), time, visual, off
              --burst-gap <sec>      Max seconds between frames in one burst (default: 2.0)
              --hash-distance <n>    Max 64-bit dHash distance for same burst (default: 12; 0-64)
              --top <n>              Keep top N frames per burst (default: 1; 0 = all passing)
              --min-score <val>      Minimum raw sharpness score gate (optional)
              --min-burst-pct <pct>  Also keep frames >= pct% of best in burst (e.g. 92)
              --center-bias <0..1>   Gently favor center region (default: 0)
              --grid <CxR>           Tile grid for regional focus (default: 12x8)
              --top-tiles <0..1>     Fraction of sharpest tiles averaged (default: 0.10)
              --no-denoise           Disable 3x3 binomial pre-filter before Laplacian
              --max-dim <px>         Optional max dimension after decoding (default: 0 = native)
              --threads <n>          Parallel worker count (default: auto, max 8)
              --no-recursive         Do not scan subdirectories
              --json <file>          Write full JSON report
              --csv <file>           Write CSV report
              --copy-to <dir>        Copy selected RAW files to destination folder
              --preserve-structure   Keep relative subfolder paths when copying
              --xmp                  Write non-destructive XMP sidecars for selected shots
              --xmp-rating <1..5>    Star rating for XMP sidecars (default: 5)
              --show-all             Display every photo in the console table
              --list-criteria        List registered modular selection criteria
              -h, --help             Show this help message
            """);
    }

    private static CliConfig ParseArgs(string[] args)
    {
        string? inputDir = null;
        var cfg = new CliConfig();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                if (inputDir is not null)
                {
                    throw new ArgumentException($"Unexpected positional argument: '{arg}'");
                }
                inputDir = arg;
                continue;
            }

            switch (arg.ToLowerInvariant())
            {
                case "--decode":
                    cfg = cfg with { DecodeMode = ParseDecodeMode(RequireValue(args, ref i, arg)) };
                    break;
                case "--burst-mode":
                    cfg = cfg with { BurstMode = ParseBurstMode(RequireValue(args, ref i, arg)) };
                    break;
                case "--burst-gap":
                    cfg = cfg with { BurstGapSeconds = ParseDouble(RequireValue(args, ref i, arg), arg, 0) };
                    break;
                case "--hash-distance":
                    cfg = cfg with { MaxHashDistance = ParseInt(RequireValue(args, ref i, arg), arg, 0, 64) };
                    break;
                case "--top":
                    cfg = cfg with { TopPerBurst = ParseInt(RequireValue(args, ref i, arg), arg, 0) };
                    break;
                case "--min-score":
                    cfg = cfg with { MinSharpness = ParseDouble(RequireValue(args, ref i, arg), arg, 0) };
                    break;
                case "--min-burst-pct":
                    cfg = cfg with { MinBurstRelativePct = ParseDouble(RequireValue(args, ref i, arg), arg, 0, 100) };
                    break;
                case "--center-bias":
                    cfg = cfg with { CenterBias = ParseDouble(RequireValue(args, ref i, arg), arg, 0, 1) };
                    break;
                case "--grid":
                    var (cols, rows) = ParseGrid(RequireValue(args, ref i, arg));
                    cfg = cfg with { GridColumns = cols, GridRows = rows };
                    break;
                case "--top-tiles":
                    cfg = cfg with { TopTileFraction = ParseDouble(RequireValue(args, ref i, arg), arg, 0.01, 1.0) };
                    break;
                case "--no-denoise":
                    cfg = cfg with { NoDenoise = true };
                    break;
                case "--max-dim":
                    cfg = cfg with { MaxDimension = ParseInt(RequireValue(args, ref i, arg), arg, 0) };
                    break;
                case "--threads":
                    cfg = cfg with { Threads = ParseInt(RequireValue(args, ref i, arg), arg, 1, 64) };
                    break;
                case "--no-recursive":
                    cfg = cfg with { NoRecursive = true };
                    break;
                case "--json":
                    cfg = cfg with { JsonPath = RequireValue(args, ref i, arg) };
                    break;
                case "--csv":
                    cfg = cfg with { CsvPath = RequireValue(args, ref i, arg) };
                    break;
                case "--copy-to":
                    cfg = cfg with { CopyToDirectory = RequireValue(args, ref i, arg) };
                    break;
                case "--preserve-structure":
                    cfg = cfg with { PreserveStructure = true };
                    break;
                case "--xmp":
                    cfg = cfg with { WriteXmp = true };
                    break;
                case "--xmp-rating":
                    cfg = cfg with { XmpRating = ParseInt(RequireValue(args, ref i, arg), arg, 0, 5) };
                    break;
                case "--show-all":
                    cfg = cfg with { ShowAll = true };
                    break;
                default:
                    throw new ArgumentException($"Unknown option: '{arg}'");
            }
        }

        if (string.IsNullOrWhiteSpace(inputDir))
        {
            throw new ArgumentException("Missing required <input-dir> argument.");
        }

        return cfg with { InputDirectory = inputDir };
    }

    private static string RequireValue(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length)
        {
            throw new ArgumentException($"Option '{flag}' requires a value.");
        }
        return args[++i];
    }

    private static DecodeMode ParseDecodeMode(string value) => value.ToLowerInvariant() switch
    {
        "raw-half" or "half" => DecodeMode.RawHalfSize,
        "raw-full" or "full" => DecodeMode.RawFullSize,
        _ => throw new ArgumentException($"Invalid decode mode '{value}'. Expected: raw-half, raw-full.")
    };

    private static BurstGroupingMode ParseBurstMode(string value) => value.ToLowerInvariant() switch
    {
        "hybrid" => BurstGroupingMode.Hybrid,
        "time" => BurstGroupingMode.Time,
        "visual" => BurstGroupingMode.Visual,
        "off" or "none" => BurstGroupingMode.Off,
        _ => throw new ArgumentException($"Invalid burst mode '{value}'. Expected: hybrid, time, visual, off.")
    };

    private static int ParseInt(string value, string flag, int min, int max = int.MaxValue)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
        {
            throw new ArgumentException($"Invalid value '{value}' for {flag}.");
        }
        return n;
    }

    private static double ParseDouble(string value, string flag, double min, double max = double.MaxValue)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || d < min || d > max)
        {
            throw new ArgumentException($"Invalid value '{value}' for {flag}.");
        }
        return d;
    }

    private static (int Cols, int Rows) ParseGrid(string value)
    {
        var parts = value.Split('x', 'X');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cols) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rows) ||
            cols < 1 || rows < 1)
        {
            throw new ArgumentException($"Invalid grid '{value}'. Expected format like 12x8.");
        }
        return (cols, rows);
    }

    private sealed record CliConfig
    {
        public string InputDirectory { get; init; } = "";
        public DecodeMode DecodeMode { get; init; } = DecodeMode.RawHalfSize;
        public BurstGroupingMode BurstMode { get; init; } = BurstGroupingMode.Hybrid;
        public double BurstGapSeconds { get; init; } = 2.0;
        public int MaxHashDistance { get; init; } = 12;
        public int TopPerBurst { get; init; } = 1;
        public double? MinSharpness { get; init; }
        public double? MinBurstRelativePct { get; init; }
        public double CenterBias { get; init; } = 0.0;
        public int GridColumns { get; init; } = 12;
        public int GridRows { get; init; } = 8;
        public double TopTileFraction { get; init; } = 0.10;
        public bool NoDenoise { get; init; }
        public int MaxDimension { get; init; }
        public int Threads { get; init; }
        public bool NoRecursive { get; init; }
        public string? JsonPath { get; init; }
        public string? CsvPath { get; init; }
        public string? CopyToDirectory { get; init; }
        public bool PreserveStructure { get; init; }
        public bool WriteXmp { get; init; }
        public int XmpRating { get; init; } = 5;
        public bool ShowAll { get; init; }
    }
}
