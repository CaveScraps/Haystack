using Haystack.Core.Models;

namespace Haystack.Core.IO;

/// <summary>
/// Brand-agnostic contract for extracting camera AF/focus regions from image metadata directories.
/// </summary>
public interface IFocusRegionProvider
{
    string ProviderName { get; }

    IReadOnlyList<FocusRegion> ReadRegions(IReadOnlyList<MetadataExtractor.Directory> directories, int exifOrientation);
}
