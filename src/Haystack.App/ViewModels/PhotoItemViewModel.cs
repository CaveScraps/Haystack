using Avalonia.Media;
using Avalonia.Media.Imaging;
using Haystack.Core.Criteria;
using Haystack.Core.Models;

namespace Haystack.App.ViewModels;

public sealed class PhotoItemViewModel : ViewModelBase
{
    private Bitmap? _thumbnail;
    private ImageEvaluation _evaluation;
    private bool _isManualOverride;

    public PhotoItemViewModel(ImageEvaluation evaluation, bool isManualOverride = false)
    {
        _evaluation = evaluation;
        _isManualOverride = isManualOverride;
    }

    public ImageEvaluation Evaluation
    {
        get => _evaluation;
        set
        {
            if (SetProperty(ref _evaluation, value))
            {
                RaisePropertyChanged(nameof(BaseName));
                RaisePropertyChanged(nameof(RawPath));
                RaisePropertyChanged(nameof(Selected));
                RaisePropertyChanged(nameof(HasError));
                RaisePropertyChanged(nameof(BurstId));
                RaisePropertyChanged(nameof(RankInBurst));
                RaisePropertyChanged(nameof(PrimaryScoreText));
                RaisePropertyChanged(nameof(RelativePctText));
                RaisePropertyChanged(nameof(HashDistanceText));
                RaisePropertyChanged(nameof(StatusText));
                RaisePropertyChanged(nameof(StatusColor));
                RaisePropertyChanged(nameof(BorderColor));
                RaisePropertyChanged(nameof(SelectionReason));
                RaisePropertyChanged(nameof(SharpnessTileMap));
                RaisePropertyChanged(nameof(FocusRegions));
                RaisePropertyChanged(nameof(CriteriaMetrics));
                RaisePropertyChanged(nameof(MetadataSummary));
            }
        }
    }

    public bool IsManualOverride
    {
        get => _isManualOverride;
        set
        {
            if (SetProperty(ref _isManualOverride, value))
            {
                RaisePropertyChanged(nameof(StatusText));
                RaisePropertyChanged(nameof(BorderColor));
            }
        }
    }

    public Bitmap? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }

    public string AssetId => Evaluation.Asset.Id;
    public string BaseName => Evaluation.Asset.BaseName;
    public string RawPath => Evaluation.Asset.RawPath;
    public bool Selected => Evaluation.Selected;
    public bool HasError => Evaluation.Error is not null;
    public int BurstId => Evaluation.BurstId;
    public int RankInBurst => Evaluation.RankInBurst;
    public string SelectionReason => Evaluation.SelectionReason;

    public string PrimaryScoreText => HasError ? "ERR" : $"{Evaluation.PrimaryRawScore:F1}";
    public string RelativePctText => HasError ? "-" : $"{Evaluation.BurstRelativeScore * 100:F0}%";
    public string HashDistanceText => Evaluation.HashDistanceFromPrevious?.ToString() ?? "-";

    public string StatusText => HasError
        ? "ERR"
        : Selected
            ? (IsManualOverride ? "KEEP*" : "KEEP")
            : (IsManualOverride ? "skip*" : "skip");

    public IBrush StatusColor => HasError
        ? new SolidColorBrush(Color.Parse("#EF4444"))
        : Selected
            ? new SolidColorBrush(Color.Parse("#22C55E"))
            : new SolidColorBrush(Color.Parse("#94A3B8"));

    public IBrush BorderColor => HasError
        ? new SolidColorBrush(Color.Parse("#EF4444"))
        : Selected
            ? new SolidColorBrush(IsManualOverride ? Color.Parse("#4ADE80") : Color.Parse("#22C55E"))
            : new SolidColorBrush(Color.Parse("#334155"));

    public SharpnessTileMap? SharpnessTileMap
    {
        get
        {
            if (Evaluation.CriteriaResults.TryGetValue(SharpnessCriterion.CriterionIdentifier, out var sharp))
            {
                return sharp.Details as SharpnessTileMap;
            }
            return null;
        }
    }

    public IReadOnlyList<FocusRegion> FocusRegions => Evaluation.Metadata?.FocusRegions ?? [];

    public IReadOnlyList<CriterionMetricLine> CriteriaMetrics
    {
        get
        {
            var list = new List<CriterionMetricLine>();
            foreach (var res in Evaluation.CriteriaResults.Values)
            {
                list.Add(new CriterionMetricLine($"{res.DisplayName} Raw", $"{res.RawScore:F2}"));
                list.Add(new CriterionMetricLine($"{res.DisplayName} Norm", $"{res.NormalizedScore:F3}"));
                list.Add(new CriterionMetricLine("Gate", res.Passed ? "Pass" : "Fail"));
                foreach (var (k, v) in res.Metrics)
                {
                    list.Add(new CriterionMetricLine(k, $"{v:F2}"));
                }
            }
            return list;
        }
    }

    public IReadOnlyList<CriterionMetricLine> MetadataSummary
    {
        get
        {
            var m = Evaluation.Metadata;
            if (m is null)
            {
                return [];
            }

            var list = new List<CriterionMetricLine>();
            if (!string.IsNullOrWhiteSpace(m.CameraModel))
                list.Add(new("Camera", m.CameraModel));
            if (!string.IsNullOrWhiteSpace(m.LensModel))
                list.Add(new("Lens", m.LensModel));
            if (m.Width > 0 && m.Height > 0)
                list.Add(new("Decoded Size", $"{m.Width} × {m.Height}"));
            if (m.Iso.HasValue)
                list.Add(new("ISO", $"{m.Iso:F0}"));
            if (m.ShutterSpeedSeconds.HasValue)
            {
                double s = m.ShutterSpeedSeconds.Value;
                list.Add(new("Shutter", s > 0 && s < 1 ? $"1/{Math.Round(1.0 / s)}s" : $"{s:F2}s"));
            }
            if (m.ApertureFNumber.HasValue)
                list.Add(new("Aperture", $"f/{m.ApertureFNumber:F1}"));
            if (m.FocalLengthMm.HasValue)
                list.Add(new("Focal Length", $"{m.FocalLengthMm:F0} mm"));
            if (m.CapturedAt.HasValue)
                list.Add(new("Captured", m.CapturedAt.Value.ToString("yyyy-MM-dd HH:mm:ss.fff")));
            list.Add(new("Time Source", m.TimestampSource));
            list.Add(new("Decode", m.DecodeSource));
            list.Add(new("AF Regions", m.FocusRegions.Count > 0 ? $"{m.FocusRegions.Count} ({m.FocusRegions[0].Source})" : "None"));
            list.Add(new("dHash Dist", HashDistanceText));
            return list;
        }
    }
}

public sealed record CriterionMetricLine(string Label, string Value);
