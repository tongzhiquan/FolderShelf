using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FolderShelf.App;

public partial class MainWindow
{
    private const double MinimumCanvasZoom = 0.1;
    private const double MaximumCanvasZoom = 3;
    private readonly ScaleTransform _canvasScale = new(1, 1);
    private double _canvasZoom = 1;
    internal double CanvasZoom => _canvasZoom;

    private void ItemsScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (HandleCanvasWheel(e.Delta, Keyboard.Modifiers, e.GetPosition(ItemsScroll))) e.Handled = true;
    }

    internal bool HandleCanvasWheel(int delta, ModifierKeys modifiers, Point viewportPoint)
    {
        if (_library.View != Core.ShelfView.Canvas || delta == 0) return false;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            SetCanvasZoom(_canvasZoom * Math.Pow(1.1, delta / 120d), viewportPoint);
            return true;
        }
        if (!modifiers.HasFlag(ModifierKeys.Shift)) return false;
        ItemsScroll.ScrollToHorizontalOffset(ItemsScroll.HorizontalOffset - delta / 120d * 48);
        return true;
    }

    internal void SetCanvasZoom(double zoom, Point? viewportAnchor = null)
    {
        if (_library.View != Core.ShelfView.Canvas || !double.IsFinite(zoom)) return;
        zoom = Math.Clamp(zoom, MinimumCanvasZoom, MaximumCanvasZoom);
        if (Math.Abs(_canvasZoom - zoom) < 0.000001) return;
        FinishCanvasDrag();
        var anchor = viewportAnchor ?? new Point(ItemsScroll.ViewportWidth / 2, ItemsScroll.ViewportHeight / 2);
        var modelPoint = ItemsScroll.TranslatePoint(anchor, FavoriteItems);
        _canvasZoom = zoom;
        _canvasScale.ScaleX = zoom; _canvasScale.ScaleY = zoom;
        ResizeCanvas(); ItemsScroll.UpdateLayout();
        ItemsScroll.ScrollToHorizontalOffset(modelPoint.X * zoom - anchor.X);
        ItemsScroll.ScrollToVerticalOffset(modelPoint.Y * zoom - anchor.Y);
        ItemsScroll.UpdateLayout();
        UpdateCanvasZoomControls();
    }

    private void UpdateCanvasZoomControls()
    {
        ZoomPercentButton.Content = $"{_canvasZoom * 100:0}%";
        ZoomOutButton.IsEnabled = _canvasZoom > MinimumCanvasZoom + 0.000001;
        ZoomInButton.IsEnabled = _canvasZoom < MaximumCanvasZoom - 0.000001;
        FitCanvasButton.IsEnabled = _visible.Count > 0;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetCanvasZoom(_canvasZoom / 1.1);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetCanvasZoom(_canvasZoom * 1.1);
    private void Zoom100_Click(object sender, RoutedEventArgs e) => SetCanvasZoom(1);
    private void ResetCanvas_Click(object sender, RoutedEventArgs e) => ResetCanvasView();
    private void FitCanvas_Click(object sender, RoutedEventArgs e) => FitCanvasView();

    internal void ResetCanvasView()
    {
        if (_library.View != Core.ShelfView.Canvas) return;
        SetCanvasZoom(1);
        ItemsScroll.ScrollToHorizontalOffset(0); ItemsScroll.ScrollToVerticalOffset(0);
        ItemsScroll.UpdateLayout();
    }

    internal void FitCanvasView()
    {
        if (_library.View != Core.ShelfView.Canvas || _visible.Count == 0) return;
        FinishCanvasDrag();
        var left = _visible.Min(f => f.X);
        var top = _visible.Min(f => f.Y);
        var width = _visible.Max(f => f.X) + 246 - left;
        var height = _visible.Max(f => f.Y) + 156 - top;
        // Leave room for both scrollbars even if changing the zoom reveals one.
        var viewportWidth = Math.Max(1, ItemsScroll.ActualWidth - SystemParameters.VerticalScrollBarWidth - 4);
        var viewportHeight = Math.Max(1, ItemsScroll.ActualHeight - SystemParameters.HorizontalScrollBarHeight);
        var zoom = Math.Min(1, Math.Min((viewportWidth - 48) / width, (viewportHeight - 128) / height));
        SetCanvasZoom(zoom);
        ItemsScroll.ScrollToHorizontalOffset(left * _canvasZoom - (ItemsScroll.ViewportWidth - width * _canvasZoom) / 2);
        // Keep the bottom strip clear for the floating view toolbar.
        ItemsScroll.ScrollToVerticalOffset(top * _canvasZoom - (ItemsScroll.ViewportHeight - 80 - height * _canvasZoom) / 2);
        ItemsScroll.UpdateLayout();
    }
}
