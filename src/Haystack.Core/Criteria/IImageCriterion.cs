using Haystack.Core.Models;

namespace Haystack.Core.Criteria;

/// <summary>
/// Modular contract for any image selection or scoring criterion (e.g., sharpness, exposure, eyes open, composition).
/// Implementations should be stateless and thread-safe so sessions can evaluate photos in parallel.
/// </summary>
public interface IImageCriterion
{
    /// <summary>Stable machine-readable identifier (e.g., "sharpness", "exposure").</summary>
    string Id { get; }

    /// <summary>Human-readable name for reports and UI.</summary>
    string DisplayName { get; }

    /// <summary>Brief description of what this criterion measures.</summary>
    string Description { get; }

    /// <summary>
    /// Hint indicating whether this criterion needs the optional 8-bit RGB buffer in addition to luminance.
    /// Returning false saves memory during bulk RAW evaluation.
    /// </summary>
    bool RequiresRgb => false;

    /// <summary>Evaluates a single photo and returns raw + normalized scores, pass/fail, and diagnostic metrics.</summary>
    CriterionResult Evaluate(CriterionContext context);
}
