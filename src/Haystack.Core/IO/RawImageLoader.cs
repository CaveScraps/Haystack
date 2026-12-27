using Haystack.Core.Models;
using Sdcb.LibRaw;

namespace Haystack.Core.IO;

public enum DecodeMode
{
    /// <summary>Half-size super-pixel RAW decode (default): fast, no demosaic zipper artifacts.</summary>
    RawHalfSize,

    /// <summary>Full-resolution demosaiced RAW decode (AHD): maximum detail, slower and higher RAM.</summary>
    RawFullSize
}

public sealed record DecodeOptions
{
    public DecodeMode Mode { get; init; } = DecodeMode.RawHalfSize;

    /// <summary>Retain 8-bit interleaved RGB buffer for color/face criteria (off by default to save RAM).</summary>
    public bool IncludeRgbBuffer { get; init; } = false;

    /// <summary>Optional cap on the longest edge after decoding (0 = no downscaling).</summary>
    public int MaxDimension { get; init; } = 0;

    /// <summary>Use camera white balance multipliers (default true).</summary>
    public bool UseCameraWhiteBalance { get; init; } = true;
}

/// <summary>
/// Loads Canon RAW (.CR2/.CR3) and other camera RAW formats directly via LibRaw.
/// </summary>
public sealed class RawImageLoader
{
    public static string? TryGetLibRawVersion()
    {
        try
        {
            return RawContext.Version;
        }
        catch
        {
            return null;
        }
    }

    public DecodedImage Load(PhotoAsset asset, DecodeOptions? options = null)
    {
        options ??= new DecodeOptions();

        using var ctx = RawContext.OpenFile(asset.RawPath);
        ctx.Unpack();

        var fullSize = options.Mode == DecodeMode.RawFullSize;
        ctx.DcrawProcess(p =>
        {
            p.HalfSize = !fullSize;
            p.UseCameraWb = options.UseCameraWhiteBalance;
            p.UseAutoWb = !options.UseCameraWhiteBalance;
            p.NoAutoBright = true; // Keep exposure scaling consistent across frames in a burst!
            p.OutputColor = LibRawColorSpace.SRGB;
            p.OutputBps = 16; // Cleaner shadow gradients with less quantization noise
            p.UserQual = fullSize ? DemosaicAlgorithm.AdaptiveHomogeneityDirected : DemosaicAlgorithm.LinearInterpolation;
            p.Gamma[0] = 1.0 / 2.222; // Perceptual sRGB-like tone curve
            p.Gamma[1] = 4.5;
            p.UserFlip = -1; // Respect camera orientation
        });

        using var processed = ctx.MakeDcrawMemoryImage();
        if (processed.ImageType != ProcessedImageType.Bitmap)
        {
            throw new InvalidOperationException($"Unexpected LibRaw image type: {processed.ImageType}");
        }

        var libRawMeta = ExtractLibRawMetadata(ctx, processed.Width, processed.Height, fullSize ? "RAW (Full)" : "RAW (Half-size)");
        var mergedMeta = ExifReader.Read(asset, libRawMeta);

        return ConvertProcessedBitmap(processed, mergedMeta, asset.RawPath, options);
    }

