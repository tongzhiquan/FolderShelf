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

            CheckCanvasStartup(temp, args.FirstOrDefault());
            CheckCanvasFolderDrop(temp, args.FirstOrDefault());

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

    private static void CheckCanvasStartup(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "canvas-startup");
        var data = new Library { View = ShelfView.Canvas };
        var moving = data.AddFavorite(Path.Combine(tempRoot, "one"), "移动这张", "", null);
        var stationary = data.AddFavorite(Path.Combine(tempRoot, "two"), "固定卡片", "", null);
        moving.X = 30; moving.Y = 40;
        stationary.X = 310; stationary.Y = 65;
        var store = new LibraryStore(Path.Combine(folder, "library.json"));
        store.Save(data);
        // Reopen twice: this used to fail only on the first extent update of each window.
        for (var run = 0; run < 2; run++)
        {
            var window = new MainWindow(folder);
            try
            {
                window.Show(); window.UpdateLayout(); Pump();
                var items = (ItemsControl)window.FindName("FavoriteItems");
                var scroll = (ScrollViewer)window.FindName("ItemsScroll");
                var card = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == stationary.Id);
                bool ExtentMatchesContent() => items.Width == Math.Max(scroll.ViewportWidth, items.Items.Cast<Favorite>().Max(f => f.X) + 280) &&
                    items.Height == Math.Max(scroll.ViewportHeight, items.Items.Cast<Favorite>().Max(f => f.Y) + 210);
                var before = card.TranslatePoint(new Point(0, 0), scroll);
                var savedBeforeLayout = File.ReadAllText(store.FilePath);
                Console.WriteLine($"CANVAS before first resize: origin={items.TranslatePoint(new Point(), scroll)}, size={items.Width}x{items.Height}, viewport={scroll.ViewportWidth}x{scroll.ViewportHeight}, offset={scroll.HorizontalOffset},{scroll.VerticalOffset}");
                Snapshot(window, screenshots, "canvas-startup-before.png");
                // Invoke the production extent calculation from the drag handler;
                // no native mouse input is needed to reproduce the layout shift.
                void Resize()
                {
                    typeof(MainWindow).GetMethod("ResizeCanvas", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
                    window.UpdateLayout(); Pump();
                }
                Resize();
                var after = card.TranslatePoint(new Point(0, 0), scroll);
                Console.WriteLine($"CANVAS after first resize: origin={items.TranslatePoint(new Point(), scroll)}, size={items.Width}x{items.Height}, viewport={scroll.ViewportWidth}x{scroll.ViewportHeight}, offset={scroll.HorizontalOffset},{scroll.VerticalOffset}, stationary delta={after - before}");
                Snapshot(window, screenshots, "canvas-startup-after.png");
                Check((after - before).Length < 0.1, "Cold-start canvas keeps stationary cards fixed on the first drag extent update");
                Check(items.TranslatePoint(new Point(), scroll) == new Point() && ExtentMatchesContent(),
                    "Startup anchors the canvas at the origin and sizes it to the real viewport or card extents");
                Check((before - new Point(stationary.X, stationary.Y)).Length < 1, "Reopened canvas displays saved coordinates without a centering offset");

                window.Width += 80; window.Height += 50;
                window.UpdateLayout(); Pump();
                Check((card.TranslatePoint(new Point(), scroll) - before).Length < 0.1 && ExtentMatchesContent(),
                    "Resizing a window updates canvas extents without shifting cards");

                var movingModel = items.Items.Cast<Favorite>().Single(f => f.Id == moving.Id);
                var movingCard = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == moving.Id);
                var movingContainer = (ContentPresenter)items.ItemContainerGenerator.ContainerFromItem(movingModel);
                var movingBefore = movingCard.TranslatePoint(new Point(), scroll);
                movingModel.X += 28; movingModel.Y += 24;
                Canvas.SetLeft(movingContainer, movingModel.X); Canvas.SetTop(movingContainer, movingModel.Y);
                Resize();
                var movingDelta = movingCard.TranslatePoint(new Point(), scroll) - movingBefore;
                Check((card.TranslatePoint(new Point(), scroll) - before).Length < 0.1 && (movingDelta - new Vector(28, 24)).Length < 0.1,
                    "Moving one canvas card changes only that card's screen position");

                movingModel.X = scroll.ViewportWidth + 180; movingModel.Y = scroll.ViewportHeight + 120;
                Canvas.SetLeft(movingContainer, movingModel.X); Canvas.SetTop(movingContainer, movingModel.Y);
                Resize();
                Check(scroll.ScrollableWidth > 0 && scroll.ScrollableHeight > 0 && (card.TranslatePoint(new Point(), scroll) - before).Length < 0.1,
                    "Growing the canvas past the viewport adds scrollbars without shifting other cards");
                scroll.ScrollToHorizontalOffset(80); scroll.ScrollToVerticalOffset(45);
                window.UpdateLayout(); Pump();
                var scrolled = card.TranslatePoint(new Point(), scroll);
                Resize();
                Check((card.TranslatePoint(new Point(), scroll) - scrolled).Length < 0.1 && scroll.HorizontalOffset == 80 && scroll.VerticalOffset == 45,
                    "Repeated extent updates preserve a scrolled canvas viewport");
                Check(File.ReadAllText(store.FilePath) == savedBeforeLayout && ((Favorite)card.Tag).X == stationary.X && ((Favorite)card.Tag).Y == stationary.Y,
                    "Canvas layout synchronization does not write data or mutate stationary coordinates");

                Click(window, "CompactButton");
                Check(items.HorizontalAlignment == HorizontalAlignment.Stretch && items.VerticalAlignment == VerticalAlignment.Stretch && double.IsNaN(items.Width),
                    "Returning to a list restores automatic stretched layout");
                Click(window, "CanvasButton");
                // The second run reloads the saved large, scrollable canvas.
            }
            finally { window.Close(); }
        }
    }

    private static void Click(Window window, string name)
    {
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Pump();
    }

    private static void CheckCanvasFolderDrop(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "canvas-drop");
        var source = Path.Combine(folder, "dropped-folder");
        Directory.CreateDirectory(source);
        var data = new Library { View = ShelfView.Canvas };
        var hiddenGroup = data.AddGroup("其他分组");
        var targetGroup = data.AddGroup("拖入目标");
        data.SelectedGroupId = targetGroup.Id;
        // Other groups must not force a new card into an offscreen global grid slot.
        for (var i = 0; i < 12; i++) data.AddFavorite(Path.Combine(folder, "hidden-" + i), "其他收藏 " + i, "", hiddenGroup.Id);
        var store = new LibraryStore(Path.Combine(folder, "library.json"));
        store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var release = new Point(135, 110);
            var operation = window.DropFoldersAsync([source], scroll.TranslatePoint(release, window));
            PumpUntil(() => operation.IsCompleted);
            operation.GetAwaiter().GetResult();
            window.UpdateLayout(); Pump();
            var added = store.Load().Library.Favorites.Single(f => f.Path == source);
            Console.WriteLine($"DROP release={release}, stored={added.X},{added.Y}");
            Check(added.X == release.X && added.Y == release.Y && added.GroupId == targetGroup.Id,
                "Dropping into an empty group places its card at the release point instead of a global grid slot");
            var card = Visuals<CanvasCard>(items).Single();
            Check((card.TranslatePoint(new Point(), scroll) - release).Length < 1, "Dropped card appears at the release point on screen");
            Snapshot(window, screenshots, "canvas-folder-drop.png");

            void Drop(Point viewportRelease, params string[] sources)
            {
                var task = window.DropFoldersAsync(sources, scroll.TranslatePoint(viewportRelease, window));
                PumpUntil(() => task.IsCompleted);
                task.GetAwaiter().GetResult();
                window.UpdateLayout(); Pump();
            }
            string NewFolder(string name) => Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
            Favorite Saved(string path) => store.Load().Library.Favorites.Single(f => f.Path == path);

            Drop(new Point(410, 230), source);
            Check(Saved(source).X == release.X && Saved(source).Y == release.Y && store.Load().Library.Favorites.Count == 13,
                "Dropping a duplicate leaves its existing location and favorite count unchanged");

            window.Close();
            var expanded = store.Load().Library;
            var distant = expanded.AddFavorite(NewFolder("distant-card"), "远处的卡片", "", targetGroup.Id, (1800, 1400));
            store.Save(expanded);
            window = new MainWindow(folder);
            window.Show(); window.UpdateLayout(); Pump();
            scroll = (ScrollViewer)window.FindName("ItemsScroll");
            items = (ItemsControl)window.FindName("FavoriteItems");
            Check(Saved(source).X == release.X && Saved(source).Y == release.Y, "Restart preserves the folder drop position");

            scroll.ScrollToHorizontalOffset(240); scroll.ScrollToVerticalOffset(185);
            window.UpdateLayout(); Pump();
            var scrollX = scroll.HorizontalOffset;
            var scrollY = scroll.VerticalOffset;
            var scrolledSource = NewFolder("滚动后拖入 空格");
            var scrolledRelease = new Point(127.5, 96.25);
            Drop(scrolledRelease, scrolledSource);
            var scrolledFavorite = Saved(scrolledSource);
            Console.WriteLine($"SCROLLED DROP release={scrolledRelease}, scroll={scrollX},{scrollY}, stored={scrolledFavorite.X},{scrolledFavorite.Y}");
            Check(scrolledFavorite.X == scrollX + scrolledRelease.X && scrolledFavorite.Y == scrollY + scrolledRelease.Y,
                "Scrolled drop coordinates include both horizontal and vertical scroll offsets");
            var scrolledCard = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == scrolledFavorite.Id);
            Check(scroll.HorizontalOffset == scrollX && scroll.VerticalOffset == scrollY && (scrolledCard.TranslatePoint(new Point(), scroll) - scrolledRelease).Length < 1,
                "Adding a card preserves the viewport and its visible release position");

            var preserved = store.Load().Library.Favorites.ToDictionary(f => f.Id, f => (f.X, f.Y));
            var batch = Enumerable.Range(1, 4).Select(i => NewFolder("batch-" + i)).ToArray();
            var ordinaryFile = Path.Combine(folder, "ordinary-file.txt");
            File.WriteAllText(ordinaryFile, "not a folder");
            var batchRelease = new Point(80, 90);
            var columns = Math.Max(1, (int)((scroll.ViewportWidth - batchRelease.X) / 264));
            Drop(batchRelease, [source, ordinaryFile, .. batch]);
            Check(batch.Select((path, i) => (Favorite: Saved(path), Index: i)).All(item =>
                    item.Favorite.X == scrollX + batchRelease.X + item.Index % columns * 264 &&
                    item.Favorite.Y == scrollY + batchRelease.Y + item.Index / columns * 174),
                "Batch drop starts at the release point and skips duplicates and files without consuming placement slots");
            Check(store.Load().Library.Favorites.Where(f => preserved.ContainsKey(f.Id)).All(f => preserved[f.Id] == (f.X, f.Y)),
                "Positioning dropped cards never rearranges existing favorites in any group");
            Snapshot(window, screenshots, "canvas-folder-drop-scrolled.png");

            var edgeSource = NewFolder("viewport-edge");
            var edgeRelease = new Point(scroll.ViewportWidth - 8, scroll.ViewportHeight - 8);
            Drop(edgeRelease, edgeSource);
            Check(Saved(edgeSource).X == scrollX + edgeRelease.X && Saved(edgeSource).Y == scrollY + edgeRelease.Y,
                "A drop near the viewport edge keeps the exact release point instead of snapping elsewhere");

            var pendingSource = NewFolder("pending-drop");
            var pendingRelease = new Point(110, 100);
            var expectedPending = new Point(scroll.HorizontalOffset + pendingRelease.X, scroll.VerticalOffset + pendingRelease.Y);
            var pending = window.DropFoldersAsync([pendingSource], scroll.TranslatePoint(pendingRelease, window));
            Click(window, "UngroupedButton");
            PumpUntil(() => pending.IsCompleted); pending.GetAwaiter().GetResult();
            Check(Saved(pendingSource).GroupId == targetGroup.Id && Saved(pendingSource).X == expectedPending.X && Saved(pendingSource).Y == expectedPending.Y,
                "Changing groups during validation does not change the captured drop destination");

            Click(window, "AllButton");
            Click(window, "CompactButton");
            var listSource = NewFolder("list-drop");
            Drop(new Point(133, 117), listSource);
            var listFavorite = Saved(listSource);
            Check(listFavorite.GroupId == null && listFavorite.X % 264 == 0 && listFavorite.Y % 174 == 0,
                "List-mode imports retain automatic placement rather than using mouse coordinates");

            window.Close();
            window = new MainWindow(folder);
            window.Show(); window.UpdateLayout(); Pump();
            Check(Saved(scrolledSource).X == scrolledFavorite.X && Saved(scrolledSource).Y == scrolledFavorite.Y && Saved(distant.Path).X == 1800,
                "Saved drop positions and preexisting canvas positions survive another restart");
        }
        finally { window.Close(); }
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
