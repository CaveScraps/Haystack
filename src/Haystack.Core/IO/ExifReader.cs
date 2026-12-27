using System.Globalization;
using Haystack.Core.Models;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace Haystack.Core.IO;

/// <summary>
/// Reads EXIF metadata directly from RAW files (including sub-second capture timestamps when present).
/// </summary>
public static class ExifReader
{
    private static readonly IReadOnlyList<IFocusRegionProvider> FocusProviders =
    [
        new CanonFocusRegionProvider()
    ];

    private static readonly string[] ExifDateFormats =
    [
        "yyyy:MM:dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss"
    ];

    public static PhotoMetadata Read(PhotoAsset asset, PhotoMetadata? fallback = null)
    {
        PhotoMetadata? exif = TryReadFile(asset.RawPath);
        var chosen = Merge(exif, fallback);

        if (chosen.CapturedAt is not null)
        {
            return chosen;
        }

        // Last-resort filesystem timestamp
        if (File.Exists(asset.RawPath))
        {
            var info = new FileInfo(asset.RawPath);
            var ts = info.LastWriteTimeUtc <= info.CreationTimeUtc ? info.LastWriteTimeUtc : info.CreationTimeUtc;
            return chosen with
            {
                CapturedAt = new DateTimeOffset(ts, TimeSpan.Zero),
                HasSubSecondTimestamp = true,
                TimestampSource = "FileTime"
            };
        }

        return chosen;
    }

    public static PhotoMetadata? TryReadFile(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var directories = ImageMetadataReader.ReadMetadata(path);
            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();

            DateTimeOffset? capturedAt = null;
            bool hasSubSec = false;
            string tsSource = "Unknown";

            var dateRaw = subIfd?.GetDescription(ExifDirectoryBase.TagDateTimeOriginal)
                ?? subIfd?.GetDescription(ExifDirectoryBase.TagDateTimeDigitized)
                ?? ifd0?.GetDescription(ExifDirectoryBase.TagDateTime);

            if (!string.IsNullOrWhiteSpace(dateRaw) &&
                DateTime.TryParseExact(
                    dateRaw.Trim(),
                    ExifDateFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out var dt))
            {
                var subSecRaw = subIfd?.GetString(ExifDirectoryBase.TagSubsecondTimeOriginal)
                    ?? subIfd?.GetString(ExifDirectoryBase.TagSubsecondTimeDigitized)
                    ?? subIfd?.GetString(ExifDirectoryBase.TagSubsecondTime);

                if (TryParseSubSeconds(subSecRaw, out var fraction))
                {
                    dt = dt.Add(fraction);
                    hasSubSec = true;
                }

                var offsetRaw = subIfd?.GetString(ExifDirectoryBase.TagTimeZoneOriginal)
                    ?? subIfd?.GetString(ExifDirectoryBase.TagTimeZoneDigitized)
                    ?? subIfd?.GetString(ExifDirectoryBase.TagTimeZone);

                if (TryParseOffset(offsetRaw, out var offset))
                {
                    capturedAt = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), offset);
                }
                else
                {
                    capturedAt = new DateTimeOffset(dt);
                }

