namespace Haystack.App.ViewModels;

public sealed class CriterionConfigViewModel : ViewModelBase
{
    private bool _enabled = true;
    private double _weight = 1.0;
    private bool _isRequiredGate = true;
    private double? _minRawScore;
    private readonly Action _onChanged;

    public CriterionConfigViewModel(
        string id,
        string displayName,
        string description,
        Action onChanged,
        double? initialMinRawScore = null)
    {
        Id = id;
        DisplayName = displayName;
        Description = description;
        _onChanged = onChanged;
        _minRawScore = initialMinRawScore;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string Description { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                _onChanged();
            }
        }
    }

    public double Weight
    {
        get => _weight;
        set
        {
            if (SetProperty(ref _weight, value))
            {
                RaisePropertyChanged(nameof(WeightText));
                _onChanged();
            }
        }
    }

    public string WeightText => $"{Weight:F1}";

    public bool IsRequiredGate
    {
        get => _isRequiredGate;
        set
        {
            if (SetProperty(ref _isRequiredGate, value))
            {
                _onChanged();
            }
        }
    }

    public double? MinRawScore
    {
        get => _minRawScore;
        set
        {
            if (SetProperty(ref _minRawScore, value))
            {
                RaisePropertyChanged(nameof(MinRawScoreText));
                _onChanged();
            }
        }
    }

    public string MinRawScoreText
    {
        get => _minRawScore.HasValue ? $"{_minRawScore.Value:F1}" : "";
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                MinRawScore = null;
            }
            else if (double.TryParse(value.Trim(), out double parsed) && parsed >= 0)
            {
                MinRawScore = parsed;
            }
        }
    }
}
