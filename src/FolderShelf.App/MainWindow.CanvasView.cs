using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FolderShelf.Core;

namespace FolderShelf.App;

public partial class MainWindow
{
    private const double MinimumCanvasZoom = 0.1;
    private const double MaximumCanvasZoom = 3;
    private const double CanvasViewPadding = 1200;
    private readonly ScaleTransform _canvasScale = new(1, 1);
    private double _canvasZoom = 1;
    internal double CanvasZoom => _canvasZoom;
    private (ShelfView View, Guid? Group, string Query, CanvasRangeMode Range)? _canvasViewContext;
    private bool _canvasViewResetPending;
    private bool _canvasViewResetQueued;
    private MouseButton? _canvasPanButton;
    private Point _canvasPanStart;
    private Point _canvasPanOffsets;
    internal bool IsCanvasPanning => _canvasPanButton != null;

    private void PrepareCanvasView()
    {
        var context = (_library.View, _library.SelectedGroupId, SearchBox.Text, _library.Preferences.CanvasRange);
        if (_canvasViewContext != context) _canvasViewResetPending = true;
        _canvasViewContext = context;
    }

    private void ScheduleCanvasViewReset()
    {
        if (!_canvasViewResetPending || _canvasViewResetQueued || _library.View != ShelfView.Canvas) return;
        _canvasViewResetQueued = true;
        // Wait for the real viewport, including its scrollbars. Rebuilding items
        // after a drop must not discard an initial reset queued before layout.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _canvasViewResetQueued = false;
            if (!_canvasViewResetPending || !IsVisible || _library.View != ShelfView.Canvas) return;
            _canvasViewResetPending = false;
            PositionInitialCanvasView();
        }));
    }

    private void CanvasViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (BeginCanvasPan(e.ChangedButton, e.GetPosition(ItemsScroll), e.OriginalSource as DependencyObject)) e.Handled = true;
    }

    internal bool BeginCanvasPan(MouseButton button, Point viewportPoint, DependencyObject? source)
    {
        if (_library.View != ShelfView.Canvas || IsCanvasPanning || _canvasDragging ||
            !CanvasPanButtonEnabled(button) || viewportPoint.X < 0 || viewportPoint.Y < 0 ||
            viewportPoint.X >= ItemsScroll.ViewportWidth || viewportPoint.Y >= ItemsScroll.ViewportHeight) return false;
        // Preview input reaches us before cards and buttons. Only blank space
        // belongs to viewport panning, including the empty-state background.
        if (source == null || Ancestor<ButtonBase>(source) != null || Ancestor<ScrollBar>(source) != null ||
            Ancestor<CanvasCard>(source) != null || Ancestor<ContentPresenter>(source)?.Content is Favorite) return false;
        FinishCanvasDrag();
        if (!CanvasViewport.CaptureMouse()) return false;
        _canvasPanButton = button;
        _canvasPanStart = viewportPoint;
        _canvasPanOffsets = new Point(ItemsScroll.HorizontalOffset, ItemsScroll.VerticalOffset);
        CanvasViewport.Cursor = AppCursors.Grabbing;
        CanvasViewport.ForceCursor = true;
        CanvasViewport.Focus();
        return true;
    }

    private bool CanvasPanButtonEnabled(MouseButton button) => _library.Preferences.PanButtons switch
    {
        CanvasPanButtons.Left => button == MouseButton.Left,
        CanvasPanButtons.Middle => button == MouseButton.Middle,
        CanvasPanButtons.LeftOrMiddle => button is MouseButton.Left or MouseButton.Middle,
        _ => false
    };

    private void CanvasViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!IsCanvasPanning) return;
        var pressed = _canvasPanButton == MouseButton.Left ? e.LeftButton : e.MiddleButton;
        UpdateCanvasPan(e.GetPosition(ItemsScroll), pressed == MouseButtonState.Pressed);
        e.Handled = true;
    }

    internal void UpdateCanvasPan(Point viewportPoint, bool buttonPressed)
    {
        if (!IsCanvasPanning) return;
        if (!buttonPressed) { FinishCanvasPan(); return; }
        var delta = viewportPoint - _canvasPanStart;
        ItemsScroll.ScrollToHorizontalOffset(_canvasPanOffsets.X - delta.X);
        ItemsScroll.ScrollToVerticalOffset(_canvasPanOffsets.Y - delta.Y);
    }

    private void CanvasViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_canvasPanButton != e.ChangedButton) return;
        FinishCanvasPan(); e.Handled = true;
    }

    private void CanvasViewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == CanvasViewport) FinishCanvasPan();
    }

    internal void FinishCanvasPan()
    {
        _canvasPanButton = null;
        CanvasViewport.ClearValue(CursorProperty);
        CanvasViewport.ClearValue(ForceCursorProperty);
        if (CanvasViewport.IsMouseCaptured) CanvasViewport.ReleaseMouseCapture();
    }

    private void ItemsScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (HandleCanvasWheel(e.Delta, Keyboard.Modifiers, e.GetPosition(ItemsScroll))) e.Handled = true;
    }

    internal bool HandleCanvasWheel(int delta, ModifierKeys modifiers, Point viewportPoint)
    {
        if (_library.View != Core.ShelfView.Canvas || delta == 0) return false;
        FinishCanvasPan();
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
        FinishCanvasPan();
        var anchor = viewportAnchor ?? new Point(ItemsScroll.ViewportWidth / 2, ItemsScroll.ViewportHeight / 2);
        var modelPoint = ItemsScroll.TranslatePoint(anchor, FavoriteItems);
        _canvasZoom = zoom;
        _canvasScale.ScaleX = zoom; _canvasScale.ScaleY = zoom;
        ResizeCanvas(); ItemsScroll.UpdateLayout();
        PlaceCanvasPoint(modelPoint, anchor);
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
        FinishCanvasPan();
        PositionInitialCanvasView();
    }

    private void PositionInitialCanvasView()
    {
        ItemsScroll.UpdateLayout();
        if (_library.Preferences.CanvasRange == CanvasRangeMode.Expanded)
        {
            var center = _visible.Count == 0 ? new Point(123, 78) : new Point(
                (_visible.Min(f => f.X) + _visible.Max(f => f.X) + 246) / 2,
                (_visible.Min(f => f.Y) + _visible.Max(f => f.Y) + 156) / 2);
            PlaceCanvasPoint(center, new Point(ItemsScroll.ViewportWidth / 2, Math.Max(0, ItemsScroll.ViewportHeight - 80) / 2));
        }
        else
        {
            ItemsScroll.ScrollToHorizontalOffset(0); ItemsScroll.ScrollToVerticalOffset(0);
        }
        ItemsScroll.UpdateLayout();
    }

    private void PlaceCanvasPoint(Point modelPoint, Point viewportPoint)
    {
        var current = FavoriteItems.TranslatePoint(modelPoint, ItemsScroll);
        ItemsScroll.ScrollToHorizontalOffset(ItemsScroll.HorizontalOffset + current.X - viewportPoint.X);
        ItemsScroll.ScrollToVerticalOffset(ItemsScroll.VerticalOffset + current.Y - viewportPoint.Y);
    }

    internal void FitCanvasView()
    {
        if (_library.View != Core.ShelfView.Canvas || _visible.Count == 0) return;
        FinishCanvasDrag();
        FinishCanvasPan();
        var left = _visible.Min(f => f.X);
        var top = _visible.Min(f => f.Y);
        var width = _visible.Max(f => f.X) + 246 - left;
        var height = _visible.Max(f => f.Y) + 156 - top;
        // Leave room for both scrollbars even if changing the zoom reveals one.
        var scrollBarSize = (double)FindResource("ScrollBarSize");
        var viewportWidth = Math.Max(1, ItemsScroll.ActualWidth - scrollBarSize - 4);
        var viewportHeight = Math.Max(1, ItemsScroll.ActualHeight - scrollBarSize);
        var zoom = Math.Min(1, Math.Min((viewportWidth - 48) / width, (viewportHeight - 128) / height));
        SetCanvasZoom(zoom);
        // Keep the bottom strip clear for the floating view toolbar.
        PlaceCanvasPoint(new Point(left + width / 2, top + height / 2),
            new Point(ItemsScroll.ViewportWidth / 2, (ItemsScroll.ViewportHeight - 80) / 2));
        ItemsScroll.UpdateLayout();
    }
}
