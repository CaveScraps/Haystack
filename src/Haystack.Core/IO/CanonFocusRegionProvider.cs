using Haystack.Core.Models;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif.Makernotes;

namespace Haystack.Core.IO;

/// <summary>
/// Reads Canon AF focus rectangles from Canon MakerNote tag 0x0026 (AFInfoArray2).
/// Supports EOS R-series (.CR3) and DSLR (.CR2) bodies that write the standard AFInfo2 structure.
/// </summary>
public sealed class CanonFocusRegionProvider : IFocusRegionProvider
{
    public const string SourceLabel = "Canon AFInfo2";

    public string ProviderName => SourceLabel;

    public IReadOnlyList<FocusRegion> ReadRegions(IReadOnlyList<MetadataExtractor.Directory> directories, int exifOrientation)
    {
        var canon = directories.OfType<CanonMakernoteDirectory>().FirstOrDefault();
        if (canon is null)
        {
            return [];
        }

        int[]? arr;
        try
        {
            arr = canon.GetInt32Array(CanonMakernoteDirectory.TagAfInfoArray2);
        }
        catch
        {
            return [];
        }

        return ParseAfInfo2(arr, exifOrientation);
    }

    /// <summary>
    /// Parses a raw Canon AFInfo2 integer array into normalized upright <see cref="FocusRegion"/> values.
    /// </summary>
    public static IReadOnlyList<FocusRegion> ParseAfInfo2(int[]? arr, int exifOrientation = 1)
    {
        if (arr is null || arr.Length < 8)
        {
            return [];
        }

        int numPoints = arr[2];
        int validPoints = Math.Min(arr[3], numPoints);
        if (numPoints <= 0 || validPoints <= 0 || numPoints > 4096)
        {
            return [];
        }

        int afImgW = arr[6] > 0 ? arr[6] : arr[4];
        int afImgH = arr[7] > 0 ? arr[7] : arr[5];
        if (afImgW <= 0 || afImgH <= 0)
        {
            return [];
        }

        int wOff = 8;
        int hOff = wOff + numPoints;
        int xOff = hOff + numPoints;
        int yOff = xOff + numPoints;
        int bitOffset = yOff + numPoints;

        if (arr.Length < bitOffset)
        {
            return [];
        }

        int wordsPerMask = (numPoints + 15) / 16;
        bool hasInFocusMask = arr.Length >= bitOffset + wordsPerMask;
        bool hasSelectedMask = arr.Length >= bitOffset + (wordsPerMask * 2);

        var regions = new List<FocusRegion>();
        for (int p = 0; p < validPoints; p++)
        {
            bool inFocus = hasInFocusMask && IsBitSet(arr, bitOffset, p);
            bool selected = hasSelectedMask && IsBitSet(arr, bitOffset + wordsPerMask, p);

            // When bitmasks exist, keep only active AF points (in-focus or selected).
            if ((hasInFocusMask || hasSelectedMask) && !inFocus && !selected)
            {
                continue;
            }

            double pw = unchecked((short)arr[wOff + p]);
            double ph = unchecked((short)arr[hOff + p]);
            double px = unchecked((short)arr[xOff + p]);
            double py = unchecked((short)arr[yOff + p]);

            if (pw <= 0 || ph <= 0)
            {
                continue;
            }

            // Canon AFInfo2 coordinates are centered at (0, 0) with +Y pointing up.
            double cx = Math.Clamp((px / afImgW) + 0.5, 0.0, 1.0);
            double cy = Math.Clamp(0.5 - (py / afImgH), 0.0, 1.0);
            double nw = Math.Clamp(pw / afImgW, 0.0, 1.0);
            double nh = Math.Clamp(ph / afImgH, 0.0, 1.0);

            var region = new FocusRegion
            {
                CenterX = cx,
                CenterY = cy,
                Width = nw,
                Height = nh,
                IsInFocus = inFocus,
                IsSelected = selected,
                Source = SourceLabel
            }.ApplyExifOrientation(exifOrientation);

            regions.Add(region);
        }

        return regions;
    }

    private static bool IsBitSet(int[] arr, int maskStart, int pointIndex)
    {
        int wordIndex = maskStart + (pointIndex / 16);
        if (wordIndex >= arr.Length)
        {
            return false;
        }
        return (arr[wordIndex] & (1 << (pointIndex % 16))) != 0;
    }
}
