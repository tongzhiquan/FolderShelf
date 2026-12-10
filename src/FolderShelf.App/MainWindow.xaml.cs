using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FolderShelf.Core;
using Microsoft.Win32;

namespace FolderShelf.App;

public partial class MainWindow : Window
{
    private const string FavoriteFormat = "FolderShelf.Favorite";
    private const string GroupFormat = "FolderShelf.Group";
    private readonly LibraryStore _store;
    private readonly FolderLauncher _folderLauncher;
    private readonly HashSet<string> _openingFolders = new(StringComparer.OrdinalIgnoreCase);
    private Library _library;
    private bool _canSave;
    private bool _dirty;
    private bool _rebuilding;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Point _dragStart;
    private Point _canvasOffset;
    private Favorite? _dragFavorite;
    private Border? _dragBorder;
    private Guid? _dragGroup;
    private bool _canvasDragging;
    private List<Favorite> _visible = [];
    private Guid? CurrentGroup => _library.SelectedGroupId == Guid.Empty ? null : _library.SelectedGroupId;

    public MainWindow(string dataDirectory, FolderLauncher? folderLauncher = null)
    {
        InitializeComponent();
        _folderLauncher = folderLauncher ?? new FolderLauncher();
        _store = new(Path.Combine(dataDirectory, "library.json"));
        var loaded = _store.Load();
        _library = loaded.Library;
        _canSave = loaded.CanSave;
        Topmost = _library.Preferences.AlwaysOnTop;
        Width = Math.Min(_library.WindowWidth, SystemParameters.WorkArea.Width);
        Height = Math.Min(_library.WindowHeight, SystemParameters.WorkArea.Height);
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RefreshItems(); };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            StatusPanel.Visibility = _dirty || !_canSave ? Visibility.Visible : Visibility.Collapsed;
            if (_dirty) StatusLabel.Text = "有未保存的更改，请导出或重试保存";
        };
        Refresh();
        Deactivated += (_, _) => { FinishCanvasDrag(); FinishCanvasPan(); };
        if (!_canSave) Status("自动保存已关闭，请检查或恢复备份");
        if (loaded.Warning != null) Loaded += (_, _) => MessageBox.Show(this, loaded.Warning, "数据恢复", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Refresh()
    {
        BuildTree();
        RefreshItems();
    }

    private void BuildTree()
    {
        var expanded = new HashSet<Guid>();
        void Remember(ItemsControl items)
        {
            foreach (TreeViewItem node in items.Items)
            {
                if (node.IsExpanded && node.Tag is FolderGroup group) expanded.Add(group.Id);
                Remember(node);
            }
        }
        Remember(GroupTree);
        _rebuilding = true;
        GroupTree.Items.Clear();
        void Add(ItemsControl parent, Guid? parentId)
        {
            foreach (var group in _library.Groups.Where(g => g.ParentId == parentId))
            {
                var count = _library.Search(group.Id, "").Count();
                var header = new Grid { ToolTip = group.Name };
                header.ColumnDefinitions.Add(new() { Width = new GridLength(24) });
                header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var icon = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("FolderGeometry"), Width = 14, Height = 12, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
                icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1) });
                header.Children.Add(icon);
                var name = new TextBlock { Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(name, 1);
                header.Children.Add(name);
                var total = new TextBlock { Text = count.ToString(), FontSize = 11, Opacity = 0.65, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(total, 2);
                header.Children.Add(total);
                var node = new TreeViewItem { Header = header, Tag = group, IsExpanded = expanded.Contains(group.Id), AllowDrop = true,
                    IsSelected = _library.SelectedGroupId == group.Id };
                System.Windows.Automation.AutomationProperties.SetName(node, group.Name);
                node.DragOver += Tree_DragOver;
                node.Drop += Tree_Drop;
                node.DragLeave += (_, _) => node.Background = Brushes.Transparent;
                var menu = new ContextMenu();
                AddMenu(menu, "新建子分组", () => AddGroup(group.Id));
                AddMenu(menu, "编辑分组", () => EditGroup(group));
                AddMenu(menu, "移至顶层", () => { _library.MoveGroup(group.Id, null); Changed("已移至顶层"); });
                menu.Items.Add(new Separator());
                AddMenu(menu, "删除分组（保留收藏）", () => DeleteGroup(group));
                node.ContextMenu = menu;
                parent.Items.Add(node);
                Add(node, group.Id);
                if (_library.SelectedGroupId is { } selected && _library.Descendants(group.Id).Contains(selected) && selected != group.Id) node.IsExpanded = true;
            }
        }
        Add(GroupTree, null);
        _rebuilding = false;
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        AllButton.Tag = _library.SelectedGroupId == null ? "True" : "False";
        UngroupedButton.Tag = _library.SelectedGroupId == Guid.Empty ? "True" : "False";
        AllCount.Text = _library.Favorites.Count.ToString();
        UngroupedCount.Text = _library.Favorites.Count(f => f.GroupId == null).ToString();
    }

    private void RefreshItems()
    {
        if (_library == null) return;
        FinishCanvasPan();
        PrepareCanvasView();
        PageTitle.Text = _library.SelectedGroupId == Guid.Empty ? "未分组" : _library.Groups.FirstOrDefault(g => g.Id == _library.SelectedGroupId)?.Name ?? "全部收藏";
        _visible = _library.Search(_library.SelectedGroupId, SearchBox.Text).ToList();
        var searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        CountLabel.Text = _visible.Count.ToString();
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyPanel.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = searching ? "没有匹配的收藏" : "拖入文件夹，开始收藏";
        EmptyDescription.Text = searching ? "换个关键词，或清除搜索" : "也可以点击下方按钮添加";
        EmptyAddButton.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        var canvas = _library.View == ShelfView.Canvas;
        // The empty-state overlay must leave the canvas scrollbars clickable.
        var scrollBarSize = (double)FindResource("ScrollBarSize");
        EmptyPanel.Margin = canvas ? new Thickness(0, 0, scrollBarSize + 4, scrollBarSize) : new Thickness(0, 0, 4, 0);
        ItemsScroll.HorizontalScrollBarVisibility = canvas ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        CanvasExtent.HorizontalAlignment = canvas ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        CanvasExtent.VerticalAlignment = canvas ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        if (!canvas) CanvasExtent.Padding = new Thickness();
        // Explicit extents must stay anchored at the viewport origin. Stretch with
        // an explicit Width/Height centers a smaller control inside its layout slot.
        FavoriteItems.HorizontalAlignment = canvas ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        FavoriteItems.VerticalAlignment = canvas ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        FavoriteItems.LayoutTransform = canvas ? _canvasScale : Transform.Identity;
        FavoriteItems.ItemTemplate = (DataTemplate)FindResource(canvas ? "CanvasItemTemplate" : _library.CompactList ? "CompactTemplate" : "ExpandedTemplate");
        var panel = new FrameworkElementFactory(canvas ? typeof(Canvas) : typeof(StackPanel));
        FavoriteItems.ItemsPanel = new ItemsPanelTemplate(panel);
        if (canvas)
        {
            var style = new Style(typeof(ContentPresenter));
            style.Setters.Add(new Setter(Canvas.LeftProperty, new System.Windows.Data.Binding("X")));
            style.Setters.Add(new Setter(Canvas.TopProperty, new System.Windows.Data.Binding("Y")));
            FavoriteItems.ItemContainerStyle = style;
            ResizeCanvas();
        }
        else
        {
            FavoriteItems.ItemContainerStyle = null;
            FavoriteItems.Width = double.NaN;
            FavoriteItems.Height = double.NaN;
        }
        FavoriteItems.ItemsSource = _visible;
        ArrangeButton.Visibility = canvas ? Visibility.Visible : Visibility.Collapsed;
        CanvasTools.Visibility = canvas ? Visibility.Visible : Visibility.Collapsed;
        UpdateCanvasZoomControls();
        ScheduleCanvasViewReset();
        foreach (var button in new[] { CompactButton, ExpandedButton, CanvasButton })
        {
            var active = canvas ? button == CanvasButton : _library.CompactList ? button == CompactButton : button == ExpandedButton;
            button.Background = active ? Brushes.White : Brushes.Transparent;
            button.Foreground = active ? (Brush)FindResource("Accent") : (Brush)FindResource("Muted");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void ResizeCanvas()
    {
        FavoriteItems.Width = Math.Max(ItemsScroll.ViewportWidth / _canvasZoom, _visible.Count == 0 ? 0 : _visible.Max(f => f.X) + 280);
        FavoriteItems.Height = Math.Max(ItemsScroll.ViewportHeight / _canvasZoom, _visible.Count == 0 ? 0 : _visible.Max(f => f.Y) + 210);
        // Keep this inset independent of content and viewport size. Extent changes
        // must never move the model origin during a card drag or window resize.
        CanvasExtent.Padding = new Thickness(_library.Preferences.CanvasRange == CanvasRangeMode.Expanded ? CanvasViewPadding * _canvasZoom : 0);
    }

    private void ItemsScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // A real viewport becomes available after the initial measure. Also follow
        // window resizing and scrollbar changes, without reacting to extent-only
        // changes on every drag or rebuilding any of the card controls.
        if (e.OriginalSource == ItemsScroll && _library?.View == ShelfView.Canvas &&
            (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0)) ResizeCanvas();
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private void Status(string text)
    {
        StatusLabel.Text = text;
        StatusPanel.Visibility = Visibility.Visible;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void Changed(string message, bool notify = true)
    {
        _dirty = true;
        Refresh();
        if (Save())
        {
            if (notify) Status(message);
            else { _statusTimer.Stop(); StatusPanel.Visibility = Visibility.Collapsed; }
        }
    }

    private bool Save(bool showError = true)
    {
        if (!_canSave)
        {
            Status("自动保存已关闭，请导出当前收藏或导入备份恢复");
            return false;
        }
        try
        {
            _store.Save(_library);
            _dirty = false;
            return true;
        }
        catch (Exception ex) when (LibraryStore.IsReadError(ex))
        {
            Status("保存失败 · 更改仍在内存中");
            if (showError) MessageBox.Show(this, "未能保存收藏，请使用“备份与数据 → 导出收藏”另存备份。\n\n" + ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void All_Click(object sender, RoutedEventArgs e)
    {
        _library.SelectedGroupId = null;
        Changed("显示全部收藏", false);
    }

    private void Ungrouped_Click(object sender, RoutedEventArgs e)
    {
        _library.SelectedGroupId = Guid.Empty;
        Changed("显示未分组收藏", false);
    }

    private void Group_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rebuilding || e.NewValue is not TreeViewItem { Tag: FolderGroup group }) return;
        _library.SelectedGroupId = group.Id;
        UpdateNavigation();
        RefreshItems();
        _dirty = true;
        if (Save()) { _statusTimer.Stop(); StatusPanel.Visibility = Visibility.Collapsed; }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (_library == null) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }
    private void View_Click(object sender, RoutedEventArgs e)
    {
        FinishCanvasDrag();
        var mode = (string)((Button)sender).Tag;
        _library.View = mode == "Canvas" ? ShelfView.Canvas : ShelfView.List;
        if (mode != "Canvas") _library.CompactList = mode == "Compact";
        Changed("已切换视图", false);
    }

    private void AddFavorite_Click(object sender, RoutedEventArgs e) => EditFavorite(null);

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(this, _library.Preferences);
        dialog.ShowDialog();
        if (dialog.Saved) ApplyPreferences(dialog.Preferences);
    }

    internal void ApplyPreferences(UserPreferences preferences)
    {
        _library.Preferences = preferences.Copy();
        _library.Preferences.Validate();
        Topmost = _library.Preferences.AlwaysOnTop;
        Changed("设置已保存");
    }

    private void CheckPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_library.Favorites.Count == 0) { Status("暂无需要检测的收藏"); return; }
        var targets = _library.Favorites.Select(f => new PathTarget(f.Id, f.Name, f.Path)).ToArray();
        var dialog = new PathCheckDialog(this, targets, _library.Preferences.PathCheckTimeoutSeconds);
        dialog.ShowDialog();
        if (dialog.FavoriteIdToEdit is { } id && _library.Favorites.FirstOrDefault(f => f.Id == id) is { } favorite) EditFavorite(favorite);
    }

    internal bool RemoveFavorite(Favorite favorite)
    {
        var stored = _library.Favorites.FirstOrDefault(f => f.Id == favorite.Id);
        if (stored == null) return false;
        if (_library.Preferences.ConfirmRemoval && !ConfirmationDialog.ConfirmFavorite(this, stored)) return false;
        _library.Favorites.Remove(stored);
        Changed("已移除收藏，原目录不受影响");
        return true;
    }
    private void EditFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Favorite favorite) EditFavorite(favorite);
        e.Handled = true;
    }

    private void EditFavorite(Favorite? favorite)
    {
        var dialog = new EditDialog(this, _library, favorite, CurrentGroup);
        if (dialog.ShowDialog() != true) return;
        if (dialog.DeleteRequested)
        {
            _library.Favorites.Remove(favorite!);
            Changed("已移除收藏，原目录不受影响");
            return;
        }
        if (favorite == null) _library.AddFavorite(dialog.FolderPath, dialog.ItemName, dialog.Note, dialog.GroupId);
        else
        {
            if (favorite.GroupId != dialog.GroupId) _library.MoveFavorite(favorite.Id, dialog.GroupId);
            favorite.Name = dialog.ItemName;
            favorite.Path = dialog.FolderPath;
            favorite.Note = dialog.Note;
        }
        Changed(favorite == null ? "已添加收藏" : "已更新收藏");
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e) => AddGroup(CurrentGroup);
    private void AddGroup(Guid? parent)
    {
        var dialog = new EditDialog(this, _library, null, parent, groupMode: true);
        if (dialog.ShowDialog() != true) return;
        var group = _library.AddGroup(dialog.ItemName, dialog.GroupId);
        _library.SelectedGroupId = group.Id;
        Changed("已创建分组");
    }

    private void EditGroup(FolderGroup group)
    {
        var dialog = new EditDialog(this, _library, null, null, groupMode: true, editingGroup: group);
        if (dialog.ShowDialog() != true) return;
        group.Name = dialog.ItemName;
        if (group.ParentId != dialog.GroupId) _library.MoveGroup(group.Id, dialog.GroupId);
        Changed("已更新分组");
    }

    private void DeleteGroup(FolderGroup group)
    {
        if (!ConfirmationDialog.ConfirmGroup(this, group)) return;
        _library.RemoveGroup(group.Id);
        Changed("已删除分组并保留收藏");
    }

    private async void OpenFavorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (((FrameworkElement)sender).DataContext is Favorite favorite) await OpenFavorite(favorite);
    }

    private async Task OpenFavorite(Favorite favorite)
    {
        var path = favorite.Path;
        if (!_openingFolders.Add(path))
        {
            Status("正在提交打开请求，请稍候…");
            return;
        }
        Status("正在打开 " + favorite.Name + "…");
        try
        {
            await _folderLauncher.OpenAsync(path);
            if (IsVisible) Status("已请求打开 " + favorite.Name);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            if (!IsVisible) return;
            MessageBox.Show(this, "Windows 未能打开此目录，请检查路径、磁盘或网络连接。\n\n" + path + "\n\n" + ex.Message, "无法打开目录", MessageBoxButton.OK, MessageBoxImage.Information);
            Status("打开目录失败");
        }
        finally { _openingFolders.Remove(path); }
    }

    private void Arrange_Click(object sender, RoutedEventArgs e)
    {
        var columns = Math.Max(1, (int)(ItemsScroll.ViewportWidth / (_canvasZoom * 264)));
        for (var i = 0; i < _visible.Count; i++) { _visible[i].X = i % columns * 264; _visible[i].Y = i / columns * 174; }
        Changed("已整理当前画布");
    }

    private static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null)
        {
            if (element is T match) return match;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    private async void Favorite_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        var border = (Border)sender;
        var favorite = (Favorite)border.Tag;
        border.Focus();
        if (e.ClickCount == 2) { if (border is CanvasCard card) card.ReleasePress(); _dragFavorite = null; await OpenFavorite(favorite); e.Handled = true; return; }
        _dragStart = e.GetPosition(this);
        _canvasOffset = e.GetPosition(border);
        _dragFavorite = favorite;
        _dragBorder = border;
        e.Handled = true;
    }

    private void Favorite_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFavorite == null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(this);
        if (!_canvasDragging && Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (_library.View == ShelfView.Canvas && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            if (!_canvasDragging)
            {
                _canvasDragging = true;
                if (_dragBorder is CanvasCard card) card.SetDragging(true);
                _dragBorder?.CaptureMouse();
                if (Ancestor<ContentPresenter>(_dragBorder) is { } presenter) Panel.SetZIndex(presenter, 10);
            }
            var location = e.GetPosition(FavoriteItems);
            MoveCanvasFavorite(_dragFavorite, new Point(location.X - _canvasOffset.X, location.Y - _canvasOffset.Y));
        }
        else
        {
            var id = _dragFavorite.Id;
            _dragFavorite = null;
            try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(FavoriteFormat, id.ToString()), DragDropEffects.Move); }
            finally { FinishCanvasDrag(); }
        }
        e.Handled = true;
    }

    private void Favorite_MouseUp(object sender, MouseButtonEventArgs e) => FinishCanvasDrag();
    internal void MoveCanvasFavorite(Favorite favorite, Point modelPosition)
    {
        favorite.X = Math.Clamp(modelPosition.X, 0, 100000);
        favorite.Y = Math.Clamp(modelPosition.Y, 0, 100000);
        if (FavoriteItems.ItemContainerGenerator.ContainerFromItem(favorite) is ContentPresenter container)
        {
            Canvas.SetLeft(container, favorite.X);
            Canvas.SetTop(container, favorite.Y);
        }
        ResizeCanvas();
    }
    private void Favorite_LostCapture(object sender, MouseEventArgs e) { if (_canvasDragging) FinishCanvasDrag(); }
    private void FinishCanvasDrag()
    {
        var wasDragging = _canvasDragging;
        _canvasDragging = false;
        if (_dragBorder != null)
        {
            if (_dragBorder is CanvasCard card) card.SetDragging(false);
            if (Ancestor<ContentPresenter>(_dragBorder) is { } presenter) Panel.SetZIndex(presenter, 0);
            if (_dragBorder.IsMouseCaptured) _dragBorder.ReleaseMouseCapture();
        }
        _dragFavorite = null;
        _dragBorder = null;
        if (wasDragging) { _dirty = true; if (Save()) Status("已保存画布位置"); }
    }

    private async void Favorite_KeyDown(object sender, KeyEventArgs e)
    {
        var favorite = (Favorite)((Border)sender).Tag;
        if (e.Key == Key.Enter) { await OpenFavorite(favorite); e.Handled = true; }
        if (e.Key == Key.F2) { EditFavorite(favorite); e.Handled = true; }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) RemoveFavorite(favorite);
        }
    }

    private void GroupTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None || GroupTree.SelectedItem is not TreeViewItem { Tag: FolderGroup group }) return;
        e.Handled = true;
        if (!e.IsRepeat) DeleteGroup(group);
    }

    private static bool DragId(IDataObject data, string format, out Guid id)
    {
        id = Guid.Empty;
        return data.GetDataPresent(format) && Guid.TryParse(data.GetData(format) as string, out id);
    }

    private void Favorite_DragOver(object sender, DragEventArgs e)
    {
        if (!DragId(e.Data, FavoriteFormat, out _)) return;
        e.Effects = DragDropEffects.Move;
        ((Border)sender).BorderBrush = (Brush)FindResource("Accent");
        e.Handled = true;
    }

    private void Favorite_DragLeave(object sender, DragEventArgs e) => ((Border)sender).ClearValue(Border.BorderBrushProperty);
    private void Favorite_Drop(object sender, DragEventArgs e)
    {
        Favorite_DragLeave(sender, e);
        if (!DragId(e.Data, FavoriteFormat, out var id)) return;
        var source = _library.Favorites.FirstOrDefault(f => f.Id == id);
        if (source == null) return;
        var target = (Favorite)((Border)sender).Tag;
        _library.MoveFavorite(id, source.GroupId, target.Id);
        Changed("已调整收藏顺序");
        e.Handled = true;
    }

    private void Tree_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragGroup = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.Tag is FolderGroup group ? group.Id : null;
        _dragStart = e.GetPosition(this);
    }

    private void Tree_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragGroup == null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var id = _dragGroup.Value;
        _dragGroup = null;
        DragDrop.DoDragDrop(GroupTree, new DataObject(GroupFormat, id.ToString()), DragDropEffects.Move);
    }

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        var node = (TreeViewItem)sender;
        var group = (FolderGroup)node.Tag;
        var valid = DragId(e.Data, FavoriteFormat, out _) || e.Data.GetDataPresent(DataFormats.FileDrop);
        if (DragId(e.Data, GroupFormat, out var id)) valid = !_library.Descendants(id).Contains(group.Id);
        e.Effects = valid ? e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.Move : DragDropEffects.None;
        node.Background = valid ? Brush("#DCE5FC") : Brushes.Transparent;
        e.Handled = true;
    }

    private async void Tree_Drop(object sender, DragEventArgs e)
    {
        var node = (TreeViewItem)sender;
        node.Background = Brushes.Transparent;
        var group = (FolderGroup)node.Tag;
        e.Handled = true;
        if (DragId(e.Data, FavoriteFormat, out var favorite))
        {
            _library.MoveFavorite(favorite, group.Id);
            Changed("已移入“" + group.Name + "”");
        }
        else if (DragId(e.Data, GroupFormat, out var id))
        {
            if (_library.Descendants(id).Contains(group.Id)) return;
            if (e.GetPosition(node).Y < 10) _library.ReorderGroup(id, group.Id);
            else _library.MoveGroup(id, group.Id);
            Changed("已调整分组");
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddPaths(paths, group.Id);
    }

    private void All_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragId(e.Data, FavoriteFormat, out _) || DragId(e.Data, GroupFormat, out _) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void All_Drop(object sender, DragEventArgs e)
    {
        if (DragId(e.Data, FavoriteFormat, out var favorite)) { _library.MoveFavorite(favorite, null); Changed("已移至未分组"); }
        else if (DragId(e.Data, GroupFormat, out var group)) { _library.MoveGroup(group, null); Changed("已移至顶层分组"); }
        else return;
        e.Handled = true;
    }

    private void Ungrouped_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragId(e.Data, FavoriteFormat, out _) ? DragDropEffects.Move : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Ungrouped_Drop(object sender, DragEventArgs e)
    {
        if (DragId(e.Data, FavoriteFormat, out var id))
        {
            _library.MoveFavorite(id, null);
            Changed("已移至未分组");
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddPaths(paths, null);
        e.Handled = true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        await DropFoldersAsync(paths, e.GetPosition(this));
    }

    internal Task DropFoldersAsync(string[] paths, Point windowPosition)
    {
        Point? canvasOrigin = null;
        var columns = 1;
        var viewportPoint = TranslatePoint(windowPosition, ItemsScroll);
        if (_library.View == ShelfView.Canvas && viewportPoint.X >= 0 && viewportPoint.Y >= 0 &&
            viewportPoint.X < ItemsScroll.ViewportWidth && viewportPoint.Y < ItemsScroll.ViewportHeight)
        {
            // Capture before async directory checks: TranslatePoint already includes
            // scroll offsets, and later pointer movement must not change the drop.
            canvasOrigin = TranslatePoint(windowPosition, FavoriteItems);
            if (_library.Preferences.DropAlignment == CanvasDropAlignment.Center)
                canvasOrigin = new Point(Math.Max(0, canvasOrigin.Value.X - 123), Math.Max(0, canvasOrigin.Value.Y - 78));
            var viewportOrigin = FavoriteItems.TranslatePoint(canvasOrigin.Value, ItemsScroll);
            columns = Math.Max(1, (int)((ItemsScroll.ViewportWidth - viewportOrigin.X) / (_canvasZoom * 264)));
        }
        return AddPaths(paths, CurrentGroup, canvasOrigin, columns);
    }

    private async Task AddPaths(string[] paths, Guid? groupId, Point? canvasOrigin = null, int columns = 1)
    {
        Status("正在检查拖入的目录…");
        var library = _library;
        var directories = await Task.Run(() => paths.Where(Directory.Exists).ToArray());
        if (!ReferenceEquals(library, _library)) { Status("收藏列表已更换，请重新拖入文件夹"); return; }
        if (groupId != null && !_library.Groups.Any(g => g.Id == groupId)) groupId = null;
        var count = 0;
        foreach (var path in directories)
        {
            try
            {
                (double X, double Y)? position = canvasOrigin is { } origin
                    ? (Math.Clamp(origin.X + count % columns * 264, 0, 100000), Math.Clamp(origin.Y + count / columns * 174, 0, 100000))
                    : null;
                _library.AddFavorite(path, "", "", groupId, position);
                count++;
            }
            catch (ArgumentException) { /* Existing favorites are intentionally skipped in a multi-folder drop. */ }
        }
        if (count > 0) Changed($"已添加 {count} 个收藏，跳过 {paths.Length - count} 个重复或无效目录");
        else Status("没有新增收藏 · 仅接受未收藏且可访问的文件夹");
    }

    private static void AddMenu(ContextMenu menu, string title, Action action)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void DataMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        AddMenu(menu, "导出收藏…", Export);
        AddMenu(menu, "导入收藏（替换）…", Import);
        menu.Items.Add(new Separator());
        AddMenu(menu, "打开数据目录", OpenDataDirectory);
        AddMenu(menu, "重试保存", () => { if (Save()) Status("全部更改已保存"); });
        menu.IsOpen = true;
    }

    private void Help_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Ctrl+N　收藏文件夹\nCtrl+G　新建分组\nCtrl+F　搜索收藏\nEsc　清空搜索 / 结束画布拖动\n\n双击或 Enter 打开，F2 编辑，Delete 移除选中收藏或分组。\n\n紧凑：名称和路径显示在同一行。\n展开：显示完整路径与备注。\n列表：拖到另一收藏前排序，拖到左侧分组移动。\n画布：拖动卡片定位；Shift+拖动卡片可移入分组。\n空白处：按住左键或中键拖动视角，可在设置中调整按键和范围。\nShift+滚轮左右浏览，Ctrl+滚轮缩放。右下角可缩放、显示全部和复位。\n设置：配置拖入对齐、画布拖动、范围、移除确认、置顶和检测超时。\n检测路径：区分已不存在与暂时不可访问，不自动移除记录。\n分组：拖到目标分组内嵌套，拖到目标顶部边缘排序。\n拖到“未分组”可移出分组；拖到“全部收藏”也可将分组移至顶层。\n移除收藏和删除分组均不会删除磁盘目录。", "使用帮助");

    private void Export()
    {
        var dialog = new SaveFileDialog { Title = "导出收藏", Filter = "收藏备份 (*.json)|*.json", FileName = "目录收藏-" + DateTime.Now.ToString("yyyyMMdd") + ".json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), _store.FilePath, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFullPath(dialog.FileName), _store.FilePath + ".bak", StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this, "请选择数据目录以外的位置导出备份。", "导出收藏"); return; }
        try { _store.Write(_library, dialog.FileName); Status("已导出收藏备份"); }
        catch (Exception ex) when (LibraryStore.IsReadError(ex)) { MessageBox.Show(this, ex.Message, "导出失败"); }
    }

    private void Import()
    {
        var dialog = new OpenFileDialog { Title = "导入收藏", Filter = "收藏备份 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = _store.Read(dialog.FileName);
            if (MessageBox.Show(this, $"导入 {imported.Favorites.Count} 个收藏和 {imported.Groups.Count} 个分组，并替换当前列表？\n当前收藏会先另存为导入前备份。", "导入收藏", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var backup = Path.Combine(Path.GetDirectoryName(_store.FilePath)!, "before-import-" + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".json");
            _store.Write(_library, backup);
            if (!_canSave && File.Exists(_store.FilePath)) File.Copy(_store.FilePath, _store.FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            // Persist the replacement before changing the in-memory library.
            _store.Save(imported);
            _canSave = true;
            _library = imported;
            Topmost = _library.Preferences.AlwaysOnTop;
            _dirty = false;
            SearchBox.Clear();
            Refresh();
            Status("导入完成 · 导入前备份已保留在数据目录");
        }
        catch (Exception ex) when (LibraryStore.IsReadError(ex)) { MessageBox.Show(this, ex.Message, "导入失败，当前收藏保留"); }
    }

    private async void OpenDataDirectory()
    {
        try
        {
            var folder = Path.GetDirectoryName(_store.FilePath)!;
            Directory.CreateDirectory(folder);
            await _folderLauncher.OpenAsync(folder);
            if (IsVisible) Status("已请求打开数据目录");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { if (IsVisible) MessageBox.Show(this, ex.Message, "无法打开数据目录"); }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.F: SearchBox.Focus(); SearchBox.SelectAll(); break;
                case Key.N: EditFavorite(null); break;
                case Key.G: AddGroup(CurrentGroup); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { SearchBox.Clear(); FinishCanvasDrag(); FinishCanvasPan(); }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        FinishCanvasPan();
        FinishCanvasDrag();
        _searchTimer.Stop();
        _statusTimer.Stop();
        var size = WindowState == WindowState.Normal ? new Size(ActualWidth, ActualHeight) : RestoreBounds.Size;
        _library.WindowWidth = size.Width;
        _library.WindowHeight = size.Height;
        if (_canSave && Save(false)) return;
        if (!_dirty) return;
        if (MessageBox.Show(this, "更改尚未保存。关闭将丢失本次未保存的更改。\n选择“否”返回，然后从“备份与数据”导出收藏。", "仍要关闭吗？", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
    }
}
