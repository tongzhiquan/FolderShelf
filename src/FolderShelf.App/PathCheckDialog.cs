using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FolderShelf.Core;

namespace FolderShelf.App;

public sealed record PathCheckRow(PathCheckResult Result)
{
    public string Name => Result.Target.Name;
    public string Path => Result.Target.Path;
    public string Detail => Result.Detail;
    public string Status => Result.Health switch
    {
        PathHealth.Available => "正常",
        PathHealth.Missing => "已不存在",
        PathHealth.Unavailable => "不可访问",
        PathHealth.TimedOut => "超时",
        _ => "未检测"
    };
}

public sealed class PathCheckDialog : Window
{
    private readonly PathTarget[] _targets;
    private readonly PathHealthChecker _checker;
    private readonly TimeSpan _timeout;
    private readonly ObservableCollection<PathCheckRow> _rows = [];
    private readonly DataGrid _table = new() { Name = "PathResultsTable", IsReadOnly = true, AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, RowHeight = 38,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(232, 235, 240)),
        Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(232, 235, 240)) };
    private readonly TextBlock _summary = new() { Name = "CheckSummary", Margin = new(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Height = 4, Margin = new(0, 0, 0, 14) };
    private readonly Button _scan = new() { Name = "RescanButton", Content = "重新检测", Margin = new(0, 0, 8, 0) };
    private readonly Button _stop = new() { Name = "StopScanButton", Content = "停止", IsEnabled = false };
    private readonly Button _edit = new() { Name = "EditCheckedButton", Content = "编辑所选收藏", IsEnabled = false, Margin = new(0, 0, 8, 0) };
    private CancellationTokenSource? _cancellation;
    private bool _closed;
    private int _generation;
    private int _missingCount;
    private int _uncertainCount;
    public Guid? FavoriteIdToEdit { get; private set; }

    public PathCheckDialog(Window owner, IEnumerable<PathTarget> targets, int timeoutSeconds, PathHealthChecker? checker = null, bool autoStart = true)
    {
        Owner = owner; SetResourceReference(StyleProperty, typeof(Window));
        _targets = targets.ToArray(); _checker = checker ?? new(); _timeout = TimeSpan.FromSeconds(timeoutSeconds);
        Title = "检测收藏路径"; Width = 960; Height = 590; MinWidth = 740; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        var root = new Grid { Background = Brushes.White };
        var panel = new Grid { Margin = new(24) }; root.Children.Add(panel); Content = root;
        for (var i = 0; i < 5; i++) panel.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var title = new DockPanel { Margin = new(0, 0, 0, 14) };
        var onlyIssues = new CheckBox { Name = "OnlyIssuesBox", Content = "仅显示异常", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(onlyIssues, Dock.Right); title.Children.Add(onlyIssues);
        title.Children.Add(new TextBlock { Text = "检测收藏路径", FontSize = 21, FontWeight = FontWeights.SemiBold }); panel.Children.Add(title);
        Grid.SetRow(_summary, 1); panel.Children.Add(_summary); Grid.SetRow(_progress, 2); panel.Children.Add(_progress);
        _progress.Maximum = Math.Max(1, _targets.Length);
        _progress.Foreground = (Brush)FindResource("Accent");
        var cellText = new Style(typeof(TextBlock));
        cellText.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        cellText.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)));
        cellText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellText.Setters.Add(new Setter(ToolTipProperty, new Binding("Text") { RelativeSource = new RelativeSource(RelativeSourceMode.Self) }));
        _table.Columns.Add(new DataGridTextColumn { Header = "状态", Binding = new Binding(nameof(PathCheckRow.Status)), Width = 90, ElementStyle = cellText });
        _table.Columns.Add(new DataGridTextColumn { Header = "名称", Binding = new Binding(nameof(PathCheckRow.Name)), Width = 150, ElementStyle = cellText });
        _table.Columns.Add(new DataGridTextColumn { Header = "路径", Binding = new Binding(nameof(PathCheckRow.Path)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = cellText });
        _table.Columns.Add(new DataGridTextColumn { Header = "说明", Binding = new Binding(nameof(PathCheckRow.Detail)), Width = 230, ElementStyle = cellText });
        _table.ItemsSource = _rows;
        var view = CollectionViewSource.GetDefaultView(_rows);
        view.Filter = item => onlyIssues.IsChecked != true || ((PathCheckRow)item).Result.Health != PathHealth.Available;
        onlyIssues.Checked += (_, _) => view.Refresh(); onlyIssues.Unchecked += (_, _) => view.Refresh();
        _table.SelectionChanged += (_, _) => _edit.IsEnabled = _table.SelectedItem is PathCheckRow;
        Grid.SetRow(_table, 3); panel.Children.Add(_table);
        var footer = new Grid { Margin = new(0, 16, 0, 0) };
        footer.RowDefinitions.Add(new() { Height = GridLength.Auto }); footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        footer.Children.Add(new TextBlock { Text = "不可访问、超时或未检测不代表目录已删除。检测不会移除收藏。", Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var actions = new DockPanel { Margin = new(0, 16, 0, 0), LastChildFill = false };
        var close = new Button { Content = "关闭", MinWidth = 76, IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right); actions.Children.Add(close);
        DockPanel.SetDock(_edit, Dock.Right); actions.Children.Add(_edit);
        actions.Children.Add(_scan); actions.Children.Add(_stop);
        _scan.Click += async (_, _) => await ScanAsync();
        _stop.Click += (_, _) => _cancellation?.Cancel();
        _edit.Click += (_, _) =>
        {
            if (_table.SelectedItem is not PathCheckRow row) return;
            FavoriteIdToEdit = row.Result.Target.Id; Close();
        };
        Grid.SetRow(actions, 1); footer.Children.Add(actions); Grid.SetRow(footer, 4); panel.Children.Add(footer);
        Closed += (_, _) => { _closed = true; _generation++; _cancellation?.Cancel(); };
        if (autoStart) Loaded += async (_, _) => await ScanAsync();
        UpdateSummary(false);
    }

    internal async Task ScanAsync()
    {
        if (_cancellation != null || _closed) return;
        var generation = ++_generation;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation; _rows.Clear(); _progress.Value = 0; _missingCount = 0; _uncertainCount = 0;
        _scan.IsEnabled = false; _stop.IsEnabled = true; UpdateSummary(true);
        var progress = new Progress<PathCheckProgress>(update =>
        {
            if (_closed || generation != _generation) return;
            AddResult(update.Result); UpdateSummary(true);
        });
        var cancelled = false;
        try
        {
            var results = await _checker.CheckAsync(_targets, _timeout, progress, cancellation.Token);
            if (!_closed)
            {
                _rows.Clear(); _missingCount = 0; _uncertainCount = 0;
                foreach (var result in results) AddResult(result);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        finally
        {
            if (!_closed)
            {
                _scan.IsEnabled = true; _stop.IsEnabled = false; UpdateSummary(false, cancelled);
            }
            _generation++;
            _cancellation = null;
        }
    }

    private void UpdateSummary(bool running, bool cancelled = false)
    {
        _summary.Text = $"{(running ? "检测中" : cancelled ? "已停止" : "检测完成")} {_rows.Count}/{_targets.Length}  ·  已不存在 {_missingCount}  ·  无法确认 {_uncertainCount}  ·  正常 {_rows.Count - _missingCount - _uncertainCount}";
    }

    private void AddResult(PathCheckResult result)
    {
        _rows.Add(new(result));
        if (result.Health == PathHealth.Missing) _missingCount++;
        if (result.Health is PathHealth.Unavailable or PathHealth.TimedOut or PathHealth.NotChecked) _uncertainCount++;
        _progress.Value = _rows.Count;
    }
}
