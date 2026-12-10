using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FolderShelf.Core;

namespace FolderShelf.App;

public sealed class SettingsDialog : Window
{
    private readonly ComboBox _alignment = new() { Name = "DropAlignmentBox" };
    private readonly ComboBox _panButtons = new() { Name = "CanvasPanButtonsBox" };
    private readonly ComboBox _canvasRange = new() { Name = "CanvasRangeBox" };
    private readonly CheckBox _confirm = new() { Name = "ConfirmRemovalBox", Content = "移除收藏前确认", Margin = new(0, 0, 0, 16) };
    private readonly CheckBox _topmost = new() { Name = "AlwaysOnTopBox", Content = "窗口置顶", Margin = new(0, 0, 0, 4) };
    private readonly ComboBox _timeout = new() { Name = "PathTimeoutBox" };
    public UserPreferences Preferences { get; }
    public bool Saved { get; private set; }

    public SettingsDialog(Window owner, UserPreferences preferences)
    {
        Owner = owner;
        SetResourceReference(StyleProperty, typeof(Window));
        Preferences = preferences.Copy();
        Title = "设置";
        Width = 460;
        MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 40);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new(26) };
        var surface = new Grid { Background = Brushes.White };
        surface.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }); Content = surface;
        panel.Children.Add(new TextBlock { Text = "设置", FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 22) });
        panel.Children.Add(new TextBlock { Text = "画布拖入对齐", Margin = new(0, 0, 0, 8) });
        _alignment.Items.Add(new ComboBoxItem { Content = "卡片中心对准鼠标", Tag = CanvasDropAlignment.Center });
        _alignment.Items.Add(new ComboBoxItem { Content = "卡片左上角对准鼠标", Tag = CanvasDropAlignment.TopLeft });
        _alignment.SelectedIndex = preferences.DropAlignment == CanvasDropAlignment.TopLeft ? 1 : 0;
        panel.Children.Add(_alignment);
        panel.Children.Add(new TextBlock { Text = "靠近画布边缘时会限制在非负坐标内。", FontSize = 11, Foreground = (Brush)FindResource("Muted"), Margin = new(0, 7, 0, 22) });
        panel.Children.Add(new TextBlock { Text = "空白处拖动画布", Margin = new(0, 0, 0, 8) });
        foreach (var (label, value) in new[] { ("左键或中键", CanvasPanButtons.LeftOrMiddle), ("左键", CanvasPanButtons.Left), ("中键", CanvasPanButtons.Middle), ("无（关闭拖动）", CanvasPanButtons.None) })
            _panButtons.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        _panButtons.SelectedItem = _panButtons.Items.Cast<ComboBoxItem>().Single(i => (CanvasPanButtons)i.Tag == preferences.PanButtons);
        panel.Children.Add(_panButtons);
        panel.Children.Add(new TextBlock { Text = "画布范围", Margin = new(0, 18, 0, 8) });
        _canvasRange.Items.Add(new ComboBoxItem { Content = "扩展范围（四周留白）", Tag = CanvasRangeMode.Expanded });
        _canvasRange.Items.Add(new ComboBoxItem { Content = "内容范围（原模式）", Tag = CanvasRangeMode.Content });
        _canvasRange.SelectedIndex = preferences.CanvasRange == CanvasRangeMode.Content ? 1 : 0;
        panel.Children.Add(_canvasRange);
        panel.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new(0, 22, 0, 20) });
        _confirm.IsChecked = preferences.ConfirmRemoval;
        _topmost.IsChecked = preferences.AlwaysOnTop;
        panel.Children.Add(_confirm); panel.Children.Add(_topmost);
        panel.Children.Add(new TextBlock { Text = "单个目录检测超时", Margin = new(0, 20, 0, 8) });
        foreach (var seconds in new[] { 3, 5, 10, 15, 30 }.Append(preferences.PathCheckTimeoutSeconds).Distinct().Order())
            _timeout.Items.Add(new ComboBoxItem { Content = seconds + " 秒", Tag = seconds });
        _timeout.SelectedItem = _timeout.Items.Cast<ComboBoxItem>().Single(i => (int)i.Tag == preferences.PathCheckTimeoutSeconds);
        panel.Children.Add(_timeout);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 26, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 76, Margin = new(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        var save = new Button { Name = "SaveSettingsButton", Content = "保存", IsDefault = true, MinWidth = 76, Style = (Style)FindResource("PrimaryButton") };
        save.Click += (_, _) =>
        {
            Preferences.DropAlignment = (CanvasDropAlignment)((ComboBoxItem)_alignment.SelectedItem).Tag;
            Preferences.PanButtons = (CanvasPanButtons)((ComboBoxItem)_panButtons.SelectedItem).Tag;
            Preferences.CanvasRange = (CanvasRangeMode)((ComboBoxItem)_canvasRange.SelectedItem).Tag;
            Preferences.ConfirmRemoval = _confirm.IsChecked == true;
            Preferences.AlwaysOnTop = _topmost.IsChecked == true;
            Preferences.PathCheckTimeoutSeconds = (int)((ComboBoxItem)_timeout.SelectedItem).Tag;
            Preferences.Validate(); Saved = true; Close();
        };
        buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
    }
}
