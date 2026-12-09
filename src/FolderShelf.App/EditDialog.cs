using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FolderShelf.Core;
using Microsoft.Win32;

namespace FolderShelf.App;

public sealed record GroupChoice(Guid? Id, string Label)
{
    public override string ToString() => Label;
    public static List<GroupChoice> All(Library library)
    {
        List<GroupChoice> choices = [new(null, "未分组")];
        void Add(Guid? parent, int depth)
        {
            foreach (var group in library.Groups.Where(g => g.ParentId == parent))
            {
                choices.Add(new(group.Id, new string('　', depth) + group.Name));
                Add(group.Id, depth + 1);
            }
        }
        Add(null, 0);
        return choices;
    }
}

public sealed class EditDialog : Window
{
    private readonly TextBox _name = new();
    private readonly TextBox _path = new();
    private readonly TextBox _note = new();
    private readonly ComboBox _group = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
    private readonly Library _library;
    private readonly Favorite? _favorite;
    private readonly bool _groupMode;
    private readonly FolderGroup? _editingGroup;
    public string ItemName => _name.Text.Trim();
    public string FolderPath => Library.NormalizePath(_path.Text);
    public string Note => _note.Text.Trim();
    public Guid? GroupId => (_group.SelectedItem as GroupChoice)?.Id;
    public bool DeleteRequested { get; private set; }

    public EditDialog(Window owner, Library library, Favorite? favorite, Guid? selectedGroup, string? initialPath = null, bool groupMode = false, FolderGroup? editingGroup = null)
    {
        Owner = owner;
        SetResourceReference(StyleProperty, typeof(Window));
        _library = library;
        _favorite = favorite;
        _groupMode = groupMode;
        _editingGroup = editingGroup;
        Title = groupMode ? editingGroup == null ? "新建分组" : "编辑分组" : favorite == null ? "收藏文件夹" : "编辑收藏";
        Width = 510;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var root = new StackPanel { Margin = new(28) };
        var surface = new Grid { Background = Brushes.White };
        surface.Children.Add(root);
        Content = surface;
        root.Children.Add(new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 8) });
        if (!groupMode)
        {
            Label(root, "文件夹路径");
            var row = new DockPanel();
            var browse = new Button { Content = "浏览…", Margin = new(8, 0, 0, 0), Padding = new(12, 6, 12, 6), Height = 36 };
            browse.Click += (_, _) => Browse();
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(_path);
            root.Children.Add(row);
            _path.Text = favorite?.Path ?? initialPath ?? "";
            _path.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "文件夹路径");
        }
        Label(root, "名称");
        _name.Text = groupMode ? editingGroup?.Name ?? "" : favorite?.Name ?? (initialPath != null ? System.IO.Path.GetFileName(initialPath.TrimEnd('\\')) : "");
        _name.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "名称");
        _name.MaxLength = 200;
        root.Children.Add(_name);
        Label(root, groupMode ? "上级分组" : "所属分组");
        var choices = GroupChoice.All(library);
        if (groupMode)
        {
            choices[0] = new(null, "顶层分组");
            if (editingGroup != null)
            {
                var descendants = library.Descendants(editingGroup.Id);
                choices.RemoveAll(c => c.Id is { } id && descendants.Contains(id));
            }
        }
        _group.ItemsSource = choices;
        var initialGroup = groupMode ? editingGroup != null ? editingGroup.ParentId : selectedGroup : favorite != null ? favorite.GroupId : selectedGroup;
        _group.SelectedItem = choices.FirstOrDefault(c => c.Id == initialGroup) ?? choices[0];
        _group.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, groupMode ? "上级分组" : "所属分组");
        root.Children.Add(_group);
        if (!groupMode)
        {
            Label(root, "备注（可选）");
            _note.Text = favorite?.Note ?? "";
            _note.MaxLength = 1000;
            _note.Height = 66;
            _note.AcceptsReturn = true;
            _note.TextWrapping = TextWrapping.Wrap;
            _note.VerticalContentAlignment = VerticalAlignment.Top;
            _note.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _note.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "备注");
            root.Children.Add(_note);
        }
        root.Children.Add(_error);
        var actions = new DockPanel { Margin = new(0, 18, 0, 0), LastChildFill = false };
        var save = new Button { Content = "保存", Style = (Style)FindResource("PrimaryButton"), IsDefault = true, MinWidth = 80 };
        save.Click += (_, _) => Save();
        DockPanel.SetDock(save, Dock.Right);
        actions.Children.Add(save);
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 8, 0), MinWidth = 80 };
        DockPanel.SetDock(cancel, Dock.Right);
        actions.Children.Add(cancel);
        if (favorite != null)
        {
            var delete = new Button { Content = "移除收藏", Style = (Style)FindResource("SubtleButton"), Foreground = Brushes.IndianRed, HorizontalAlignment = HorizontalAlignment.Left };
            delete.Click += (_, _) =>
            {
                if (_library.Preferences.ConfirmRemoval && MessageBox.Show(this, $"移除“{favorite.Name}”的收藏？磁盘上的文件夹不受影响。", "移除收藏", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                DeleteRequested = true;
                DialogResult = true;
            };
            actions.Children.Add(delete);
        }
        root.Children.Add(actions);
        Loaded += (_, _) => { if (groupMode || favorite != null) _name.Focus(); else _path.Focus(); };
    }

    private static void Label(Panel root, string title) => root.Children.Add(new TextBlock { Text = title, Margin = new(0, 14, 0, 7), FontSize = 12 });

    private void Browse()
    {
        var picker = new OpenFolderDialog { Title = "选择要收藏的文件夹", Multiselect = false };
        if (System.IO.Directory.Exists(_path.Text)) picker.InitialDirectory = _path.Text;
        if (picker.ShowDialog(this) != true) return;
        _path.Text = picker.FolderName;
        if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = System.IO.Path.GetFileName(picker.FolderName.TrimEnd('\\'));
    }

    private async void Save()
    {
        var root = (StackPanel)((Grid)Content).Children[0];
        root.IsEnabled = false;
        try
        {
            if (_groupMode)
            {
                if (ItemName.Length == 0) throw new ArgumentException("请输入分组名称。");
                _library.ValidateGroupPlacement(GroupId, _editingGroup?.Id);
            }
            else
            {
                var path = FolderPath;
                // Allow editing a temporarily unavailable network/removable folder, but validate new paths.
                if (_favorite == null || !string.Equals(path, _favorite.Path, StringComparison.OrdinalIgnoreCase))
                {
                    _error.Text = "正在检查目录…";
                    var exists = await Task.Run(() => System.IO.Directory.Exists(path));
                    if (!IsVisible) return;
                    if (!exists) throw new ArgumentException("目录不存在或当前不可访问，请检查路径。");
                }
                if (_library.Favorites.Any(f => f.Id != _favorite?.Id && string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("这个目录已经收藏，可通过搜索找到它。");
                if (ItemName.Length == 0) _name.Text = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;
            }
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.IOException) { _error.Text = ex.Message; }
        finally { root.IsEnabled = true; }
    }
}
