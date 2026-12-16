using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;
using YuGiOhOverlay.Infrastructure;
using YuGiOhOverlay.Windows;
using Point = System.Windows.Point;

namespace YuGiOhOverlay.UI;

public sealed class CalibrationWindow : Window
{
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle _rectangle = new() { StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(45, 114, 227, 194)) };
    private readonly TextBlock _hint = new()
    {
        Background = new SolidColorBrush(Color.FromRgb(15, 30, 45)),
        Padding = new Thickness(12),
        FontSize = 15,
        TextWrapping = TextWrapping.Wrap,
        IsHitTestVisible = false
    };
    private readonly ClientGeometry _geometry;
    private readonly ObservationArea _area;
    private readonly CaptureProfile? _other;
    private readonly int _maximumPixels;
    private Point? _start;
    private CaptureProfile? _candidate;
    internal CaptureProfile? Selection { get; private set; }

    internal static (CaptureProfile Profile, int Width, int Height)? SelectRegion(Window configuration, TargetWindow target,
        ObservationArea area, AssistantSettings settings)
    {
        WindowCatalog.ShowForCalibration(target);
        configuration.Hide();
        try
        {
            var geometry = WindowCatalog.Geometry(target);
            var dialog = new CalibrationWindow(geometry, area, settings);
            if (dialog.ShowDialog() != true || dialog.Selection is not { } profile) return null;
            if (WindowCatalog.Geometry(target) != geometry)
                throw new InvalidOperationException("La fenêtre a bougé. Recommence la calibration.");
            var bounds = profile.CaptureBounds(geometry, settings.Recognition.MaximumImagePixels, area);
            return (profile, bounds.Width, bounds.Height);
        }
        finally
        {
            configuration.Show();
            configuration.Activate();
        }
    }

    internal CalibrationWindow(ClientGeometry geometry, ObservationArea area, AssistantSettings settings)
    {
        _geometry = geometry;
        _area = area;
        var field = area == ObservationArea.AlliedField;
        var other = field ? settings.Capture : settings.FieldCapture;
        var previous = field ? settings.FieldCapture : settings.Capture;
        _other = other?.Matches(geometry) == true ? other : null;
        _maximumPixels = settings.Recognition.MaximumImagePixels;
        Title = area == ObservationArea.AlliedField ? "Calibration du terrain allié" : "Calibration de la main";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(28, 0, 8, 15));
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;
        Content = _canvas;

        if (_other is not null) AddOutline(_other.Hand, Brushes.Gold);
        if (previous?.Matches(geometry) == true) AddOutline(previous.Hand, Brushes.Aquamarine);
        _canvas.Children.Add(_rectangle);
        _canvas.Children.Add(_hint);
        Canvas.SetLeft(_hint, 12);
        Canvas.SetTop(_hint, 12);
        _canvas.SizeChanged += (_, _) => _hint.MaxWidth = Math.Max(0, _canvas.ActualWidth - 24);
        ShowHint((field ? "Trace ton terrain sans la main ni le terrain adverse."
            : "Trace toute ta main, illustrations comprises.")
            + (previous?.Matches(geometry) == true ? " Zone mémorisée en vert." : ""));
        Loaded += (_, _) => OverlayNative.Position(new WindowInteropHelper(this).Handle,
            geometry.X, geometry.Y, geometry.Width, geometry.Height);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
            else if (e.Key == Key.Enter && _start is null && _candidate is not null) Accept(_candidate);
        };
        PreviewMouseLeftButtonDown += (_, e) => BeginSelection(e.GetPosition(_canvas));
        PreviewMouseMove += (_, e) => UpdateSelection(e.GetPosition(_canvas));
        PreviewMouseLeftButtonUp += (_, e) => FinishSelection(e.GetPosition(_canvas));
        LostMouseCapture += (_, _) =>
        {
            if (_start is null) return;
            _start = null;
            if (_candidate is not null) ShowHint("Tracé interrompu. Appuie sur Entrée pour le valider ou recommence.");
            else ShowHint("Tracé interrompu. Recommence la sélection.", true);
        };
    }

    private void AddOutline(NormalizedRect roi, SolidColorBrush color)
    {
        var outline = new Rectangle
        {
            Stroke = color,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            Fill = new SolidColorBrush(color.Color) { Opacity = .12 },
            IsHitTestVisible = false
        };
        _canvas.Children.Add(outline);
        _canvas.SizeChanged += (_, _) =>
        {
            Canvas.SetLeft(outline, roi.X * _canvas.ActualWidth);
            Canvas.SetTop(outline, roi.Y * _canvas.ActualHeight);
            outline.Width = roi.Width * _canvas.ActualWidth;
            outline.Height = roi.Height * _canvas.ActualHeight;
        };
    }

    internal void BeginSelection(Point start)
    {
        _candidate = null;
        if (CaptureMouse()) _start = start;
        else ShowHint("Impossible de démarrer le tracé. Réessaie dans la fenêtre du jeu.", true);
    }

    internal void FinishSelection(Point end)
    {
        if (_start is not { } start) return;
        _start = null;
        ReleaseMouseCapture();
        _candidate = Draw(start, end);
        if (_candidate is not null) Accept(_candidate);
    }

    internal void UpdateSelection(Point end)
    {
        if (_start is { } start) _candidate = Draw(start, end);
    }

    private void Accept(CaptureProfile selection)
    {
        Selection = selection;
        DialogResult = true;
    }

    private void ShowHint(string text, bool invalid = false)
    {
        _hint.Foreground = invalid ? Brushes.LightSalmon : Brushes.White;
        _rectangle.Stroke = invalid ? Brushes.LightSalmon : Brushes.Aquamarine;
        _hint.Text = text + "  ·  Échap pour annuler";
    }

    internal CaptureProfile? Draw(Point start, Point end)
    {
        var width = _canvas.ActualWidth;
        var height = _canvas.ActualHeight;
        if (width <= 0 || height <= 0) return null;
        Point Clamp(Point point) => new(Math.Clamp(point.X, 0, width), Math.Clamp(point.Y, 0, height));
        var rect = new Rect(Clamp(start), Clamp(end));
        Canvas.SetLeft(_rectangle, rect.Left);
        Canvas.SetTop(_rectangle, rect.Top);
        _rectangle.Width = rect.Width;
        _rectangle.Height = rect.Height;

        var profile = new CaptureProfile(new(rect.Left / width, rect.Top / height, rect.Width / width, rect.Height / height),
            _geometry.Width / (double)_geometry.Height, _geometry.Dpi);
        var bounds = profile.Bounds(_geometry);
        if (bounds.Width < 20 || bounds.Height < 20)
        {
            ShowHint("Zone trop petite. Trace un rectangle plus grand.", true);
            return null;
        }
        if (_other is not null && bounds.IntersectsWith(_other.Bounds(_geometry)))
        {
            ShowHint(_area == ObservationArea.AlliedField
                ? "La sélection recouvre la main en jaune. Retrace le terrain au-dessus."
                : "La sélection recouvre le terrain en jaune. Retrace la main en dessous.", true);
            return null;
        }
        if ((long)bounds.Width * bounds.Height > _maximumPixels)
        {
            ShowHint("Zone trop grande pour l’analyse. Réduis le rectangle.", true);
            return null;
        }
        ShowHint($"{Title} · {bounds.Width} × {bounds.Height} px · Relâche pour valider");
        return profile;
    }
}
