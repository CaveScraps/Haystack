namespace Haystack.Core.Models;

/// <summary>
/// Decoded image buffer exposed to image selection criteria.
/// Luminance values are normalized to [0, 1] in row-major order.
/// </summary>
public sealed class DecodedImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>Normalized perceived luminance buffer (length == Width * Height, values in [0, 1]).</summary>
    public required float[] Luminance { get; init; }

    /// <summary>Optional interleaved RGB buffer (8-bit, length == Width * Height * 3) for criteria needing color.</summary>
    public byte[]? Rgb8 { get; init; }

    /// <summary>Technical metadata describing capture settings and decode source.</summary>
    public required PhotoMetadata Metadata { get; init; }

    /// <summary>File path that was actually decoded to produce this buffer.</summary>
    public required string SourceFilePath { get; init; }

    public int PixelCount => Width * Height;

    public float GetLuminance(int x, int y) => Luminance[(y * Width) + x];

    public static DecodedImage FromLuminance(
        int width,
        int height,
        float[] luminance,
        PhotoMetadata? metadata = null,
        string sourceFilePath = "",
        byte[]? rgb8 = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (luminance.Length != width * height)
        {
            throw new ArgumentException($"Expected luminance length {width * height}, got {luminance.Length}.", nameof(luminance));
        }

        return new DecodedImage
        {
            Width = width,
            Height = height,
            Luminance = luminance,
            Rgb8 = rgb8,
            Metadata = metadata ?? new PhotoMetadata { Width = width, Height = height },
            SourceFilePath = sourceFilePath
        };
    }
}
