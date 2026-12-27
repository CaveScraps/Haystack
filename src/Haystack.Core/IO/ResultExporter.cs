using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Haystack.Core.Models;

namespace Haystack.Core.IO;

public sealed record XmpOptions
{
    public int SelectedRating { get; init; } = 5;
    public string? SelectedLabel { get; init; } = "Green";
    public bool WriteUnselectedRating { get; init; } = false;
    public int UnselectedRating { get; init; } = 0;
}

public static class ResultExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly XNamespace XNs = "adobe:ns:meta/";
    private static readonly XNamespace RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace XmpNs = "http://ns.adobe.com/xap/1.0/";

    public static void WriteJson(SessionReport report, string outputPath)
    {
        EnsureParentDirectory(outputPath);

        var payload = new
        {
            report.InputDirectory,
            report.AnalyzedAt,
            DurationSeconds = Math.Round(report.Duration.TotalSeconds, 3),
            report.TotalAssets,
            report.SelectedCount,
            report.ErrorCount,
            BurstCount = report.Bursts.Count,
            Bursts = report.Bursts.Select(b => new
            {
                b.BurstId,
                b.StartTime,
                b.EndTime,
                FrameCount = b.Evaluations.Count,
                b.SelectedCount,
                BestRawScore = Math.Round(b.BestRawScore, 3),
                BestCompositeScore = Math.Round(b.BestCompositeScore, 4)
            }),
            Evaluations = report.Evaluations.Select(e => new
            {
                e.Asset.BaseName,
                e.Asset.RawPath,
                e.Asset.FilenameSequence,
                e.BurstId,
                e.RankInBurst,
                e.Selected,
                e.SelectionReason,
                e.PassedAllGates,
                CompositeScore = Math.Round(e.CompositeScore, 4),
                PrimaryRawScore = Math.Round(e.PrimaryRawScore, 3),
                BurstRelativeScore = Math.Round(e.BurstRelativeScore, 4),
                PerceptualHash = e.PerceptualHash?.ToString("x16", CultureInfo.InvariantCulture),
                e.HashDistanceFromPrevious,
                CapturedAt = e.Metadata?.CapturedAt,
                TimestampSource = e.Metadata?.TimestampSource,
                DecodeSource = e.Metadata?.DecodeSource,
                CameraModel = e.Metadata?.CameraModel,
                Iso = e.Metadata?.Iso,
                ShutterSpeedSeconds = e.Metadata?.ShutterSpeedSeconds,
                ApertureFNumber = e.Metadata?.ApertureFNumber,
                FocalLengthMm = e.Metadata?.FocalLengthMm,
                ElapsedMs = Math.Round(e.ElapsedMs, 1),
                e.Error,
                Criteria = e.CriteriaResults.Values.Select(c => new
                {
                    c.CriterionId,
                    c.DisplayName,
                    RawScore = Math.Round(c.RawScore, 3),
                    NormalizedScore = Math.Round(c.NormalizedScore, 4),
                    c.Passed,
                    c.Summary,
                    Metrics = c.Metrics.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 4))
                })
            })
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        File.WriteAllText(outputPath, json, Encoding.UTF8);
    }

    public static void WriteCsv(SessionReport report, string outputPath)
    {
        EnsureParentDirectory(outputPath);

        var criterionIds = report.Evaluations
            .SelectMany(e => e.CriteriaResults.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        var headers = new List<string>
        {
            "BaseName",
            "Selected",
            "BurstId",
            "RankInBurst",
            "BurstRelativePct",
            "CompositeScore",
            "PrimaryRawScore",
            "PassedAllGates",
            "HashDistPrev",
            "CapturedAt",
            "TimestampSource",
            "DecodeSource",
            "RawPath",
            "CameraModel",
            "ISO",
            "ShutterSec",
            "Aperture",
            "FocalLengthMm",
            "Reason",
            "Error"
        };

        foreach (var id in criterionIds)
        {
            headers.Add($"{id}_raw");
            headers.Add($"{id}_norm");
            headers.Add($"{id}_passed");
        }

        sb.AppendLine(string.Join(",", headers.Select(EscapeCsv)));

        foreach (var e in report.Evaluations)
        {
            var row = new List<string>
            {
                e.Asset.BaseName,
                e.Selected ? "true" : "false",
                e.BurstId.ToString(CultureInfo.InvariantCulture),
                e.RankInBurst.ToString(CultureInfo.InvariantCulture),
                (e.BurstRelativeScore * 100.0).ToString("F1", CultureInfo.InvariantCulture),
                e.CompositeScore.ToString("F4", CultureInfo.InvariantCulture),
                e.PrimaryRawScore.ToString("F3", CultureInfo.InvariantCulture),
                e.PassedAllGates ? "true" : "false",
                e.HashDistanceFromPrevious?.ToString(CultureInfo.InvariantCulture) ?? "",
                e.Metadata?.CapturedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
                e.Metadata?.TimestampSource ?? "",
                e.Metadata?.DecodeSource ?? "",
                e.Asset.RawPath,
                e.Metadata?.CameraModel ?? "",
                e.Metadata?.Iso?.ToString("F0", CultureInfo.InvariantCulture) ?? "",
                e.Metadata?.ShutterSpeedSeconds?.ToString("G4", CultureInfo.InvariantCulture) ?? "",
                e.Metadata?.ApertureFNumber?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                e.Metadata?.FocalLengthMm?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                e.SelectionReason,
                e.Error ?? ""
            };

            foreach (var id in criterionIds)
            {
                if (e.CriteriaResults.TryGetValue(id, out var res))
                {
                    row.Add(res.RawScore.ToString("F3", CultureInfo.InvariantCulture));
                    row.Add(res.NormalizedScore.ToString("F4", CultureInfo.InvariantCulture));
                    row.Add(res.Passed ? "true" : "false");
                }
                else
                {
                    row.Add("");
                    row.Add("");
                    row.Add("");
                }
            }

            sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
        }

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }

    /// <summary>
    /// Non-destructively copies selected RAW files to a destination folder.
    /// </summary>
    public static int CopySelected(SessionReport report, string destinationDirectory, bool preserveSubdirectories = false, bool overwrite = false)
    {
        Directory.CreateDirectory(destinationDirectory);
        int copiedFiles = 0;

        foreach (var eval in report.Evaluations.Where(e => e.Selected))
        {
            var sourceFile = eval.Asset.RawPath;
            if (!File.Exists(sourceFile))
            {
                continue;
            }

            string targetPath;
            if (preserveSubdirectories)
            {
                var relative = Path.GetRelativePath(report.InputDirectory, sourceFile);
                targetPath = Path.Combine(destinationDirectory, relative);
            }
            else
            {
                targetPath = Path.Combine(destinationDirectory, Path.GetFileName(sourceFile));
            }

            EnsureParentDirectory(targetPath);
            File.Copy(sourceFile, targetPath, overwrite);
            copiedFiles++;
        }

        return copiedFiles;
    }

    /// <summary>
    /// Writes Adobe/Lightroom/Darktable/Bridge-compatible XMP sidecar files next to RAW files without altering originals.
    /// Updates existing sidecar rating/label in-place if one already exists.
    /// </summary>
    public static int WriteXmpSidecars(SessionReport report, XmpOptions? options = null)
    {
        options ??= new XmpOptions();
        int written = 0;

        foreach (var eval in report.Evaluations)
        {
            if (!eval.Selected && !options.WriteUnselectedRating)
            {
                continue;
            }

            var xmpPath = Path.ChangeExtension(eval.Asset.RawPath, ".xmp");
            var rating = eval.Selected ? options.SelectedRating : options.UnselectedRating;
            var label = eval.Selected ? options.SelectedLabel : null;

            WriteOrUpdateXmp(xmpPath, rating, label);
            written++;
        }

        return written;
    }

    private static void WriteOrUpdateXmp(string xmpPath, int rating, string? label)
    {
        XDocument doc;
        XElement? description;

        if (File.Exists(xmpPath))
        {
            doc = XDocument.Load(xmpPath);
            description = doc.Descendants(RdfNs + "Description").FirstOrDefault();
            if (description is null)
            {
                var rdf = doc.Descendants(RdfNs + "RDF").FirstOrDefault();
                if (rdf is null)
                {
                    (doc, description) = CreateNewXmpDocument();
                }
                else
                {
                    description = new XElement(RdfNs + "Description",
                        new XAttribute(RdfNs + "about", ""),
                        new XAttribute(XNamespace.Xmlns + "xmp", XmpNs.NamespaceName));
                    rdf.Add(description);
                }
            }
        }
        else
        {
            (doc, description) = CreateNewXmpDocument();
        }

        description.SetAttributeValue(XmpNs + "Rating", rating.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(label))
        {
            description.SetAttributeValue(XmpNs + "Label", label);
        }

        EnsureParentDirectory(xmpPath);
        doc.Save(xmpPath);
    }

    private static (XDocument Doc, XElement Description) CreateNewXmpDocument()
    {
        var description = new XElement(RdfNs + "Description",
            new XAttribute(RdfNs + "about", ""),
            new XAttribute(XNamespace.Xmlns + "xmp", XmpNs.NamespaceName));

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(XNs + "xmpmeta",
                new XAttribute(XNamespace.Xmlns + "x", XNs.NamespaceName),
                new XElement(RdfNs + "RDF",
                    new XAttribute(XNamespace.Xmlns + "rdf", RdfNs.NamespaceName),
                    description)));

        return (doc, description);
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}
