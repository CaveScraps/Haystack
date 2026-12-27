using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Haystack.App.Services;
using Haystack.Core.Criteria;
using Haystack.Core.IO;
using Haystack.Core.Models;
using Haystack.Core.Processing;

namespace Haystack.App.ViewModels;

public sealed class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly PreviewService _previewService = new();
    private readonly Dictionary<string, PhotoItemViewModel> _photoById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _manualOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<FocusRegion>> _cameraFocusRegions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<FocusRegion>> _manualFocusRegions = new(StringComparer.OrdinalIgnoreCase);

    private SessionReport? _baseReport;
    private CancellationTokenSource? _cts;
    private bool _suppressReGroup;
    private bool _syncingMinScore;
    private CriterionConfigViewModel? _sharpnessConfig;

    private string _inputDirectory = "";
    private string _statusText = "Open a folder containing Canon RAW (.CR2/.CR3) files to begin.";
    private bool _isBusy;
    private double _progressValue;
    private double _progressMaximum = 1;
    private string _summaryBadge = "";

    private DecodeMode _selectedDecodeMode = DecodeMode.RawHalfSize;
    private BurstGroupingMode _selectedBurstMode = BurstGroupingMode.Hybrid;
    private double _burstGapSeconds = 2.0;
    private int _maxHashDistance = 12;
    private int _topPerBurst = 1;
    private string _minBurstPctText = "";
    private bool _isMinScoreEnabled = true;
    private double _minSharpness = SharpnessCriterion.DefaultMinRawScore;

    private bool _showKeepersOnly;
    private bool _showHeatmap;
    private bool _showFocusBox = true;
    private double _focusRegionHalo = 0.75;
    private bool _isCompareMode;
    private SharpnessScoringMode _selectedScoringMode = SharpnessScoringMode.AutoFocusRegion;

    private BurstItemViewModel? _selectedBurst;
    private PhotoItemViewModel? _selectedPhoto;
    private PhotoItemViewModel? _comparePhoto;
    private Bitmap? _loupeBitmap;
    private Bitmap? _compareBitmap;
    private string _loupeSourceLabel = "";

    public MainWindowViewModel()
    {
        DecodeModes = [DecodeMode.RawHalfSize, DecodeMode.RawFullSize];
        BurstModes = [BurstGroupingMode.Hybrid, BurstGroupingMode.Visual, BurstGroupingMode.Time, BurstGroupingMode.Off];
        ScoringModes = [SharpnessScoringMode.AutoFocusRegion, SharpnessScoringMode.TopTiles];

        // Auto-populate modular criteria panel from CriterionRegistry.
        var registry = CriterionRegistry.CreateDefault();
        foreach (var id in registry.RegisteredIds)
        {
            var c = registry.Create(id);
            bool isSharpness = string.Equals(c.Id, SharpnessCriterion.CriterionIdentifier, StringComparison.OrdinalIgnoreCase);
            var cfg = new CriterionConfigViewModel(
                c.Id,
                c.DisplayName,
                c.Description,
                ReApplyGroupingAndSelection,
                initialMinRawScore: isSharpness ? _minSharpness : null);

            if (isSharpness)
            {
                _sharpnessConfig = cfg;
                cfg.PropertyChanged += OnSharpnessConfigPropertyChanged;
            }

            CriteriaConfigs.Add(cfg);
        }

        // If user has test_data next to the solution while developing, prefill the path box only (no auto-scan).
        var devTestData = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "test_data"));
        if (Directory.Exists(devTestData))
        {
            _inputDirectory = devTestData;
        }
    }

    public IReadOnlyList<DecodeMode> DecodeModes { get; }
    public IReadOnlyList<BurstGroupingMode> BurstModes { get; }
    public IReadOnlyList<SharpnessScoringMode> ScoringModes { get; }

    public ObservableCollection<BurstItemViewModel> Bursts { get; } = [];
    public ObservableCollection<PhotoItemViewModel> VisiblePhotos { get; } = [];
    public ObservableCollection<CriterionConfigViewModel> CriteriaConfigs { get; } = [];

    public string InputDirectory
    {
        get => _inputDirectory;
        set => SetProperty(ref _inputDirectory, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaisePropertyChanged(nameof(CanAnalyze));
                RaisePropertyChanged(nameof(HasReport));
            }
        }
    }

    public bool CanAnalyze => !IsBusy;
    public bool HasReport => _baseReport is not null && !IsBusy;

    public double ProgressValue
    {
        get => _progressValue;
        set => SetProperty(ref _progressValue, value);
    }

    public double ProgressMaximum
    {
        get => _progressMaximum;
        set => SetProperty(ref _progressMaximum, value);
    }

    public string SummaryBadge
    {
        get => _summaryBadge;
        set => SetProperty(ref _summaryBadge, value);
    }

    public DecodeMode SelectedDecodeMode
    {
        get => _selectedDecodeMode;
        set => SetProperty(ref _selectedDecodeMode, value);
    }

    public BurstGroupingMode SelectedBurstMode
    {
        get => _selectedBurstMode;
        set
        {
            if (SetProperty(ref _selectedBurstMode, value))
            {
                ReApplyGroupingAndSelection();
            }
        }
    }

    public double BurstGapSeconds
    {
        get => _burstGapSeconds;
        set
        {
            if (SetProperty(ref _burstGapSeconds, Math.Max(0, value)))
            {
                ReApplyGroupingAndSelection();
            }
        }
    }

    public int MaxHashDistance
    {
        get => _maxHashDistance;
        set
        {
            if (SetProperty(ref _maxHashDistance, Math.Clamp(value, 0, 64)))
            {
                ReApplyGroupingAndSelection();
            }
        }
    }

    public int TopPerBurst
    {
        get => _topPerBurst;
        set
        {
            if (SetProperty(ref _topPerBurst, Math.Max(0, value)))
            {
                ReApplyGroupingAndSelection();
            }
        }
    }

    public string MinBurstPctText
    {
        get => _minBurstPctText;
        set
        {
            if (SetProperty(ref _minBurstPctText, value))
            {
                ReApplyGroupingAndSelection();
            }
        }
    }

    public bool IsMinScoreEnabled
    {
        get => _isMinScoreEnabled;
        set
        {
            if (SetProperty(ref _isMinScoreEnabled, value))
            {
                PushMinScoreToSharpnessConfig();
            }
        }
    }

    public double MinSharpness
    {
        get => _minSharpness;
        set
        {
            double clamped = Math.Max(0, value);
            if (SetProperty(ref _minSharpness, clamped) && _isMinScoreEnabled)
            {
                PushMinScoreToSharpnessConfig();
            }
        }
    }

    private double? EffectiveMinSharpness => _isMinScoreEnabled ? _minSharpness : null;

    private void PushMinScoreToSharpnessConfig()
    {
        if (_sharpnessConfig is null || _syncingMinScore)
        {
            return;
        }

        _syncingMinScore = true;
        try
        {
            _sharpnessConfig.MinRawScore = EffectiveMinSharpness;
        }
        finally
        {
            _syncingMinScore = false;
        }
    }

    private void OnSharpnessConfigPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CriterionConfigViewModel.MinRawScore) || _syncingMinScore || _sharpnessConfig is null)
        {
            return;
        }

        _syncingMinScore = true;
        try
        {
            double? raw = _sharpnessConfig.MinRawScore;
            if (raw.HasValue)
            {
                _minSharpness = Math.Max(0, raw.Value);
                _isMinScoreEnabled = true;
                RaisePropertyChanged(nameof(MinSharpness));
                RaisePropertyChanged(nameof(IsMinScoreEnabled));
            }
            else if (_isMinScoreEnabled)
            {
                _isMinScoreEnabled = false;
                RaisePropertyChanged(nameof(IsMinScoreEnabled));
            }
        }
        finally
        {
            _syncingMinScore = false;
        }
    }

    public bool ShowKeepersOnly
    {
        get => _showKeepersOnly;
        set
        {
            if (SetProperty(ref _showKeepersOnly, value))
            {
                RebuildVisiblePhotos();
            }
        }
    }

    public bool ShowHeatmap
    {
        get => _showHeatmap;
        set => SetProperty(ref _showHeatmap, value);
    }

    public bool ShowFocusBox
    {
        get => _showFocusBox;
        set => SetProperty(ref _showFocusBox, value);
    }

    public double FocusRegionHalo
    {
        get => _focusRegionHalo;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 2.5);
            if (SetProperty(ref _focusRegionHalo, clamped))
            {
                if (SelectedPhoto is not null && _baseReport is not null && SelectedScoringMode == SharpnessScoringMode.AutoFocusRegion)
                {
                    _ = RescoreCurrentPhotoAsync(SelectedPhoto, overrideRegions: null);
                }
            }
        }
    }

    public SharpnessScoringMode SelectedScoringMode
    {
        get => _selectedScoringMode;
        set => SetProperty(ref _selectedScoringMode, value);
    }

    public bool HasManualTarget => SelectedPhoto is not null && _manualFocusRegions.ContainsKey(SelectedPhoto.AssetId);
    public bool CanApplyTargetToBurst => SelectedPhoto is not null && !IsBusy && SelectedPhoto.BurstId > 0 && SelectedPhoto.FocusRegions.Count > 0;
    public bool CanPlaceTarget => SelectedPhoto is not null && !IsBusy && SelectedPhoto.FocusRegions.Count == 0;

    public bool IsCompareMode
    {
        get => _isCompareMode;
        set
        {
            if (SetProperty(ref _isCompareMode, value))
            {
                RaisePropertyChanged(nameof(IsSingleLoupeMode));
                UpdateCompareTarget();
            }
        }
    }

    public bool IsSingleLoupeMode => !IsCompareMode;

    public BurstItemViewModel? SelectedBurst
    {
        get => _selectedBurst;
        set
        {
            if (SetProperty(ref _selectedBurst, value))
            {
                RebuildVisiblePhotos();
                if (VisiblePhotos.Count > 0)
                {
                    SelectedPhoto = VisiblePhotos[0];
                }
            }
        }
    }

    public PhotoItemViewModel? SelectedPhoto
    {
        get => _selectedPhoto;
        set
        {
            if (SetProperty(ref _selectedPhoto, value))
            {
                RaisePropertyChanged(nameof(HasManualTarget));
                RaisePropertyChanged(nameof(CanApplyTargetToBurst));
                RaisePropertyChanged(nameof(CanPlaceTarget));
                _ = LoadLoupeImageAsync(value, isCompare: false);
                UpdateCompareTarget();
            }
        }
    }

    public PhotoItemViewModel? ComparePhoto
    {
        get => _comparePhoto;
        private set
        {
            if (SetProperty(ref _comparePhoto, value))
            {
                _ = LoadLoupeImageAsync(value, isCompare: true);
            }
        }
    }

    public Bitmap? LoupeBitmap
    {
        get => _loupeBitmap;
        private set => SetProperty(ref _loupeBitmap, value);
    }

    public Bitmap? CompareBitmap
    {
        get => _compareBitmap;
        private set => SetProperty(ref _compareBitmap, value);
    }

    public string LoupeSourceLabel
    {
        get => _loupeSourceLabel;
        private set => SetProperty(ref _loupeSourceLabel, value);
    }

    public SessionReport? CurrentReport => _baseReport;

    public async Task AnalyzeAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(InputDirectory) || !Directory.Exists(InputDirectory))
        {
            StatusText = "Please choose a valid folder containing RAW files.";
            return;
        }

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        IsBusy = true;
        _manualOverrides.Clear();
        _cameraFocusRegions.Clear();
        _manualFocusRegions.Clear();
        _previewService.Clear();
        _photoById.Clear();
        Bursts.Clear();
        VisiblePhotos.Clear();
        SelectedPhoto = null;
        ComparePhoto = null;
        LoupeBitmap = null;
        CompareBitmap = null;
        ProgressValue = 0;

        try
        {
            var dir = Path.GetFullPath(InputDirectory);
            var assets = AssetDiscovery.Discover(dir, new DiscoveryOptions { Recursive = true });

            if (assets.Count == 0)
            {
                StatusText = "No supported RAW files found in that folder.";
                ProgressMaximum = 1;
                return;
            }

            ProgressMaximum = assets.Count;
            StatusText = $"Analyzing 0 / {assets.Count} RAW file(s)…";

            var pipeline = BuildActivePipeline();

            var options = new SessionOptions
            {
                Decode = new DecodeOptions { Mode = SelectedDecodeMode },
                BurstGrouping = BuildBurstOptions(),
                Selection = BuildSelectionOptions()
            };

            var progress = new Progress<AnalysisProgress>(p =>
            {
                ProgressValue = p.Completed;
                StatusText = $"Analyzing {p.Completed} / {p.Total} — {p.CurrentFile}";
            });

            var report = await Task.Run(() =>
            {
                var analyzer = new SessionAnalyzer(pipeline);
                return analyzer.AnalyzeAssets(dir, assets, options, progress, token);
            }, token);

            _baseReport = report;
            _cameraFocusRegions.Clear();
            foreach (var eval in report.Evaluations)
            {
                if (eval.Metadata?.FocusRegions is { Count: > 0 } regions)
                {
                    _cameraFocusRegions[eval.Asset.Id] = regions;
                }
            }
            RaisePropertyChanged(nameof(HasReport));
            PopulateFromReport(report, preserveSelection: false);
            RaisePropertyChanged(nameof(HasManualTarget));
            RaisePropertyChanged(nameof(CanApplyTargetToBurst));
            RaisePropertyChanged(nameof(CanPlaceTarget));
            StatusText = $"Done in {report.Duration.TotalSeconds:F2}s — {report.SelectedCount} selected / {report.TotalAssets} RAW file(s) across {report.Bursts.Count} burst(s)" +
                         (report.ErrorCount > 0 ? $" ({report.ErrorCount} error(s))" : "");

            // Load filmstrip thumbnails in the background so UI stays instant.
            _ = LoadAllThumbnailsAsync(report.Evaluations.Select(e => e.Asset.RawPath).ToList(), token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Analysis canceled.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void CancelAnalysis()
    {
        _cts?.Cancel();
    }

    public void SetManualOverride(PhotoItemViewModel? photo, bool keep)
    {
        if (photo is null || _baseReport is null || photo.HasError)
        {
            return;
        }

        _manualOverrides[photo.AssetId] = keep;
        ReApplyGroupingAndSelection();
    }

    public void ClearManualOverrides()
    {
        if (_manualOverrides.Count == 0)
        {
            return;
        }
        _manualOverrides.Clear();
        ReApplyGroupingAndSelection();
    }

    public async Task MoveFocusRegionAsync(PhotoItemViewModel? photo, FocusRegion movedRegion)
    {
        if (photo is null || _baseReport is null || photo.HasError)
        {
            return;
        }

        var overrideList = new List<FocusRegion> { movedRegion };
        _manualFocusRegions[photo.AssetId] = overrideList;
        RaisePropertyChanged(nameof(HasManualTarget));

        await RescoreCurrentPhotoAsync(photo, overrideList);
    }

    public async Task PlaceManualTargetAsync()
    {
        if (SelectedPhoto is null || _baseReport is null || SelectedPhoto.HasError)
        {
            return;
        }

        var centered = new FocusRegion
        {
            CenterX = 0.5,
            CenterY = 0.5,
            Width = 0.10,
            Height = 0.14,
            IsInFocus = true,
            IsSelected = true,
            Source = "Manual target"
        };

        ShowFocusBox = true;
        await MoveFocusRegionAsync(SelectedPhoto, centered);
    }

    public async Task ResetFocusTargetAsync()
    {
        if (SelectedPhoto is null || _baseReport is null || SelectedPhoto.HasError)
        {
            return;
        }

        _manualFocusRegions.Remove(SelectedPhoto.AssetId);
        RaisePropertyChanged(nameof(HasManualTarget));

        var original = _cameraFocusRegions.TryGetValue(SelectedPhoto.AssetId, out var orig) ? orig : [];
        await RescoreCurrentPhotoAsync(SelectedPhoto, original);
    }

    public async Task ApplyTargetToBurstAsync()
    {
        if (SelectedPhoto is null || _baseReport is null || IsBusy || SelectedPhoto.FocusRegions.Count == 0)
        {
            return;
        }

        var burst = _baseReport.Bursts.FirstOrDefault(b => b.BurstId == SelectedPhoto.BurstId);
        if (burst is null || burst.Evaluations.Count == 0)
        {
            return;
        }

        var targetRegions = SelectedPhoto.FocusRegions
            .Select(r => r with { Source = "Manual target", IsInFocus = true, IsSelected = true })
            .ToList();

        IsBusy = true;
        ProgressMaximum = burst.Evaluations.Count;
        ProgressValue = 0;
        StatusText = $"Re-scoring burst #{burst.BurstId} ({burst.Evaluations.Count} frames) at target box…";

        try
        {
            var mode = SelectedDecodeMode;
            var pipeline = BuildActivePipeline();
            var analyzer = new SessionAnalyzer(pipeline);
            var replacements = new Dictionary<string, ImageEvaluation>(StringComparer.OrdinalIgnoreCase);
            var repLock = new object();
            int done = 0;

            await Task.Run(() =>
            {
                Parallel.ForEach(burst.Evaluations,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 6) },
                    eval =>
                    {
                        if (eval.Error is null)
                        {
                            var decoded = _previewService.GetOrLoadDecodedImage(eval.Asset, mode);
                            if (decoded is not null)
                            {
                                var updated = analyzer.EvaluateDecoded(eval, decoded, targetRegions);
                                lock (repLock)
                                {
                                    replacements[eval.Asset.Id] = updated;
                                }
                            }
                        }

                        int count = Interlocked.Increment(ref done);
                        Dispatcher.UIThread.Post(() => ProgressValue = count);
                    });
            });

            foreach (var id in replacements.Keys)
            {
                _manualFocusRegions[id] = targetRegions;
            }

            ApplyReplacementsAndRefresh(replacements);
            StatusText = $"Re-scored {replacements.Count} frame(s) in burst #{burst.BurstId} at target box.";
        }
        finally
        {
            IsBusy = false;
            RaisePropertyChanged(nameof(HasManualTarget));
            RaisePropertyChanged(nameof(CanApplyTargetToBurst));
            RaisePropertyChanged(nameof(CanPlaceTarget));
        }
    }

    private async Task RescoreCurrentPhotoAsync(PhotoItemViewModel photo, IReadOnlyList<FocusRegion>? overrideRegions)
    {
        if (_baseReport is null || photo.HasError)
        {
            return;
        }

        var existingEval = _baseReport.Evaluations.FirstOrDefault(e =>
            string.Equals(e.Asset.Id, photo.AssetId, StringComparison.OrdinalIgnoreCase));
        if (existingEval is null)
        {
            return;
        }

        var regionsToUse = overrideRegions ?? (existingEval.Metadata?.FocusRegions ?? []);
        var mode = SelectedDecodeMode;
        var pipeline = BuildActivePipeline();
        var analyzer = new SessionAnalyzer(pipeline);

        StatusText = $"Re-scoring {photo.BaseName}…";

        var updated = await Task.Run(() =>
        {
            var decoded = _previewService.GetOrLoadDecodedImage(existingEval.Asset, mode);
            return decoded is null ? null : analyzer.EvaluateDecoded(existingEval, decoded, regionsToUse);
        });

        if (updated is null)
        {
            StatusText = $"Could not re-decode {photo.BaseName}.";
            return;
        }

        var replacements = new Dictionary<string, ImageEvaluation>(StringComparer.OrdinalIgnoreCase)
        {
            [updated.Asset.Id] = updated
        };

        ApplyReplacementsAndRefresh(replacements);
        RaisePropertyChanged(nameof(HasManualTarget));
        RaisePropertyChanged(nameof(CanApplyTargetToBurst));
        RaisePropertyChanged(nameof(CanPlaceTarget));
        StatusText = $"Re-scored {photo.BaseName}: {updated.PrimaryRawScore:F1} ({(updated.Metadata?.FocusRegions.Count > 0 ? updated.Metadata.FocusRegions[0].Source : "Top 10%")}, halo {FocusRegionHalo:F2}×)";
    }

    private void ApplyReplacementsAndRefresh(IReadOnlyDictionary<string, ImageEvaluation> replacements)
    {
        if (_baseReport is null || replacements.Count == 0)
        {
            return;
        }

        var criterionOverrides = CriteriaConfigs.ToDictionary(
            c => c.Id,
            c => (c.Weight, c.IsRequiredGate, c.Enabled, c.MinRawScore),
            StringComparer.OrdinalIgnoreCase);

        var updated = SessionAnalyzer.ReplaceEvaluations(
            _baseReport,
            replacements,
            BuildBurstOptions(),
            BuildSelectionOptions(),
            EffectiveMinSharpness,
            _manualOverrides,
            criterionOverrides);

        _baseReport = updated;
        PopulateFromReport(updated, preserveSelection: true);
    }

    private CriterionPipeline BuildActivePipeline()
    {
        var pipeline = new CriterionPipeline
        {
            PrimaryCriterionId = SharpnessCriterion.CriterionIdentifier
        };
        pipeline.Add(
            new SharpnessCriterion(new SharpnessOptions
            {
                ScoringMode = SelectedScoringMode,
                FocusRegionHalo = FocusRegionHalo,
                IncludeTileMap = true,
                MinRawScore = EffectiveMinSharpness
            }),
            weight: _sharpnessConfig?.Weight ?? 1.0,
            isRequiredGate: _sharpnessConfig?.IsRequiredGate ?? true);
        return pipeline;
    }

    public void NavigatePhoto(int delta)
    {
        if (VisiblePhotos.Count == 0)
        {
            return;
        }

        int idx = SelectedPhoto is null ? 0 : VisiblePhotos.IndexOf(SelectedPhoto);
        if (idx < 0) idx = 0;
        int next = Math.Clamp(idx + delta, 0, VisiblePhotos.Count - 1);
        SelectedPhoto = VisiblePhotos[next];
    }

    public void NavigateBurst(int delta)
    {
        if (Bursts.Count == 0)
        {
            return;
        }

        int idx = SelectedBurst is null ? 0 : Bursts.IndexOf(SelectedBurst);
        if (idx < 0) idx = 0;
        int next = Math.Clamp(idx + delta, 0, Bursts.Count - 1);
        SelectedBurst = Bursts[next];
    }

    public string ExportCsv(string path)
    {
        if (_baseReport is null) return "No session loaded.";
        ResultExporter.WriteCsv(_baseReport, path);
        return $"Exported CSV: {path}";
    }

    public string ExportJson(string path)
    {
        if (_baseReport is null) return "No session loaded.";
        ResultExporter.WriteJson(_baseReport, path);
        return $"Exported JSON: {path}";
    }

    public string CopyKeepers(string destDir)
    {
        if (_baseReport is null) return "No session loaded.";
        int count = ResultExporter.CopySelected(_baseReport, destDir, preserveSubdirectories: false, overwrite: true);
        return $"Copied {count} selected RAW file(s) to {destDir}";
    }

    public string WriteXmp(int rating = 5)
    {
        if (_baseReport is null) return "No session loaded.";
        int count = ResultExporter.WriteXmpSidecars(_baseReport, new XmpOptions
        {
            SelectedRating = rating,
            SelectedLabel = "Green"
        });
        return $"Wrote {count} XMP sidecar(s) (rating={rating}, label=Green)";
    }

    private void ReApplyGroupingAndSelection()
    {
        if (_baseReport is null || _suppressReGroup)
        {
            return;
        }

        var criterionOverrides = CriteriaConfigs.ToDictionary(
            c => c.Id,
            c => (c.Weight, c.IsRequiredGate, c.Enabled, c.MinRawScore),
            StringComparer.OrdinalIgnoreCase);

        var updated = SessionAnalyzer.ReGroupAndSelect(
            _baseReport,
            BuildBurstOptions(),
            BuildSelectionOptions(),
            minPrimaryRawScore: null,
            _manualOverrides,
            criterionOverrides);

        _baseReport = updated;
        PopulateFromReport(updated, preserveSelection: true);
        StatusText = $"Updated selection: {updated.SelectedCount} selected / {updated.TotalAssets} RAW file(s) across {updated.Bursts.Count} burst(s)";
    }

    private void PopulateFromReport(SessionReport report, bool preserveSelection)
    {
        _suppressReGroup = true;
        try
        {
            int? prevBurstId = preserveSelection ? SelectedBurst?.BurstId : null;
            string? prevPhotoId = preserveSelection ? SelectedPhoto?.AssetId : null;

            foreach (var eval in report.Evaluations)
            {
                bool isOverride = _manualOverrides.ContainsKey(eval.Asset.Id);
                if (_photoById.TryGetValue(eval.Asset.Id, out var existing))
                {
                    existing.Evaluation = eval;
                    existing.IsManualOverride = isOverride;
                }
                else
                {
                    _photoById[eval.Asset.Id] = new PhotoItemViewModel(eval, isOverride);
                }
            }

            Bursts.Clear();
            var allRep = report.Evaluations.FirstOrDefault();
            if (allRep is not null)
            {
                Bursts.Add(new BurstItemViewModel
                {
                    BurstId = 0,
                    FrameCount = report.TotalAssets,
                    SelectedCount = report.SelectedCount,
                    BestRawScore = report.Evaluations.Where(e => e.Error is null).Select(e => e.PrimaryRawScore).DefaultIfEmpty(0).Max(),
                    RepresentativeBaseName = "All Photos",
                    RepresentativeRawPath = allRep.Asset.RawPath,
                    RepresentativeThumbnail = _photoById.TryGetValue(allRep.Asset.Id, out var vm) ? vm.Thumbnail : null
                });
            }

            foreach (var burst in report.Bursts)
            {
                var rep = burst.Evaluations.FirstOrDefault(e => e.Selected) ?? burst.Evaluations[0];
                Bursts.Add(new BurstItemViewModel
                {
                    BurstId = burst.BurstId,
                    FrameCount = burst.Evaluations.Count,
                    SelectedCount = burst.SelectedCount,
                    BestRawScore = burst.BestRawScore,
                    RepresentativeBaseName = rep.Asset.BaseName,
                    RepresentativeRawPath = rep.Asset.RawPath,
                    RepresentativeThumbnail = _photoById.TryGetValue(rep.Asset.Id, out var vm) ? vm.Thumbnail : null
                });
            }

            SummaryBadge = $"{report.SelectedCount} / {report.TotalAssets} kept · {report.Bursts.Count} bursts";

            BurstItemViewModel? nextBurst = null;
            if (prevBurstId.HasValue)
            {
                nextBurst = Bursts.FirstOrDefault(b => b.BurstId == prevBurstId.Value);
            }
            nextBurst ??= Bursts.Count > 1 ? Bursts[1] : Bursts.FirstOrDefault();
            _selectedBurst = nextBurst;
            RaisePropertyChanged(nameof(SelectedBurst));

            RebuildVisiblePhotos();

            if (prevPhotoId is not null)
            {
                var found = VisiblePhotos.FirstOrDefault(p => string.Equals(p.AssetId, prevPhotoId, StringComparison.OrdinalIgnoreCase));
                SelectedPhoto = found ?? VisiblePhotos.FirstOrDefault();
            }
            else
            {
                SelectedPhoto = VisiblePhotos.FirstOrDefault();
            }
        }
        finally
        {
            _suppressReGroup = false;
        }
    }

    private void RebuildVisiblePhotos()
    {
        VisiblePhotos.Clear();
        if (_baseReport is null || SelectedBurst is null)
        {
            return;
        }

        IEnumerable<ImageEvaluation> source = SelectedBurst.BurstId == 0
            ? _baseReport.Evaluations
            : _baseReport.Bursts.FirstOrDefault(b => b.BurstId == SelectedBurst.BurstId)?.Evaluations ?? [];

        if (ShowKeepersOnly)
        {
            source = source.Where(e => e.Selected);
        }

        foreach (var eval in source)
        {
            if (_photoById.TryGetValue(eval.Asset.Id, out var vm))
            {
                VisiblePhotos.Add(vm);
            }
        }

        UpdateCompareTarget();
    }

    private void UpdateCompareTarget()
    {
        if (!IsCompareMode || SelectedPhoto is null || _baseReport is null)
        {
            ComparePhoto = null;
            return;
        }

        var burst = _baseReport.Bursts.FirstOrDefault(b => b.BurstId == SelectedPhoto.BurstId);
        if (burst is null || burst.Evaluations.Count < 2)
        {
            ComparePhoto = null;
            return;
        }

        // Compare against the highest-ranked OTHER frame in the same burst (or runner-up when viewing rank #1).
        var other = burst.Evaluations.FirstOrDefault(e =>
            !string.Equals(e.Asset.Id, SelectedPhoto.AssetId, StringComparison.OrdinalIgnoreCase));

        ComparePhoto = other is not null && _photoById.TryGetValue(other.Asset.Id, out var vm)
            ? vm
            : null;
    }

    private async Task LoadAllThumbnailsAsync(List<string> rawPaths, CancellationToken token)
    {
        await Parallel.ForEachAsync(rawPaths,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 6), CancellationToken = token },
            async (path, _) =>
            {
                var bmp = _previewService.GetOrLoadThumbnail(path);
                if (bmp is null)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_photoById.TryGetValue(path, out var vm))
                    {
                        vm.Thumbnail = bmp;
                    }

                    foreach (var b in Bursts)
                    {
                        if (string.Equals(b.RepresentativeRawPath, path, StringComparison.OrdinalIgnoreCase))
                        {
                            b.RepresentativeThumbnail = bmp;
                        }
                    }
                });
            });
    }

    private async Task LoadLoupeImageAsync(PhotoItemViewModel? photo, bool isCompare)
    {
        if (photo is null)
        {
            if (isCompare) CompareBitmap = null;
            else
            {
                LoupeBitmap = null;
                LoupeSourceLabel = "";
            }
            return;
        }

        string targetId = photo.AssetId;
        var mode = SelectedDecodeMode;

        if (!isCompare)
        {
            LoupeSourceLabel = $"Decoding RAW ({mode})…";
        }

        var bmp = await Task.Run(() => _previewService.GetOrLoadDecodedRaw(photo.Evaluation.Asset, mode));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (isCompare)
            {
                if (ComparePhoto?.AssetId == targetId)
                {
                    CompareBitmap = bmp;
                }
            }
            else if (SelectedPhoto?.AssetId == targetId)
            {
                LoupeBitmap = bmp;
                LoupeSourceLabel = bmp is null
                    ? "Preview unavailable"
                    : $"Decoded RAW ({mode}) · {bmp.PixelSize.Width}×{bmp.PixelSize.Height}";
            }
        });
    }

    private BurstGroupingOptions BuildBurstOptions() => new()
    {
        Mode = SelectedBurstMode,
        MaxGap = BurstGapSeconds > 0 ? TimeSpan.FromSeconds(BurstGapSeconds) : TimeSpan.Zero,
        MaxHashDistance = MaxHashDistance
    };

    private SelectionOptions BuildSelectionOptions()
    {
        double? pct = ParseOptionalDouble(MinBurstPctText);
        return new SelectionOptions
        {
            TopPerBurst = TopPerBurst,
            MinBurstRelativeFraction = pct.HasValue ? Math.Clamp(pct.Value, 0, 100) / 100.0 : null
        };
    }

    private static double? ParseOptionalDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return double.TryParse(text.Trim(), out double d) ? d : null;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _previewService.Dispose();
    }
}
