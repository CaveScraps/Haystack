using Avalonia.Media.Imaging;

namespace Haystack.App.ViewModels;

public sealed class BurstItemViewModel : ViewModelBase
{
    private Bitmap? _representativeThumbnail;

    public required int BurstId { get; init; }
    public required int FrameCount { get; init; }
    public required int SelectedCount { get; init; }
    public required double BestRawScore { get; init; }
    public required string RepresentativeBaseName { get; init; }
    public required string RepresentativeRawPath { get; init; }
    public string? TimeRangeText { get; init; }

    public Bitmap? RepresentativeThumbnail
    {
        get => _representativeThumbnail;
        set => SetProperty(ref _representativeThumbnail, value);
    }

    public string Title => $"Burst #{BurstId}";
    public string Subtitle => $"{FrameCount} frame{(FrameCount == 1 ? "" : "s")} · {SelectedCount} kept · peak {BestRawScore:F1}";
    public bool IsAllSelectedView => BurstId == 0;
}
