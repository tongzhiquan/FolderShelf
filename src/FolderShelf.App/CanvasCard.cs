using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FolderShelf.App;

public sealed class CanvasCard : Border
{
    private static readonly DependencyPropertyKey IsPressedKey = DependencyProperty.RegisterReadOnly(
        nameof(IsPressed), typeof(bool), typeof(CanvasCard), new PropertyMetadata(false));
    public static readonly DependencyProperty IsPressedProperty = IsPressedKey.DependencyProperty;
    private static readonly DependencyPropertyKey IsDraggingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsDragging), typeof(bool), typeof(CanvasCard), new PropertyMetadata(false));
    public static readonly DependencyProperty IsDraggingProperty = IsDraggingKey.DependencyProperty;

    public bool IsPressed => (bool)GetValue(IsPressedProperty);
    public bool IsDragging => (bool)GetValue(IsDraggingProperty);

    public CanvasCard()
    {
        RequestBringIntoView += (_, e) =>
        {
            // Pointer selection must not scroll a clipped card out from under
            // the grab point. Unpressed keyboard focus still reveals the card.
            if (IsPressed || IsDragging || Mouse.LeftButton == MouseButtonState.Pressed) e.Handled = true;
        };
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        // Child buttons keep their own click feedback and must not start a card press.
        var source = e.OriginalSource as DependencyObject;
        while (source != null && source != this)
        {
            if (source is Button) return;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        SetValue(IsPressedKey, true);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        ReleasePress();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsDragging) ReleasePress();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        SetDragging(false);
    }

    internal void SetDragging(bool value)
    {
        SetValue(IsDraggingKey, value);
        if (!value) ReleasePress();
    }

    internal void ReleasePress() => SetValue(IsPressedKey, false);
}
