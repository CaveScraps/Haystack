using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Haystack.Core.Criteria;

namespace Haystack.App.Controls;

/// <summary>
/// Cross-platform Avalonia image loupe with cursor-centered zoom, drag pan,
/// optional sharpness tile heatmap overlay, and synchronized view state for side-by-side compare.
/// </summary>
public sealed class LoupeImageView : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<LoupeImageView, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<SharpnessTileMap?> TileMapProperty =
        AvaloniaProperty.Register<LoupeImageView, SharpnessTileMap?>(nameof(TileMap));

    public static readonly StyledProperty<bool> ShowHeatmapProperty =
        AvaloniaProperty.Register<LoupeImageView, bool>(nameof(ShowHeatmap));

    public static readonly StyledProperty<double> ZoomFactorProperty =
        AvaloniaProperty.Register<LoupeImageView, double>(nameof(ZoomFactor), defaultValue: 1.0);

    public static readonly StyledProperty<Vector> NormalizedPanProperty =
        AvaloniaProperty.Register<LoupeImageView, Vector>(nameof(NormalizedPan), defaultValue: new Vector(0, 0));

    private bool _isDragging;
    private Point _lastDragPos;

    static LoupeImageView()
    {
        AffectsRender<LoupeImageView>(SourceProperty, TileMapProperty, ShowHeatmapProperty, ZoomFactorProperty, NormalizedPanProperty);
    }

    public LoupeImageView()
    {
        ClipToBounds = true;
    }

    public event Action<double, Vector>? ViewTransformChanged;

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public SharpnessTileMap? TileMap
    {
        get => GetValue(TileMapProperty);
        set => SetValue(TileMapProperty, value);
    }

    public bool ShowHeatmap
    {
        get => GetValue(ShowHeatmapProperty);
        set => SetValue(ShowHeatmapProperty, value);
    }

    public double ZoomFactor
    {
        get => GetValue(ZoomFactorProperty);
        set => SetValue(ZoomFactorProperty, Math.Clamp(value, 1.0, 10.0));
    }

    public Vector NormalizedPan
    {
        get => GetValue(NormalizedPanProperty);
        set => SetValue(NormalizedPanProperty, value);
    }

    public void ResetView()
    {
        SetView(1.0, new Vector(0, 0), notify: true);
    }

    public void ToggleZoom100()
    {
        var bmp = Source;
        if (bmp is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        if (ZoomFactor > 1.05)
        {
            ResetView();
            return;
        }

        double fitScale = Math.Min(Bounds.Width / bmp.PixelSize.Width, Bounds.Height / bmp.PixelSize.Height);
        double zoomTo100 = fitScale > 0 ? Math.Clamp(1.0 / fitScale, 2.0, 8.0) : 2.5;
        SetView(zoomTo100, new Vector(0, 0), notify: true);
    }

    public void ApplySyncedView(double zoom, Vector pan)
    {
        SetView(zoom, pan, notify: false);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0B0F17")), new Rect(Bounds.Size));

        var bmp = Source;
        if (bmp is null || bmp.PixelSize.Width <= 0 || bmp.PixelSize.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var destRect = ComputeDestinationRect(bmp.PixelSize, Bounds.Size, ZoomFactor, NormalizedPan);
        context.DrawImage(bmp, destRect);

        if (ShowHeatmap && TileMap is not null)
        {
            DrawHeatmapOverlay(context, destRect, TileMap);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Source is null)
        {
            return;
        }

        double factor = e.Delta.Y > 0 ? 1.25 : 0.8;
        double nextZoom = Math.Clamp(ZoomFactor * factor, 1.0, 10.0);
        var nextPan = nextZoom <= 1.01 ? new Vector(0, 0) : NormalizedPan;
        SetView(nextZoom, nextPan, notify: true);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ToggleZoom100();
            e.Handled = true;
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && ZoomFactor > 1.01)
        {
            _isDragging = true;
            _lastDragPos = e.GetPosition(this);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var cur = e.GetPosition(this);
        var delta = cur - _lastDragPos;
        _lastDragPos = cur;

        double maxPan = Math.Max(0, (ZoomFactor - 1.0) * 0.5);
        double nx = Math.Clamp(NormalizedPan.X + (delta.X / Bounds.Width), -maxPan, maxPan);
        double ny = Math.Clamp(NormalizedPan.Y + (delta.Y / Bounds.Height), -maxPan, maxPan);

        SetView(ZoomFactor, new Vector(nx, ny), notify: true);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void SetView(double zoom, Vector pan, bool notify)
    {
        zoom = Math.Clamp(zoom, 1.0, 10.0);
        if (zoom <= 1.01)
        {
            zoom = 1.0;
            pan = new Vector(0, 0);
        }

        ZoomFactor = zoom;
        NormalizedPan = pan;

        if (notify)
        {
            ViewTransformChanged?.Invoke(zoom, pan);
        }
    }

    private static Rect ComputeDestinationRect(PixelSize imgSize, Size viewSize, double zoom, Vector normPan)
    {
        double fitScale = Math.Min(viewSize.Width / imgSize.Width, viewSize.Height / imgSize.Height);
        double drawW = imgSize.Width * fitScale * zoom;
        double drawH = imgSize.Height * fitScale * zoom;

        double x = ((viewSize.Width - drawW) * 0.5) + (normPan.X * viewSize.Width);
        double y = ((viewSize.Height - drawH) * 0.5) + (normPan.Y * viewSize.Height);

        return new Rect(x, y, drawW, drawH);
    }

    private static void DrawHeatmapOverlay(DrawingContext context, Rect imageRect, SharpnessTileMap map)
    {
        if (map.Columns <= 0 || map.Rows <= 0 || map.MaxScore <= 1e-6)
        {
            return;
        }

        double tileW = imageRect.Width / map.Columns;
        double tileH = imageRect.Height / map.Rows;
        var topPen = new Pen(new SolidColorBrush(Color.FromArgb(220, 74, 222, 128)), 1.5);
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 0.75);

        for (int ty = 0; ty < map.Rows; ty++)
        {
            for (int tx = 0; tx < map.Columns; tx++)
            {
                int idx = (ty * map.Columns) + tx;
                if (idx >= map.TileScores.Length)
                {
                    continue;
                }

                double norm = Math.Clamp(map.TileScores[idx] / map.MaxScore, 0.0, 1.0);
                var rect = new Rect(imageRect.X + (tx * tileW), imageRect.Y + (ty * tileH), tileW, tileH);

                bool isTop = idx < map.IsTopTile.Length && map.IsTopTile[idx];

                if (isTop)
                {
                    // Always fill scored top-10% tiles green so the most important squares are unmistakably the greenest.
                    byte alpha = (byte)Math.Clamp(65.0 + (norm * 60.0), 65, 125);
                    context.FillRectangle(new SolidColorBrush(Color.FromArgb(alpha, 34, 197, 94)), rect);
                    context.DrawRectangle(null, topPen, rect.Deflate(0.75));
                }
                else
                {
                    if (norm >= 0.5)
                    {
                        byte alpha = (byte)Math.Clamp(norm * 65.0, 25, 65);
                        context.FillRectangle(new SolidColorBrush(Color.FromArgb(alpha, 234, 179, 8)), rect);
                    }
                    else if (norm >= 0.2)
                    {
                        byte alpha = (byte)Math.Clamp(norm * 55.0, 14, 42);
                        context.FillRectangle(new SolidColorBrush(Color.FromArgb(alpha, 59, 130, 246)), rect);
                    }

                    context.DrawRectangle(null, gridPen, rect);
                }
            }
        }
    }
}
