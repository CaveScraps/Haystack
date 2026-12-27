namespace Haystack.Core.Models;

/// <summary>
/// Represents a single RAW photo capture discovered on disk.
/// </summary>
public sealed record PhotoAsset
{
    /// <summary>Unique identifier within a session (normalized full file path).</summary>
    public required string Id { get; init; }

    /// <summary>Full path to the RAW file.</summary>
    public required string RawPath { get; init; }

    /// <summary>File name without extension.</summary>
    public required string BaseName { get; init; }

    /// <summary>Directory containing the RAW file.</summary>
    public required string DirectoryPath { get; init; }

    /// <summary>
    /// Optional trailing numeric sequence extracted from the filename (e.g., IMG_0042 -> 42).
    /// Used as a tie-breaker to preserve shot order when timestamps are missing or whole-second only.
    /// </summary>
    public long? FilenameSequence { get; init; }
}
