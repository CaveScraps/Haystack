using System.Numerics;
using Haystack.Core.Models;

namespace Haystack.Core.Processing;

/// <summary>
/// Fast 64-bit perceptual difference hash (dHash) computed from luminance for visual burst grouping.
/// Invariant to focus blur, mild sharpening, and small exposure changes.
/// </summary>
public static class PerceptualHash
{
    public const int HashWidth = 9;
    public const int HashHeight = 8;

    /// <summary>
    /// Computes a 64-bit dHash by downsampling the image to a 9x8 grid and comparing adjacent horizontal cells.
    /// </summary>
    public static ulong ComputeDifferenceHash(DecodedImage image)
    {
        int w = image.Width;
        int h = image.Height;
        var lum = image.Luminance;

        if (w < 2 || h < 2)
        {
            return 0UL;
        }

        // Compute cell means on a 9x8 grid using bounded sampling (at most 8x8 samples per cell)
        // so hashing stays in the tens-of-microseconds range even on large RAW buffers.
        Span<float> grid = stackalloc float[HashWidth * HashHeight];

        for (int gy = 0; gy < HashHeight; gy++)
        {
            int y0 = gy * h / HashHeight;
            int y1 = Math.Max(y0 + 1, (gy + 1) * h / HashHeight);
            int yStep = Math.Max(1, (y1 - y0) / 8);

            for (int gx = 0; gx < HashWidth; gx++)
            {
                int x0 = gx * w / HashWidth;
                int x1 = Math.Max(x0 + 1, (gx + 1) * w / HashWidth);
                int xStep = Math.Max(1, (x1 - x0) / 8);

                float sum = 0;
                int count = 0;

                for (int y = y0; y < y1; y += yStep)
                {
                    int row = y * w;
                    for (int x = x0; x < x1; x += xStep)
                    {
                        sum += lum[row + x];
                        count++;
                    }
                }

                grid[(gy * HashWidth) + gx] = count > 0 ? sum / count : 0f;
            }
        }

        ulong hash = 0;
        int bit = 0;
        for (int gy = 0; gy < HashHeight; gy++)
        {
            int row = gy * HashWidth;
            for (int gx = 0; gx < HashWidth - 1; gx++)
            {
                if (grid[row + gx] < grid[row + gx + 1])
                {
                    hash |= 1UL << bit;
                }
                bit++;
            }
        }

        return hash;
    }

    /// <summary>
    /// Number of differing bits between two 64-bit hashes (0 = identical framing, 64 = completely opposite).
    /// </summary>
    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
}
