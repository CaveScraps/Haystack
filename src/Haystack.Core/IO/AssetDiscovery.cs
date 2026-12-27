using System.Globalization;
using System.Text.RegularExpressions;
using Haystack.Core.Models;

namespace Haystack.Core.IO;

public sealed record DiscoveryOptions
{
    public bool Recursive { get; init; } = true;
}

/// <summary>
/// Discovers supported RAW photo files in a folder (non-RAW files such as JPEGs are ignored).
/// </summary>
public static partial class AssetDiscovery
{
    public static readonly IReadOnlySet<string> RawExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cr3", ".cr2", ".crw", // Canon
        ".dng",
        ".nef", ".nrw",
        ".arw", ".srf", ".sr2",
        ".raf",
        ".orf",
        ".rw2",
        ".pef",
        ".srw"
    };

    [GeneratedRegex(@"(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingDigitsRegex();

    public static IReadOnlyList<PhotoAsset> Discover(string directoryPath, DiscoveryOptions? options = null)
    {
        options ??= new DiscoveryOptions();

        if (!Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException($"Input directory does not exist: {directoryPath}");
        }

        var searchOption = options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var assets = new List<PhotoAsset>();

        foreach (var file in Directory.EnumerateFiles(directoryPath, "*.*", searchOption)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(file);
            if (!RawExtensions.Contains(ext))
            {
                continue;
            }

            var dir = Path.GetDirectoryName(file) ?? directoryPath;
            var baseName = Path.GetFileNameWithoutExtension(file);

            assets.Add(new PhotoAsset
            {
                Id = Path.GetFullPath(file),
                RawPath = Path.GetFullPath(file),
                BaseName = baseName,
                DirectoryPath = Path.GetFullPath(dir),
                FilenameSequence = ParseFilenameSequence(baseName)
            });
        }

        return assets;
    }

    public static long? ParseFilenameSequence(string baseName)
    {
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return null;
        }

        var match = TrailingDigitsRegex().Match(baseName);
        if (match.Success &&
            long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq))
        {
            return seq;
        }

        return null;
    }
}