    private static DecodedImage ConvertProcessedBitmap(
        ProcessedImage image,
        PhotoMetadata metadata,
        string sourcePath,
        DecodeOptions options)
    {
        var width = image.Width;
        var height = image.Height;
        var channels = image.Channels;
        var pixelCount = width * height;

        float[] luminance = new float[pixelCount];
        byte[]? rgb8 = options.IncludeRgbBuffer ? new byte[pixelCount * 3] : null;

        if (image.Bits == 16)
        {
            var data = image.AsSpan<ushort>();
            const float invMax = 1f / 65535f;

            if (channels >= 3)
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    int src = i * channels;
                    float r = data[src] * invMax;
                    float g = data[src + 1] * invMax;
                    float b = data[src + 2] * invMax;
                    luminance[i] = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);

                    if (rgb8 is not null)
                    {
                        int dst = i * 3;
                        rgb8[dst] = (byte)(data[src] >> 8);
                        rgb8[dst + 1] = (byte)(data[src + 1] >> 8);
                        rgb8[dst + 2] = (byte)(data[src + 2] >> 8);
                    }
                }
            }
            else
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    float y = data[i * channels] * invMax;
                    luminance[i] = y;
                    if (rgb8 is not null)
                    {
                        byte v = (byte)(data[i * channels] >> 8);
                        int dst = i * 3;
                        rgb8[dst] = v;
                        rgb8[dst + 1] = v;
                        rgb8[dst + 2] = v;
                    }
                }
            }
        }
        else if (image.Bits == 8)
        {
            var data = image.AsSpan<byte>();
            const float invMax = 1f / 255f;

            if (channels >= 3)
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    int src = i * channels;
                    byte rb = data[src];
                    byte gb = data[src + 1];
                    byte bb = data[src + 2];
                    luminance[i] = ((0.2126f * rb) + (0.7152f * gb) + (0.0722f * bb)) * invMax;

                    if (rgb8 is not null)
                    {
                        int dst = i * 3;
                        rgb8[dst] = rb;
                        rgb8[dst + 1] = gb;
                        rgb8[dst + 2] = bb;
                    }
                }
            }
            else
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    byte v = data[i * channels];
                    luminance[i] = v * invMax;
                    if (rgb8 is not null)
                    {
                        int dst = i * 3;
                        rgb8[dst] = v;
                        rgb8[dst + 1] = v;
                        rgb8[dst + 2] = v;
                    }
                }
            }
        }
        else
        {
            throw new NotSupportedException($"Unsupported LibRaw bit depth: {image.Bits}");
        }

        if (options.MaxDimension > 0 && Math.Max(width, height) > options.MaxDimension)
        {
            (width, height, luminance, rgb8) = Downscale(width, height, luminance, rgb8, options.MaxDimension);
        }

        return DecodedImage.FromLuminance(width, height, luminance, metadata with { Width = width, Height = height }, sourcePath, rgb8);
    }

    private static (int Width, int Height, float[] Luminance, byte[]? Rgb8) Downscale(
        int width, int height, float[] luminance, byte[]? rgb8, int maxDimension)
    {
        double scale = maxDimension / (double)Math.Max(width, height);
        int newW = Math.Max(1, (int)Math.Round(width * scale));
        int newH = Math.Max(1, (int)Math.Round(height * scale));
        var dstLum = new float[newW * newH];
        byte[]? dstRgb = rgb8 is not null ? new byte[newW * newH * 3] : null;

        float xScale = width / (float)newW;
        float yScale = height / (float)newH;

        for (int y = 0; y < newH; y++)
        {
            int y0 = (int)(y * yScale);
            int y1 = Math.Min(height, Math.Max(y0 + 1, (int)((y + 1) * yScale)));
            for (int x = 0; x < newW; x++)
            {
                int x0 = (int)(x * xScale);
                int x1 = Math.Min(width, Math.Max(x0 + 1, (int)((x + 1) * xScale)));

                float sumL = 0;
                float sumR = 0, sumG = 0, sumB = 0;
                int count = 0;

                for (int sy = y0; sy < y1; sy++)
                {
                    int row = sy * width;
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int idx = row + sx;
                        sumL += luminance[idx];
                        if (rgb8 is not null)
                        {
                            int rIdx = idx * 3;
                            sumR += rgb8[rIdx];
                            sumG += rgb8[rIdx + 1];
                            sumB += rgb8[rIdx + 2];
                        }
                        count++;
                    }
                }

                int dIdx = (y * newW) + x;
                dstLum[dIdx] = sumL / count;
                if (dstRgb is not null)
                {
                    int drIdx = dIdx * 3;
                    dstRgb[drIdx] = (byte)Math.Clamp(sumR / count, 0, 255);
                    dstRgb[drIdx + 1] = (byte)Math.Clamp(sumG / count, 0, 255);
                    dstRgb[drIdx + 2] = (byte)Math.Clamp(sumB / count, 0, 255);
                }
            }
        }

        return (newW, newH, dstLum, dstRgb);
    }

    private static PhotoMetadata ExtractLibRawMetadata(RawContext ctx, int width, int height, string decodeSource)
    {
        var ip = ctx.ImageParams;
        var io = ctx.ImageOtherParams;
        var lens = ctx.LensInfo;

        DateTimeOffset? capturedAt = io.Timestamp > 0
            ? DateTimeOffset.FromUnixTimeSeconds(io.Timestamp).ToLocalTime()
            : null;

        return new PhotoMetadata
        {
            CapturedAt = capturedAt,
            HasSubSecondTimestamp = false,
            TimestampSource = capturedAt is not null ? "LibRaw" : "Unknown",
            CameraMake = string.IsNullOrWhiteSpace(ip.Make) ? null : ip.Make.Trim(),
            CameraModel = string.IsNullOrWhiteSpace(ip.Model) ? null : ip.Model.Trim(),
            LensModel = string.IsNullOrWhiteSpace(lens.Lens) ? null : lens.Lens.Trim(),
            Iso = io.IsoSpeed > 0 ? io.IsoSpeed : null,
            ShutterSpeedSeconds = io.Shutter > 0 ? io.Shutter : null,
            ApertureFNumber = io.Aperture > 0 ? io.Aperture : null,
            FocalLengthMm = io.FocalLength > 0 ? io.FocalLength : null,
            Width = width,
            Height = height,
            DecodeSource = decodeSource
        };
    }
}
