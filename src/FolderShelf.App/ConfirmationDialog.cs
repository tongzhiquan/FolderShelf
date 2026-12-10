using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FolderShelf.Core;

namespace FolderShelf.App;

public sealed class ConfirmationDialog : Window
{
    public bool Confirmed { get; private set; }

    public ConfirmationDialog(Window owner, string title, string itemName, string detail, string confirmText)
    {
        Owner = owner; SetResourceReference(StyleProperty, typeof(Window));
        Title = title; Width = 440; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var surface = new Grid { Background = Brushes.White };
        var panel = new StackPanel { Margin = new(26) }; surface.Children.Add(panel); Content = surface;
        panel.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 18) });
        panel.Children.Add(new TextBlock { Name = "ConfirmationItem", Text = itemName, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Name = "ConfirmationDetail", Text = detail, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), LineHeight = 21 });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 25, 0, 0) };
        var cancel = new Button { Name = "CancelConfirmationButton", Content = "取消", MinWidth = 80, IsCancel = true, Margin = new(0, 0, 8, 0) };
        var confirm = new Button { Name = "ConfirmRemovalButton", Content = confirmText, MinWidth = 88, Style = (Style)FindResource("DangerButton") };
        cancel.Click += (_, _) => Close();
        confirm.Click += (_, _) => { Confirmed = true; Close(); };
        actions.Children.Add(cancel); actions.Children.Add(confirm); panel.Children.Add(actions);
        Loaded += (_, _) => cancel.Focus();
    }

    public static ConfirmationDialog ForFavorite(Window owner, Favorite favorite) => new(owner, "移除收藏", favorite.Name,
        "仅移除这条收藏记录，磁盘上的文件夹及其内容不受影响。", "移除收藏");

    public static bool ConfirmFavorite(Window owner, Favorite favorite)
    {
        var dialog = ForFavorite(owner, favorite);
        dialog.ShowDialog();
        return dialog.Confirmed;
    }

    public static bool ConfirmGroup(Window owner, FolderGroup group)
    {
        var dialog = new ConfirmationDialog(owner, "删除分组", group.Name,
            "删除此分组及其子分组。收藏会移至上级分组，磁盘上的文件夹不受影响。", "删除分组");
        dialog.ShowDialog();
        return dialog.Confirmed;
    }
}
