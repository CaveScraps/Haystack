using Haystack.Core.Models;
using Sdcb.LibRaw;

namespace Haystack.Core.IO;

public sealed record RawPreviewData
{
    public required byte[] Bytes { get; init; }
    public required bool IsJpeg { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Bits { get; init; }
    public int Channels { get; init; }
}

/// <summary>
/// Extracts camera-embedded preview thumbnails directly from RAW files via LibRaw
/// for fast UI filmstrip and loupe rendering without affecting RAW-based scoring.
/// </summary>
public static class RawPreviewExtractor
{
    public static RawPreviewData? TryExtractPreview(string rawPath)
    {
        if (!File.Exists(rawPath))
        {
            return null;
        }

        try
        {
            using var ctx = RawContext.OpenFile(rawPath);
            ctx.UnpackThumbnail(0);
            using var thumb = ctx.MakeDcrawMemoryThumbnail();

            if (thumb.ImageType == ProcessedImageType.Jpeg)
            {
                return new RawPreviewData
                {
                    Bytes = thumb.AsSpan<byte>().ToArray(),
                    IsJpeg = true,
                    Width = thumb.Width,
                    Height = thumb.Height,
                    Bits = 8,
                    Channels = 3
                };
            }

            if (thumb.ImageType == ProcessedImageType.Bitmap)
            {
                return new RawPreviewData
                {
                    Bytes = thumb.AsSpan<byte>().ToArray(),
                    IsJpeg = false,
                    Width = thumb.Width,
                    Height = thumb.Height,
                    Bits = thumb.Bits,
                    Channels = thumb.Channels
                };
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
