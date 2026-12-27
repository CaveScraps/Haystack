using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Haystack.Core.Criteria;
using Haystack.Core.Models;

namespace Haystack.App.Controls;

/// <summary>
/// Cross-platform Avalonia image loupe with cursor-centered zoom, drag pan,
/// optional sharpness tile heatmap overlay, draggable AF target box with smooth halo ring,
/// and synchronized view state for side-by-side compare.
/// </summary>
public sealed class LoupeImageView : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<LoupeImageView, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<SharpnessTileMap?> TileMapProperty =
        AvaloniaProperty.Register<LoupeImageView, SharpnessTileMap?>(nameof(TileMap));

    public static readonly StyledProperty<bool> ShowHeatmapProperty =
        AvaloniaProperty.Register<LoupeImageView, bool>(nameof(ShowHeatmap));

    public static readonly StyledProperty<IReadOnlyList<FocusRegion>?> FocusRegionsProperty =
        AvaloniaProperty.Register<LoupeImageView, IReadOnlyList<FocusRegion>?>(nameof(FocusRegions));

    public static readonly StyledProperty<bool> ShowFocusBoxProperty =
        AvaloniaProperty.Register<LoupeImageView, bool>(nameof(ShowFocusBox), defaultValue: true);

    public static readonly StyledProperty<double> FocusHaloProperty =
        AvaloniaProperty.Register<LoupeImageView, double>(nameof(FocusHalo), defaultValue: 0.75);

    public static readonly StyledProperty<double> ZoomFactorProperty =
        AvaloniaProperty.Register<LoupeImageView, double>(nameof(ZoomFactor), defaultValue: 1.0);

    public static readonly StyledProperty<Vector> NormalizedPanProperty =
        AvaloniaProperty.Register<LoupeImageView, Vector>(nameof(NormalizedPan), defaultValue: new Vector(0, 0));

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor DefaultCursor = Cursor.Default;

    private bool _isPanning;
    private Point _lastDragPos;

    private bool _isDraggingFocusBox;
    private FocusRegion? _draggedRegion;
    private Vector _dragCenterOffsetNorm;
    private bool _isHoveringFocusBox;

    static LoupeImageView()
    {
        AffectsRender<LoupeImageView>(
            SourceProperty,
            TileMapProperty,
            ShowHeatmapProperty,
            FocusRegionsProperty,
            ShowFocusBoxProperty,
            FocusHaloProperty,
            ZoomFactorProperty,
            NormalizedPanProperty);
    }

    public LoupeImageView()
    {
        ClipToBounds = true;
    }

    public event Action<double, Vector>? ViewTransformChanged;
    public event Action<FocusRegion>? FocusRegionMoved;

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

    public IReadOnlyList<FocusRegion>? FocusRegions
    {
        get => GetValue(FocusRegionsProperty);
        set => SetValue(FocusRegionsProperty, value);
    }

    public bool ShowFocusBox
    {
        get => GetValue(ShowFocusBoxProperty);
        set => SetValue(ShowFocusBoxProperty, value);
    }

    public double FocusHalo
    {
        get => GetValue(FocusHaloProperty);
        set => SetValue(FocusHaloProperty, Math.Max(0.0, value));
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

        if (ShowFocusBox)
        {
            var regions = _draggedRegion is not null ? [_draggedRegion] : FocusRegions;
            if (regions is { Count: > 0 })
            {
                DrawFocusRegions(context, destRect, regions, FocusHalo, _isHoveringFocusBox || _isDraggingFocusBox);
            }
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

        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var pos = e.GetPosition(this);

        if (e.ClickCount == 2)
        {
            ToggleZoom100();
            e.Handled = true;
            return;
        }

        // Check if the user grabbed the AF target box to drag it to a new subject position.
        if (ShowFocusBox && TryGetCurrentImageRect(out var imgRect) && TryHitTestFocusBox(pos, imgRect, out var hitRegion))
        {
            double nx = (pos.X - imgRect.X) / imgRect.Width;
            double ny = (pos.Y - imgRect.Y) / imgRect.Height;
            _dragCenterOffsetNorm = new Vector(hitRegion.CenterX - nx, hitRegion.CenterY - ny);
            _draggedRegion = hitRegion;
            _isDraggingFocusBox = true;
            Cursor = MoveCursor;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (ZoomFactor > 1.01)
        {
            _isPanning = true;
            _lastDragPos = pos;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (_isDraggingFocusBox && _draggedRegion is not null && TryGetCurrentImageRect(out var imgRect))
        {
            double nx = ((pos.X - imgRect.X) / imgRect.Width) + _dragCenterOffsetNorm.X;
            double ny = ((pos.Y - imgRect.Y) / imgRect.Height) + _dragCenterOffsetNorm.Y;
            double halfW = _draggedRegion.Width * 0.5;
            double halfH = _draggedRegion.Height * 0.5;

            _draggedRegion = _draggedRegion with
            {
                CenterX = Math.Clamp(nx, halfW, 1.0 - halfW),
                CenterY = Math.Clamp(ny, halfH, 1.0 - halfH),
                IsInFocus = true,
                IsSelected = true,
                Source = "Manual target"
            };
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isPanning && Bounds.Width > 0 && Bounds.Height > 0)
        {
            var delta = pos - _lastDragPos;
            _lastDragPos = pos;

            double maxPan = Math.Max(0, (ZoomFactor - 1.0) * 0.5);
            double nx = Math.Clamp(NormalizedPan.X + (delta.X / Bounds.Width), -maxPan, maxPan);
            double ny = Math.Clamp(NormalizedPan.Y + (delta.Y / Bounds.Height), -maxPan, maxPan);

            SetView(ZoomFactor, new Vector(nx, ny), notify: true);
            e.Handled = true;
            return;
        }

        // Update hover affordance when pointing over the draggable AF box.
        bool hovering = ShowFocusBox && TryGetCurrentImageRect(out var rect) && TryHitTestFocusBox(pos, rect, out _);
        if (hovering != _isHoveringFocusBox)
        {
            _isHoveringFocusBox = hovering;
            Cursor = hovering ? MoveCursor : DefaultCursor;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_isDraggingFocusBox)
        {
            var moved = _draggedRegion;
            _isDraggingFocusBox = false;
            _draggedRegion = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            e.Handled = true;

            if (moved is not null)
            {
                FocusRegionMoved?.Invoke(moved);
            }
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private bool TryGetCurrentImageRect(out Rect imageRect)
    {
        var bmp = Source;
        if (bmp is null || bmp.PixelSize.Width <= 0 || bmp.PixelSize.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            imageRect = default;
            return false;
        }

        imageRect = ComputeDestinationRect(bmp.PixelSize, Bounds.Size, ZoomFactor, NormalizedPan);
        return imageRect.Width > 0 && imageRect.Height > 0;
    }

    private bool TryHitTestFocusBox(Point pos, Rect imageRect, out FocusRegion hitRegion)
    {
        hitRegion = null!;
        var regions = FocusRegions;
        if (regions is null || regions.Count == 0)
        {
            return false;
        }

        // Small grab slack makes narrow AF boxes easy to pick up.
        const double slack = 6.0;
        foreach (var r in regions)
        {
            var rect = ToScreenRect(imageRect, r).Inflate(slack);
            if (rect.Contains(pos))
            {
                hitRegion = r;
                return true;
            }
        }

        return false;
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

    private static Rect ToScreenRect(Rect imageRect, FocusRegion r) => new(
        imageRect.X + (r.Left * imageRect.Width),
        imageRect.Y + (r.Top * imageRect.Height),
        r.Width * imageRect.Width,
        r.Height * imageRect.Height);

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

    private static void DrawFocusRegions(
        DrawingContext context,
        Rect imageRect,
        IReadOnlyList<FocusRegion> regions,
        double haloFraction,
        bool highlightInteractive)
    {
        var primaryColor = Color.FromArgb(245, 56, 189, 248);
        var primaryPen = new Pen(new SolidColorBrush(primaryColor), highlightInteractive ? 2.8 : 2.2);
        var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(145, 56, 189, 248)), 1.3, dashStyle: DashStyle.Dash);
        var hoverFill = highlightInteractive ? new SolidColorBrush(Color.FromArgb(30, 56, 189, 248)) : null;

        foreach (var r in regions)
        {
            if (haloFraction > 0)
            {
                var outer = r.WithPadding(haloFraction);
                context.DrawRectangle(null, haloPen, ToScreenRect(imageRect, outer));
            }

            var rect = ToScreenRect(imageRect, r);
            context.DrawRectangle(hoverFill, primaryPen, rect);

            // Subtle corner center dot makes dragging affordance obvious when hovered/dragged.
            if (highlightInteractive)
            {
                var center = rect.Center;
                context.DrawEllipse(new SolidColorBrush(primaryColor), null, center, 3.0, 3.0);
            }
        }
    }
}
