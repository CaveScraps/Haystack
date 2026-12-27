namespace Haystack.Core.Models;

/// <summary>
/// Technical metadata extracted from a RAW photo (EXIF / LibRaw / filesystem fallback).
/// </summary>
public sealed record PhotoMetadata
{
    public DateTimeOffset? CapturedAt { get; init; }
    public bool HasSubSecondTimestamp { get; init; }
    public string TimestampSource { get; init; } = "Unknown";
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public string? LensModel { get; init; }
    public double? Iso { get; init; }
    public double? ShutterSpeedSeconds { get; init; }
    public double? ApertureFNumber { get; init; }
    public double? FocalLengthMm { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Orientation { get; init; } = 1;
    public IReadOnlyList<FocusRegion> FocusRegions { get; init; } = [];
    public string DecodeSource { get; init; } = "Unknown";
}
