using System.Collections.Concurrent;
using Haystack.Core.Models;

namespace Haystack.Core.Criteria;

/// <summary>
/// Per-image evaluation context passed to every criterion in the pipeline.
/// Includes a cache bag so multiple criteria can share expensive intermediate computations
/// (such as histograms, blurred luminance, gradient maps, or detected subject bounding boxes).
/// </summary>
public sealed class CriterionContext
{
    private readonly ConcurrentDictionary<string, object> _sharedCache = new(StringComparer.Ordinal);

    public required PhotoAsset Asset { get; init; }
    public required DecodedImage Image { get; init; }
    public PhotoMetadata Metadata => Image.Metadata;

    /// <summary>
    /// Retrieves a cached derived value for this image, or computes and stores it once.
    /// </summary>
    public T GetOrCreate<T>(string key, Func<CriterionContext, T> factory) where T : class
    {
        return (T)_sharedCache.GetOrAdd(key, _ => factory(this));
    }
}