                tsSource = hasSubSec ? "EXIF+SubSec" : "EXIF";
            }

            int orientation = 1;
            if (ifd0 is not null && ifd0.ContainsTag(ExifDirectoryBase.TagOrientation))
            {
                try
                {
                    orientation = ifd0.GetInt32(ExifDirectoryBase.TagOrientation);
                }
                catch
                {
                    orientation = 1;
                }
            }

            IReadOnlyList<FocusRegion> focusRegions = [];
            foreach (var provider in FocusProviders)
            {
                var found = provider.ReadRegions(directories, orientation);
                if (found.Count > 0)
                {
                    focusRegions = found;
                    break;
                }
            }

            return new PhotoMetadata
            {
                CapturedAt = capturedAt,
                HasSubSecondTimestamp = hasSubSec,
                TimestampSource = tsSource,
                CameraMake = NullIfBlank(ifd0?.GetString(ExifDirectoryBase.TagMake)),
                CameraModel = NullIfBlank(ifd0?.GetString(ExifDirectoryBase.TagModel)),
                LensModel = NullIfBlank(subIfd?.GetString(ExifDirectoryBase.TagLensModel)),
                Iso = ReadDouble(subIfd, ExifDirectoryBase.TagIsoEquivalent),
                ShutterSpeedSeconds = ReadDouble(subIfd, ExifDirectoryBase.TagExposureTime),
                ApertureFNumber = ReadDouble(subIfd, ExifDirectoryBase.TagFNumber),
                FocalLengthMm = ReadDouble(subIfd, ExifDirectoryBase.TagFocalLength),
                Orientation = orientation,
                FocusRegions = focusRegions
            };
        }
        catch
        {
            return null;
        }
    }

    private static PhotoMetadata Merge(PhotoMetadata? exif, PhotoMetadata? fallback)
    {
        var bestTimestamp = SelectBestTimestamp(exif, fallback);

        return new PhotoMetadata
        {
            CapturedAt = bestTimestamp.CapturedAt,
            HasSubSecondTimestamp = bestTimestamp.HasSubSec,
            TimestampSource = bestTimestamp.Source,
            CameraMake = exif?.CameraMake ?? fallback?.CameraMake,
            CameraModel = exif?.CameraModel ?? fallback?.CameraModel,
            LensModel = exif?.LensModel ?? fallback?.LensModel,
            Iso = exif?.Iso ?? fallback?.Iso,
            ShutterSpeedSeconds = exif?.ShutterSpeedSeconds ?? fallback?.ShutterSpeedSeconds,
            ApertureFNumber = exif?.ApertureFNumber ?? fallback?.ApertureFNumber,
            FocalLengthMm = exif?.FocalLengthMm ?? fallback?.FocalLengthMm,
            Width = fallback?.Width ?? exif?.Width ?? 0,
            Height = fallback?.Height ?? exif?.Height ?? 0,
            Orientation = exif?.Orientation ?? fallback?.Orientation ?? 1,
            FocusRegions = exif is { FocusRegions.Count: > 0 } ? exif.FocusRegions : (fallback?.FocusRegions ?? []),
            DecodeSource = fallback?.DecodeSource ?? "Unknown"
        };
    }

    private static (DateTimeOffset? CapturedAt, bool HasSubSec, string Source) SelectBestTimestamp(
        PhotoMetadata? exif, PhotoMetadata? fallback)
    {
        if (exif?.CapturedAt is not null)
        {
            return (exif.CapturedAt, exif.HasSubSecondTimestamp, exif.TimestampSource);
        }

        if (fallback?.CapturedAt is not null)
        {
            return (fallback.CapturedAt, fallback.HasSubSecondTimestamp, fallback.TimestampSource);
        }

        return (null, false, "Unknown");
    }

    private static bool TryParseSubSeconds(string? raw, out TimeSpan fraction)
    {
        fraction = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var digits = new string(raw.Trim().TakeWhile(char.IsDigit).ToArray());
        if (digits.Length == 0)
        {
            return false;
        }

        if (double.TryParse("0." + digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            fraction = TimeSpan.FromSeconds(seconds);
            return true;
        }

        return false;
    }

    private static bool TryParseOffset(string? raw, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var s = raw.Trim();
        if (s.Equals("Z", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var sign = 1;
        if (s[0] == '+')
        {
            s = s[1..];
        }
        else if (s[0] == '-')
        {
            sign = -1;
            s = s[1..];
        }
        else
        {
            return false;
        }

        if (TimeSpan.TryParseExact(s, @"hh\:mm", CultureInfo.InvariantCulture, out var parsed))
        {
            offset = sign < 0 ? -parsed : parsed;
            return true;
        }

        return false;
    }

    private static double? ReadDouble(MetadataExtractor.Directory? dir, int tag)
    {
        if (dir is null || !dir.ContainsTag(tag))
        {
            return null;
        }

        try
        {
            return dir.GetDouble(tag);
        }
        catch
        {
            return null;
        }
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
