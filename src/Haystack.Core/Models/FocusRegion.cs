namespace Haystack.Core.Models;

/// <summary>
/// Normalized focus/subject region reported by a camera's AF metadata (coordinates in [0, 1] on the upright image).
/// </summary>
public sealed record FocusRegion
{
    public required double CenterX { get; init; }
    public required double CenterY { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public bool IsInFocus { get; init; }
    public bool IsSelected { get; init; }
    public string Source { get; init; } = "Unknown";

    public double Left => Math.Clamp(CenterX - (Width * 0.5), 0.0, 1.0);
    public double Top => Math.Clamp(CenterY - (Height * 0.5), 0.0, 1.0);
    public double Right => Math.Clamp(CenterX + (Width * 0.5), 0.0, 1.0);
    public double Bottom => Math.Clamp(CenterY + (Height * 0.5), 0.0, 1.0);

    /// <summary>
    /// Returns a copy expanded by <paramref name="paddingFraction"/> on each side (clamped to [0, 1]).
    /// </summary>
    public FocusRegion WithPadding(double paddingFraction)
    {
        if (paddingFraction <= 0)
        {
            return this;
        }

        double padW = Width * paddingFraction;
        double padH = Height * paddingFraction;
        double left = Math.Clamp(Left - padW, 0.0, 1.0);
        double top = Math.Clamp(Top - padH, 0.0, 1.0);
        double right = Math.Clamp(Right + padW, 0.0, 1.0);
        double bottom = Math.Clamp(Bottom + padH, 0.0, 1.0);

        return this with
        {
            CenterX = (left + right) * 0.5,
            CenterY = (top + bottom) * 0.5,
            Width = Math.Max(0.0, right - left),
            Height = Math.Max(0.0, bottom - top)
        };
    }

    /// <summary>
    /// Transforms coordinates from raw sensor orientation to upright orientation based on EXIF Orientation (1–8).
    /// </summary>
    public FocusRegion ApplyExifOrientation(int exifOrientation) => exifOrientation switch
    {
        2 => this with { CenterX = 1.0 - CenterX }, // Flip horizontal
        3 => this with { CenterX = 1.0 - CenterX, CenterY = 1.0 - CenterY }, // Rotate 180
        4 => this with { CenterY = 1.0 - CenterY }, // Flip vertical
        5 => this with { CenterX = CenterY, CenterY = CenterX, Width = Height, Height = Width }, // Transpose
        6 => this with { CenterX = 1.0 - CenterY, CenterY = CenterX, Width = Height, Height = Width }, // Rotate 90 CW
        7 => this with { CenterX = 1.0 - CenterY, CenterY = 1.0 - CenterX, Width = Height, Height = Width }, // Transverse
        8 => this with { CenterX = CenterY, CenterY = 1.0 - CenterX, Width = Height, Height = Width }, // Rotate 270 CW (90 CCW)
        _ => this
    };
}
