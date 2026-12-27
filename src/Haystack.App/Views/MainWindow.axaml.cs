using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Haystack.App.ViewModels;

namespace Haystack.App.Views;

public sealed partial class MainWindow : Window
{
    private bool _syncingZoom;

    public MainWindow()
    {
        InitializeComponent();

        CompareLeftLoupe.ViewTransformChanged += (zoom, pan) => SyncLoupes(CompareRightLoupe, zoom, pan);
        CompareRightLoupe.ViewTransformChanged += (zoom, pan) => SyncLoupes(CompareLeftLoupe, zoom, pan);

        PrimaryLoupe.FocusRegionMoved += async region =>
        {
            if (Vm is not null)
            {
                await Vm.MoveFocusRegionAsync(Vm.SelectedPhoto, region);
            }
        };

        CompareLeftLoupe.FocusRegionMoved += async region =>
        {
            if (Vm is not null)
            {
                await Vm.MoveFocusRegionAsync(Vm.SelectedPhoto, region);
            }
        };

        CompareRightLoupe.FocusRegionMoved += async region =>
        {
            if (Vm is not null)
            {
                await Vm.MoveFocusRegionAsync(Vm.ComparePhoto, region);
            }
        };
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void SyncLoupes(Controls.LoupeImageView target, double zoom, Vector pan)
    {
        if (_syncingZoom)
        {
            return;
        }
        _syncingZoom = true;
        try
        {
            target.ApplySyncedView(zoom, pan);
        }
        finally
        {
            _syncingZoom = false;
        }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select folder containing RAW burst photos",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            var path = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                Vm.InputDirectory = path;
                await Vm.AnalyzeAsync();
            }
        }
    }

    private async void OnAnalyzeClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            await Vm.AnalyzeAsync();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Vm?.CancelAnalysis();

    private void OnMarkKeepClick(object? sender, RoutedEventArgs e) => Vm?.SetManualOverride(Vm.SelectedPhoto, keep: true);

    private void OnMarkSkipClick(object? sender, RoutedEventArgs e) => Vm?.SetManualOverride(Vm.SelectedPhoto, keep: false);

    private void OnClearOverridesClick(object? sender, RoutedEventArgs e) => Vm?.ClearManualOverrides();

    private async void OnApplyTargetToBurstClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            await Vm.ApplyTargetToBurstAsync();
        }
    }

    private async void OnResetTargetClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            await Vm.ResetFocusTargetAsync();
        }
    }

    private async void OnPlaceTargetClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            await Vm.PlaceManualTargetAsync();
        }
    }

    private void OnToggleZoomClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.IsCompareMode == true)
        {
            CompareLeftLoupe.ToggleZoom100();
            SyncLoupes(CompareRightLoupe, CompareLeftLoupe.ZoomFactor, CompareLeftLoupe.NormalizedPan);
        }
        else
        {
            PrimaryLoupe.ToggleZoom100();
        }
    }

    private void OnExportXmpClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.StatusText = Vm.WriteXmp(rating: 5);
    }

    private async void OnCopyKeepersClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose destination folder for selected RAW keepers",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            var path = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                Vm.StatusText = Vm.CopyKeepers(path);
            }
        }
    }

    private async void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export CSV report",
            SuggestedFileName = "haystack-report.csv",
            DefaultExtension = "csv"
        });

        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            Vm.StatusText = Vm.ExportCsv(path);
        }
    }

    private async void OnExportJsonClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export JSON report",
            SuggestedFileName = "haystack-report.json",
            DefaultExtension = "json"
        });

        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            Vm.StatusText = Vm.ExportJson(path);
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Don't hijack typing inside text boxes or numeric inputs.
        if (e.Source is TextBox or NumericUpDown || Vm is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                Vm.NavigatePhoto(-1);
                e.Handled = true;
                break;
            case Key.Right:
                Vm.NavigatePhoto(1);
                e.Handled = true;
                break;
            case Key.Up:
                Vm.NavigateBurst(-1);
                e.Handled = true;
                break;
            case Key.Down:
                Vm.NavigateBurst(1);
                e.Handled = true;
                break;
            case Key.P:
            case Key.Space:
                Vm.SetManualOverride(Vm.SelectedPhoto, keep: true);
                e.Handled = true;
                break;
            case Key.X:
                Vm.SetManualOverride(Vm.SelectedPhoto, keep: false);
                e.Handled = true;
                break;
            case Key.H:
                Vm.ShowHeatmap = !Vm.ShowHeatmap;
                e.Handled = true;
                break;
            case Key.F:
                Vm.ShowFocusBox = !Vm.ShowFocusBox;
                e.Handled = true;
                break;
            case Key.C:
                Vm.IsCompareMode = !Vm.IsCompareMode;
                e.Handled = true;
                break;
            case Key.Z:
                OnToggleZoomClick(sender, e);
                e.Handled = true;
                break;
        }
    }
}
