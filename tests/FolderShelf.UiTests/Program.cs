using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FolderShelf.App;
using FolderShelf.Core;

namespace FolderShelf.UiTests;

internal static class Program
{
    private static int _passed;
    [STAThread]
    public static int Main(string[] args)
    {
        var temp = Path.Combine(Path.GetTempPath(), "FolderShelf-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var app = new FolderShelf.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown, RunApplicationStartup = false };
        app.InitializeComponent();
        // This harness pumps the dispatcher without Application.Run, so install the
        // same synchronization context used by a normal WPF application message loop.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        MainWindow? window = null;
        try
        {
            window = new MainWindow(temp);
            window.Show();
            Pump();
            var empty = (Border)window.FindName("EmptyPanel");
            Check(empty.Visibility == Visibility.Visible, "First run displays empty state");
            Check(empty.Background != null && empty.AllowDrop && ((TextBlock)window.FindName("EmptyTitle")).Text.Contains("拖入"), "Empty shelf provides a visible folder drop area and add instruction");
            Check(window.Icon is BitmapFrame icon && icon.PixelWidth >= 16, "Main window loads the custom application icon");
            using (var iconResource = Application.GetResourceStream(new Uri("/FolderShelf;component/Assets/App.ico", UriKind.Relative)).Stream)
            {
                var decoder = new IconBitmapDecoder(iconResource, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(decoder.Frames.Select(f => f.PixelWidth).Order().SequenceEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }), "Application icon contains all nine Windows display sizes");
            }
            Snapshot(window, args.FirstOrDefault(), "empty.png");
            window.Close();

            var data = new Library();
            var work = data.AddGroup("工作项目");
            var nested = data.AddGroup("参考资料", work.Id);
            var personal = data.AddGroup("个人目录");
            var root = Path.GetFullPath(args.ElementAtOrDefault(1) ?? Environment.CurrentDirectory);
            var f1 = data.AddFavorite(root, "资源字典", "正在进行的项目", work.Id);
            var f2 = data.AddFavorite(Path.Combine(root, "docs"), "项目文档", "需求与设计说明", nested.Id);
            data.AddFavorite(Path.Combine(root, "src"), "源代码", "应用与核心逻辑", work.Id);
            data.AddFavorite(Path.Combine(root, "tests"), "验证用例", "数据和界面回归", nested.Id);
            data.AddFavorite(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "个人文件", "常用个人目录", null);
            var store = new LibraryStore(Path.Combine(temp, "library.json"));
            store.Save(data);
            using var launchStarted = new ManualResetEventSlim(false);
            using var releaseLaunch = new ManualResetEventSlim(false);
            var launchCount = 0;
            ProcessStartInfo? launchInfo = null;
            var launcher = new FolderLauncher(info =>
            {
                launchInfo = info;
                Interlocked.Increment(ref launchCount);
                launchStarted.Set();
                if (!releaseLaunch.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test shell launch was not released.");
            });
            window = new MainWindow(temp, launcher);
            window.Show();
            window.UpdateLayout();
            Pump();
            var items = (ItemsControl)window.FindName("FavoriteItems");
            PumpUntil(() => { items.UpdateLayout(); return Visuals<Border>(items).Any(b => b.Tag is Favorite); });
            Check(items.Items.Count == 5 && Visuals<StackPanel>(items).Any(), "Default list renders all persisted favorites");
            Check(Visuals<TextBlock>(items).Any(t => t.Text == "资源字典"), "List renders Unicode names");
            Check(((SolidColorBrush)window.Background).Color == Colors.White, "Content uses the neutral white theme");
            Check(window.FindName("CardsButton") == null && window.FindName("HintLabel") == null, "Card mode and persistent instruction footer are removed");
            Check(((Border)window.FindName("StatusPanel")).Visibility == Visibility.Collapsed, "Idle view has no filler status message");
            var compactHeight = Visuals<Border>(items).First(b => b.Tag is Favorite).ActualHeight;
            Check(compactHeight <= 44 && !Visuals<TextBlock>(items).Any(t => t.Text == "正在进行的项目"), "Compact rows fit names and paths on one line without notes");
            Snapshot(window, args.FirstOrDefault(), "compact.png");

            var openButton = Visuals<Button>(items).Single(b => b.DataContext is Favorite favorite && favorite.Id == f1.Id && b.Content as string == "打开");
            try
            {
                openButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(launchStarted.Wait(TimeSpan.FromSeconds(2)), "Open dispatches to the shell without waiting for folder contents");
                Check(launchInfo is { UseShellExecute: true, Verb: "explore" } && launchInfo.FileName == root, "Open passes the folder directly to the Windows shell");
                openButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Volatile.Read(ref launchCount) == 1, "Repeated clicks share the pending folder request");
                var responsive = false;
                window.Dispatcher.BeginInvoke(() => responsive = true);
                Pump();
                Check(responsive && !releaseLaunch.IsSet, "Window dispatcher stays responsive while the shell is blocked");
            }
            finally { releaseLaunch.Set(); }
            PumpUntil(() => ((TextBlock)window.FindName("StatusLabel")).Text.StartsWith("已请求打开", StringComparison.Ordinal));
            openButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => Volatile.Read(ref launchCount) == 2);
            PumpUntil(() => ((TextBlock)window.FindName("StatusLabel")).Text.StartsWith("已请求打开", StringComparison.Ordinal));
            Check(launchCount == 2, "A completed folder request can be opened again");

            ProcessStartInfo? offlineRequest = null;
            new FolderLauncher(info => offlineRequest = info).OpenAsync(@"\\folder-shelf-test.invalid\Offline Folder").GetAwaiter().GetResult();
            Check(offlineRequest?.FileName == @"\\folder-shelf-test.invalid\Offline Folder", "Offline UNC paths reach the shell without an existence probe");
            var shellError = false;
            try { new FolderLauncher(_ => throw new Win32Exception(3)).OpenAsync(root).GetAwaiter().GetResult(); }
            catch (Win32Exception ex) { shellError = ex.NativeErrorCode == 3; }
            Check(shellError, "Shell failures propagate for the window to report");

            Click(window, "ExpandedButton");
            Check(Visuals<Border>(items).First(b => b.Tag is Favorite).ActualHeight > compactHeight && Visuals<TextBlock>(items).Any(t => t.Text == "正在进行的项目"), "Expanded rows show paths and notes with more room");
            Check(store.Load().Library is { View: ShelfView.List, CompactList: false }, "Expanded list preference persists immediately");
            Snapshot(window, args.FirstOrDefault(), "expanded.png");
            window.Width = 960;
            window.UpdateLayout(); Pump();
            Check(items.ActualWidth <= ((ScrollViewer)window.FindName("ItemsScroll")).ViewportWidth + 1, "Expanded list fits the minimum supported window width");
            window.Width = 1180;
            Click(window, "CompactButton");
            Check(store.Load().Library.CompactList, "Switching back to compact updates the saved preference");

            Click(window, "UngroupedButton");
            Check(items.Items.Count == 1 && ((Favorite)items.Items[0]).GroupId == null && ((TextBlock)window.FindName("PageTitle")).Text == "未分组", "Ungrouped navigation excludes all grouped favorites");
            Check(store.Load().Library.SelectedGroupId == Guid.Empty && ((TextBlock)window.FindName("UngroupedCount")).Text == "1", "Ungrouped selection and counter persist correctly");
            Click(window, "AllButton");

            var search = (TextBox)window.FindName("SearchBox");
            search.Text = "项目";
            window.UpdateLayout(); Pump(200);
            CheckTextInsets(search, "Search", 32, true);
            Snapshot(window, args.FirstOrDefault(), "search.png");
            Click(window, "ClearSearch"); Pump(200);
            search.Text = "设计说明";
            Pump(200);
            Check(items.Items.Count == 1 && ((Favorite)items.Items[0]).Id == f2.Id, "Debounced search matches notes");
            search.Text = "no-such-folder-123";
            Pump(200);
            Check(items.Items.Count == 0 && ((Border)window.FindName("EmptyPanel")).Visibility == Visibility.Visible, "Search with no matches displays empty state");
            Check(((TextBlock)window.FindName("EmptyDescription")).Text.Contains("关键词") && ((Button)window.FindName("EmptyAddButton")).Visibility == Visibility.Collapsed, "Empty search suggests changing the query rather than adding a folder");
            Click(window, "ClearSearch");
            Pump(200);
            Check(items.Items.Count == 5, "Clear search restores favorites");

            var tree = (TreeView)window.FindName("GroupTree");
            ((TreeViewItem)tree.Items[0]).IsSelected = true;
            window.UpdateLayout();
            Pump();
            Check(items.Items.Count == 4 && ((TextBlock)window.FindName("PageTitle")).Text == "工作项目", "Tree navigation includes descendant favorites");
            var selectedNode = (TreeViewItem)tree.Items[0];
            var selectedRow = (Border)selectedNode.Template.FindName("Row", selectedNode);
            Check(selectedRow.ActualWidth >= tree.ActualWidth - 4, "Selected group highlight spans the navigation row");
            search.Focus(); Pump();
            Check(((SolidColorBrush)selectedRow.Background).Color == (Color)ColorConverter.ConvertFromString("#E6EBFC"), "Group selection stays visible when focus moves into search");
            Snapshot(window, args.FirstOrDefault(), "group.png");
            Click(window, "AllButton");
            Click(window, "CanvasButton");
            Check(Visuals<Canvas>(items).Any(), "Canvas view creates a real canvas panel");
            Click(window, "ArrangeButton");
            var persisted = store.Load().Library;
            Check(persisted.Favorites[0].X == 0 && persisted.Favorites[1].X > 0, "Arrange canvas persists positions");
            var presenter = items.ItemContainerGenerator.ContainerFromIndex(0) as ContentPresenter;
            Check(presenter != null && Canvas.GetLeft(presenter) == 0 && Canvas.GetTop(presenter) == 0, "Canvas container binds stored positions");
            Snapshot(window, args.FirstOrDefault(), "canvas.png");

            var card = Visuals<CanvasCard>(items).First();
            var savedBeforeFeedback = File.ReadAllText(store.FilePath);
            var sizeBeforeFeedback = card.RenderSize;
            var xBeforeFeedback = Canvas.GetLeft(presenter!);
            var yBeforeFeedback = Canvas.GetTop(presenter!);
            Check(card.Style.Triggers.OfType<Trigger>().Any(t => t.Property == UIElement.IsMouseOverProperty), "Canvas cards define a mouse hover response");
            card.Focus(); window.UpdateLayout(); Pump();
            Check(((SolidColorBrush)card.BorderBrush).Color == (Color)ColorConverter.ConvertFromString("#4361D9"), "Clicked or keyboard-focused canvas card has a clear selection border");
            Snapshot(window, args.FirstOrDefault(), "canvas-selected.png");
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Check(card.IsPressed && ((SolidColorBrush)card.Background).Color == (Color)ColorConverter.ConvertFromString("#E5ECFF"), "Pressing a canvas card darkens its background");
            window.UpdateLayout(); Pump();
            Snapshot(window, args.FirstOrDefault(), "canvas-pressed.png");
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            Check(!card.IsPressed, "Releasing a canvas card clears the pressed state");
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            card.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            Check(!card.IsPressed, "Leaving the card before dragging clears the pressed feedback");
            var childButton = Visuals<Button>(card).First();
            childButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Check(!card.IsPressed, "Card action buttons do not start a card press");
            card.SetDragging(true);
            Check(card.IsDragging && card.Cursor == Cursors.SizeAll, "Dragging a canvas card shows a move cursor");
            card.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.LostMouseCaptureEvent });
            Check(!card.IsDragging && !card.IsPressed, "Losing capture clears transient drag feedback");
            window.UpdateLayout();
            var feedbackTimer = Stopwatch.StartNew();
            for (var i = 0; i < 1000; i++)
            {
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            }
            feedbackTimer.Stop();
            Console.WriteLine($"PERF canvas feedback: 1000 press/release pairs = {feedbackTimer.Elapsed.TotalMilliseconds:F2} ms (state dispatch only; excludes rendering)");
            Console.WriteLine($"LAYOUT canvas feedback: measure={card.IsMeasureValid}, arrange={card.IsArrangeValid}, size={sizeBeforeFeedback}->{card.RenderSize}, x={xBeforeFeedback}->{Canvas.GetLeft(presenter!)}, y={yBeforeFeedback}->{Canvas.GetTop(presenter!)}");
            Check(card.IsMeasureValid && card.RenderSize == sizeBeforeFeedback && Canvas.GetLeft(presenter!) == xBeforeFeedback && Canvas.GetTop(presenter!) == yBeforeFeedback, "Card feedback leaves measurement, dimensions and canvas position unchanged");
            Check(File.ReadAllText(store.FilePath) == savedBeforeFeedback, "Card feedback never saves or changes the library");
            search.Focus(); Pump();

            Click(window, "UngroupedButton");

            var dialog = new EditDialog(window, persisted, persisted.Favorites[0], null);
            Check(dialog.Content is Grid && dialog.Width == 510, "Editor constructs successfully with persisted data");
            dialog.Show(); dialog.UpdateLayout(); Pump();
            var fields = Visuals<TextBox>(dialog).ToList();
            Check(fields.Count == 3, "Editor displays folder path, name and note inputs");
            CheckTextInsets(fields[0], "Folder path", 10, true);
            CheckTextInsets(fields[1], "Name", 10, true);
            fields[2].Text = "测试备注第一行\n第二行";
            dialog.UpdateLayout(); Pump();
            CheckTextInsets(fields[2], "Note", 10, false);
            Check(fields[0].ActualHeight == 36 && fields[1].ActualHeight == 36, "Single line editor inputs keep a compact 36 px height");
            Check(dialog.Icon != null, "Editor uses the same application icon");
            Snapshot(dialog, args.FirstOrDefault(), "editor.png");
            Snapshot(dialog, args.FirstOrDefault(), "editor-150.png", 144);
            fields[2].Text = string.Join("\n", Enumerable.Range(1, 30).Select(i => "备注第 " + i + " 行"));
            fields[2].Select(fields[2].Text.Length, 0); fields[2].ScrollToEnd();
            dialog.UpdateLayout(); Pump();
            var lastLine = fields[2].GetRectFromCharacterIndex(fields[2].Text.Length);
            Check(!lastLine.IsEmpty && lastLine.Bottom <= fields[2].ActualHeight && lastLine.Top >= 0, "Long notes scroll the last line into view without clipping");
            dialog.Close();
            // Do not open Explorer or the system picker in unattended regression tests.
            window.Close();
            window = new MainWindow(temp);
            window.Show(); Pump();
            Check(Visuals<Canvas>((ItemsControl)window.FindName("FavoriteItems")).Any(), "Restart restores canvas view and saved library");
            Check(((ItemsControl)window.FindName("FavoriteItems")).Items.Count == 1 && ((TextBlock)window.FindName("PageTitle")).Text == "未分组", "Restart restores ungrouped filter without changing favorite membership");
            Console.WriteLine($"{_passed} UI checks passed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            window?.Close();
            app.Shutdown();
            Directory.Delete(temp, true);
        }
    }

    private static void Check(bool value, string description)
    {
        if (!value) throw new Exception(description);
        _passed++;
        Console.WriteLine("PASS " + description);
    }

    private static void Click(Window window, string name)
    {
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Pump();
    }

    private static void Pump(int milliseconds = 40)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(3)) throw new TimeoutException("UI operation did not complete.");
            Pump(20);
        }
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static void CheckTextInsets(TextBox field, string label, double left, bool centered)
    {
        field.UpdateLayout();
        var rect = field.GetRectFromCharacterIndex(0);
        Console.WriteLine($"MEASURE {label}: text={rect}, input={field.ActualWidth}x{field.ActualHeight}");
        Check(!rect.IsEmpty && rect.X >= left && rect.X <= left + 3, label + " applies horizontal padding exactly once");
        Check(rect.Top >= 0 && rect.Bottom <= field.ActualHeight - 1 && rect.Height >= field.FontSize, label + " text is fully visible inside the input");
        if (centered) Check(Math.Abs(rect.Top - (field.ActualHeight - rect.Bottom)) <= 3, label + " text is vertically centered");
        else Check(rect.Top >= 6 && rect.Top <= 9, label + " text starts at the top inset");
    }

    private static void Snapshot(Window window, string? output, string fileName, double dpi = 96)
    {
        if (output == null) return;
        Directory.CreateDirectory(output);
        var surface = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * dpi / 96), (int)Math.Ceiling(surface.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, fileName));
        encoder.Save(stream);
    }

}
