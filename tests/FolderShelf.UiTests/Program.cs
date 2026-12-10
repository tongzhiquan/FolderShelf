using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
            CheckSettingsAndManagement(temp, args.FirstOrDefault());
            CheckCanvasViewManagement(temp, args.FirstOrDefault());
            CheckCanvasPanning(temp, args.FirstOrDefault());
            CheckCanvasEdgeDrag(temp, args.FirstOrDefault());
            CheckScrollbarsAndHelp(temp, args.FirstOrDefault());
            CheckSharedControls(temp, args.FirstOrDefault());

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
            Check(card.Style.BasedOn!.Triggers.OfType<Trigger>().Any(t => t.Property == UIElement.IsMouseOverProperty), "Canvas cards inherit the shared mouse hover response");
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
            Check(card.IsDragging && ReferenceEquals(card.Cursor, AppCursors.Grabbing), "Dragging a canvas card shows the shared grabbing-hand cursor");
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
        data.Preferences.CanvasRange = CanvasRangeMode.Content;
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
        data.Preferences.DropAlignment = CanvasDropAlignment.TopLeft;
        data.Preferences.CanvasRange = CanvasRangeMode.Content;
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

    private static void CheckSettingsAndManagement(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "settings-management");
        Directory.CreateDirectory(folder);
        var data = new Library { View = ShelfView.Canvas };
        data.Preferences.CanvasRange = CanvasRangeMode.Content;
        data.AddFavorite(Path.Combine(folder, "distant"), "远处收藏", "", null, (1600, 1200));
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            Check(window.FindName("SettingsButton") is Button && window.FindName("CheckPathsButton") is Button, "Sidebar exposes settings and path detection entries");
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            scroll.ScrollToHorizontalOffset(240); scroll.ScrollToVerticalOffset(150); window.UpdateLayout(); Pump();
            var centerSource = Directory.CreateDirectory(Path.Combine(folder, "center-drop")).FullName;
            var release = new Point(300, 190);
            var expectedCenter = new Point(scroll.HorizontalOffset + release.X - 123, scroll.VerticalOffset + release.Y - 78);
            var drop = window.DropFoldersAsync([centerSource], scroll.TranslatePoint(release, window));
            PumpUntil(() => drop.IsCompleted); drop.GetAwaiter().GetResult(); window.UpdateLayout(); Pump();
            var centered = store.Load().Library.Favorites.Single(f => f.Path == centerSource);
            Check(centered.X == expectedCenter.X && centered.Y == expectedCenter.Y, "Default center alignment includes scroll offsets and half the visible card size");
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var card = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == centered.Id);
            Check((card.TranslatePoint(new Point(123, 78), scroll) - release).Length < 1, "Dropped card center visually matches the release point");

            scroll.ScrollToHorizontalOffset(0); scroll.ScrollToVerticalOffset(0); window.UpdateLayout(); Pump();
            var edgeSource = Directory.CreateDirectory(Path.Combine(folder, "center-edge")).FullName;
            drop = window.DropFoldersAsync([edgeSource], scroll.TranslatePoint(new Point(8, 8), window));
            PumpUntil(() => drop.IsCompleted); drop.GetAwaiter().GetResult();
            Check(store.Load().Library.Favorites.Single(f => f.Path == edgeSource) is { X: 0, Y: 0 }, "Center placement clamps at the nonnegative canvas boundary");

            var original = store.Load().Library.Preferences;
            var settings = new SettingsDialog(window, original);
            settings.Show(); settings.UpdateLayout(); Pump();
            var alignment = Visuals<ComboBox>(settings).Single(c => c.Name == "DropAlignmentBox");
            alignment.SelectedIndex = 1;
            Visuals<CheckBox>(settings).Single(c => c.Name == "ConfirmRemovalBox").IsChecked = false;
            Visuals<CheckBox>(settings).Single(c => c.Name == "AlwaysOnTopBox").IsChecked = true;
            var timeout = Visuals<ComboBox>(settings).Single(c => c.Name == "PathTimeoutBox");
            timeout.SelectedItem = timeout.Items.Cast<ComboBoxItem>().Single(i => (int)i.Tag == 10);
            settings.UpdateLayout(); Pump();
            Snapshot(settings, screenshots, "settings.png");
            Visuals<Button>(settings).Single(b => b.Name == "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(settings.Saved && original.DropAlignment == CanvasDropAlignment.Center, "Saving settings edits a copy until the owner applies it");
            window.ApplyPreferences(settings.Preferences);
            Check(window.Topmost && store.Load().Library.Preferences is { DropAlignment: CanvasDropAlignment.TopLeft, ConfirmRemoval: false, PathCheckTimeoutSeconds: 10 }, "Settings apply immediately and persist to the library");
            var cancelled = new SettingsDialog(window, settings.Preferences);
            cancelled.Show(); cancelled.UpdateLayout(); Pump();
            Visuals<ComboBox>(cancelled).Single(c => c.Name == "DropAlignmentBox").SelectedIndex = 0;
            cancelled.Close();
            Check(!cancelled.Saved && store.Load().Library.Preferences.DropAlignment == CanvasDropAlignment.TopLeft, "Closing settings without saving leaves preferences unchanged");

            var cornerSource = Directory.CreateDirectory(Path.Combine(folder, "corner-drop")).FullName;
            drop = window.DropFoldersAsync([cornerSource], scroll.TranslatePoint(release, window));
            PumpUntil(() => drop.IsCompleted); drop.GetAwaiter().GetResult(); window.UpdateLayout(); Pump();
            Check(store.Load().Library.Favorites.Single(f => f.Path == cornerSource) is { X: 300, Y: 190 }, "Top-left placement remains configurable after saving settings");

            var search = (TextBox)window.FindName("SearchBox");
            var beforeDelete = store.Load().Library.Favorites.Count;
            search.Focus();
            search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Delete) { RoutedEvent = Keyboard.KeyDownEvent });
            Check(store.Load().Library.Favorites.Count == beforeDelete, "Delete in the search field never removes a favorite");
            card = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Path == cornerSource);
            card.Focus();
            card.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Delete) { RoutedEvent = Keyboard.KeyDownEvent });
            window.UpdateLayout(); Pump();
            Check(store.Load().Library.Favorites.Count == beforeDelete - 1 && Directory.Exists(cornerSource), "Delete removes a focused card record while preserving its actual directory");
            Click(window, "CompactButton");
            var listRow = Visuals<Border>(items).Single(b => b.Tag is Favorite f && f.Path == edgeSource);
            listRow.Focus();
            listRow.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Delete) { RoutedEvent = Keyboard.KeyDownEvent });
            Check(store.Load().Library.Favorites.Count == beforeDelete - 2 && Directory.Exists(edgeSource), "Delete also removes a focused list row without touching its directory");

            var targets = new[] { new PathTarget(Guid.NewGuid(), "存在的目录", "available"), new PathTarget(Guid.NewGuid(), "已移动的目录", "missing"), new PathTarget(Guid.NewGuid(), "离线共享", "offline") };
            var checker = new PathHealthChecker(path => new(path == "available" ? PathHealth.Available : path == "missing" ? PathHealth.Missing : PathHealth.Unavailable,
                path == "missing" ? "目录路径已不存在" : path == "offline" ? "网络共享不可访问" : "目录可访问"));
            var check = new PathCheckDialog(window, targets, 5, checker, autoStart: false);
            check.Show(); check.UpdateLayout(); Pump();
            var scan = check.ScanAsync(); PumpUntil(() => scan.IsCompleted); scan.GetAwaiter().GetResult(); check.UpdateLayout(); Pump();
            var table = Visuals<DataGrid>(check).Single();
            Check(table.Items.Count == 2 && table.Items.Cast<PathCheckRow>().Any(r => r.Result.Health == PathHealth.Missing) && table.Items.Cast<PathCheckRow>().Any(r => r.Result.Health == PathHealth.Unavailable), "Detection displays missing paths separately from inaccessible paths");
            Visuals<CheckBox>(check).Single(c => c.Name == "OnlyIssuesBox").IsChecked = false; check.UpdateLayout(); Pump();
            Check(table.Items.Count == 3 && Visuals<TextBlock>(check).Any(t => t.Text.Contains("已不存在 1")), "Detection can show all results with accurate status totals");
            Snapshot(check, screenshots, "path-detection.png");
            var beforeScan = File.ReadAllText(store.FilePath);
            table.SelectedItem = table.Items.Cast<PathCheckRow>().Single(r => r.Result.Health == PathHealth.Missing);
            Visuals<Button>(check).Single(b => b.Name == "EditCheckedButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(check.FavoriteIdToEdit == targets[1].Id, "Path detection returns the selected favorite for editing");
            Check(File.ReadAllText(store.FilePath) == beforeScan, "Path detection never modifies the collection");

            using var releaseProbe = new ManualResetEventSlim(false);
            var slowCheck = new PathCheckDialog(window, targets.Take(1), 5, new PathHealthChecker(_ => { releaseProbe.Wait(TimeSpan.FromSeconds(5)); return new(PathHealth.Available, "ok"); }), autoStart: false);
            try
            {
                slowCheck.Show(); slowCheck.UpdateLayout(); Pump();
                var pendingScan = slowCheck.ScanAsync();
                var stopButton = Visuals<Button>(slowCheck).Single(b => b.Name == "StopScanButton");
                Check(stopButton.IsEnabled, "Path scan exposes an enabled stop action while waiting");
                stopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => pendingScan.IsCompleted); pendingScan.GetAwaiter().GetResult();
                Check(Visuals<TextBlock>(slowCheck).Any(t => t.Text.StartsWith("已停止", StringComparison.Ordinal)) && !stopButton.IsEnabled, "Stopping a slow scan returns the UI to an idle cancelled state");
            }
            finally { releaseProbe.Set(); slowCheck.Close(); }
            window.Close(); window = new MainWindow(folder); window.Show(); window.UpdateLayout(); Pump();
            Check(window.Topmost && store.Load().Library.Preferences.DropAlignment == CanvasDropAlignment.TopLeft, "Restart restores window and drop alignment settings");
        }
        finally { window.Close(); }
    }

    private static void CheckCanvasViewManagement(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "canvas-view");
        var data = new Library { View = ShelfView.Canvas };
        data.Preferences.CanvasRange = CanvasRangeMode.Content;
        data.AddFavorite(Path.Combine(folder, "one"), "项目一", "", null, (60, 70));
        data.AddFavorite(Path.Combine(folder, "two"), "项目二", "", null, (950, 720));
        data.AddFavorite(Path.Combine(folder, "three"), "项目三", "", null, (1800, 200));
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var initialFile = File.ReadAllText(store.FilePath);
            Check(((Border)window.FindName("CanvasTools")).Visibility == Visibility.Visible, "Canvas view exposes zoom, fit and reset controls");
            scroll.ScrollToVerticalOffset(90); window.UpdateLayout(); Pump();
            Check(window.HandleCanvasWheel(-120, ModifierKeys.Shift, new Point(250, 180)), "Shift wheel is handled by canvas horizontal navigation");
            window.UpdateLayout(); Pump();
            Check(scroll.HorizontalOffset > 0 && scroll.VerticalOffset == 90, "Shift wheel moves horizontally without changing the vertical viewport");
            window.HandleCanvasWheel(120, ModifierKeys.Shift, new Point(250, 180)); window.UpdateLayout(); Pump();
            Check(scroll.HorizontalOffset == 0, "Reverse Shift wheel returns the horizontal viewport");
            Check(!window.HandleCanvasWheel(-120, ModifierKeys.None, new Point(250, 180)), "Normal wheel retains standard vertical scrolling");

            scroll.ScrollToHorizontalOffset(220); scroll.ScrollToVerticalOffset(150); window.UpdateLayout(); Pump();
            var anchor = new Point(250, 180);
            var anchorModel = scroll.TranslatePoint(anchor, items);
            window.SetCanvasZoom(1.5, anchor); Pump();
            Check(window.CanvasZoom == 1.5 && (items.TranslatePoint(anchorModel, scroll) - anchor).Length < 2, "Zoom keeps the model point under its screen anchor");
            var first = Visuals<CanvasCard>(items).First();
            var visualBounds = first.TransformToAncestor(scroll).TransformBounds(new Rect(first.RenderSize));
            Check(Math.Abs(visualBounds.Width - 369) < 1 && Math.Abs(visualBounds.Height - 234) < 1, "Global canvas zoom scales card geometry and text together");
            var firstModel = (Favorite)first.Tag;
            var original = new Point(firstModel.X, firstModel.Y);
            window.MoveCanvasFavorite(firstModel, new Point(original.X + 20, original.Y + 10));
            window.UpdateLayout(); Pump();
            var movedBounds = first.TransformToAncestor(scroll).TransformBounds(new Rect(first.RenderSize));
            Check(Math.Abs(movedBounds.X - visualBounds.X - 30) < 1 && Math.Abs(movedBounds.Y - visualBounds.Y - 15) < 1,
                "Dragging in model coordinates respects the current display scale");
            window.MoveCanvasFavorite(firstModel, original); window.UpdateLayout(); Pump();
            Check(window.HandleCanvasWheel(120, ModifierKeys.Control, anchor) && window.CanvasZoom > 1.5, "Ctrl wheel zooms around the pointer");
            window.SetCanvasZoom(0.001); Check(window.CanvasZoom == 0.1 && !((Button)window.FindName("ZoomOutButton")).IsEnabled, "Zoom respects its lower bound");
            window.SetCanvasZoom(100); Check(window.CanvasZoom == 3 && !((Button)window.FindName("ZoomInButton")).IsEnabled, "Zoom respects its upper bound");
            window.FitCanvasView(); Pump();
            Check(Visuals<CanvasCard>(items).All(c =>
            {
                var bounds = c.TransformToAncestor(scroll).TransformBounds(new Rect(c.RenderSize));
                return bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= scroll.ViewportWidth + 1 && bounds.Bottom <= scroll.ViewportHeight + 1;
            }), "Fit canvas brings all visible-group cards into the viewport");
            Snapshot(window, screenshots, "canvas-fit.png");
            var originalPositions = items.Items.Cast<Favorite>().Select(f => (Favorite: f, Position: new Point(f.X, f.Y))).ToArray();
            for (var i = 0; i < originalPositions.Length; i++) window.MoveCanvasFavorite(originalPositions[i].Favorite, new Point(60, i * 900));
            window.FitCanvasView(); Pump();
            var toolbar = (Border)window.FindName("CanvasTools");
            var toolbarTop = toolbar.TranslatePoint(new Point(), scroll).Y;
            Check(Visuals<CanvasCard>(items).All(c => c.TransformToAncestor(scroll).TransformBounds(new Rect(c.RenderSize)).Bottom < toolbarTop - 4),
                "Fit canvas leaves room for the floating toolbar in a tall layout");
            foreach (var item in originalPositions) window.MoveCanvasFavorite(item.Favorite, item.Position);
            window.ResetCanvasView(); Pump();
            Check(window.CanvasZoom == 1 && scroll.HorizontalOffset == 0 && scroll.VerticalOffset == 0, "Reset restores 100 percent and the canvas origin");
            Check(File.ReadAllText(store.FilePath) == initialFile, "Zoom, fit and panning do not write collection data or transform stored coordinates");

            window.SetCanvasZoom(0.75); scroll.ScrollToHorizontalOffset(180); scroll.ScrollToVerticalOffset(100); window.UpdateLayout(); Pump();
            var source = Directory.CreateDirectory(Path.Combine(folder, "scaled-drop")).FullName;
            var release = new Point(240, 150);
            var logicalRelease = scroll.TranslatePoint(release, items);
            var operation = window.DropFoldersAsync([source], scroll.TranslatePoint(release, window));
            PumpUntil(() => operation.IsCompleted); operation.GetAwaiter().GetResult(); window.UpdateLayout(); Pump();
            var dropped = items.Items.Cast<Favorite>().Single(f => f.Path == source);
            var droppedCard = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == dropped.Id);
            Check(Math.Abs(dropped.X - (logicalRelease.X - 123)) < 0.01 && Math.Abs(dropped.Y - (logicalRelease.Y - 78)) < 0.01 &&
                (droppedCard.TranslatePoint(new Point(123, 78), scroll) - release).Length < 2,
                "Dropping on a zoomed and scrolled canvas still centers the card at the release point");
            Click(window, "CompactButton");
            Check(items.LayoutTransform.Value.IsIdentity && ((Border)window.FindName("CanvasTools")).Visibility == Visibility.Collapsed &&
                !window.HandleCanvasWheel(-120, ModifierKeys.Shift, anchor), "List mode remains unscaled and does not intercept canvas navigation");
            Click(window, "CanvasButton");
            Check(window.CanvasZoom == 0.75 && items.LayoutTransform.Value.M11 == 0.75, "Switching back to canvas restores this window's zoom");
        }
        finally { window.Close(); }
    }

    private static void CheckCanvasPanning(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "canvas-pan");
        var data = new Library { View = ShelfView.Canvas };
        data.AddFavorite(Path.Combine(folder, "one"), "开发项目", "", null, (60, 70));
        data.AddFavorite(Path.Combine(folder, "two"), "参考资料", "", null, (380, 160));
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var extent = (Border)window.FindName("CanvasExtent");
            var viewport = (Grid)window.FindName("CanvasViewport");
            CanvasCard Card() => Visuals<CanvasCard>(items).First();
            var start = new Point(100, 100);
            Point Offsets() => new(scroll.HorizontalOffset, scroll.VerticalOffset);
            void Layout() { window.UpdateLayout(); Pump(); }
            bool Begin(MouseButton button, DependencyObject? source = null) => window.BeginCanvasPan(button, start, source ?? extent);
            var originalFile = File.ReadAllText(store.FilePath);
            var coordinates = items.Items.Cast<Favorite>().Select(f => (f.Id, f.X, f.Y)).ToArray();
            Check(scroll.HorizontalOffset > 0 && scroll.HorizontalOffset < scroll.ScrollableWidth &&
                scroll.VerticalOffset > 0 && scroll.VerticalOffset < scroll.ScrollableHeight,
                "Expanded canvas starts with finite panning room on all four sides");
            var contentCenter = new Point((60 + 380 + 246) / 2d, (70 + 160 + 156) / 2d);
            var screenCenter = new Point(scroll.ViewportWidth / 2, (scroll.ViewportHeight - 80) / 2);
            Check((items.TranslatePoint(contentCenter, scroll) - screenCenter).Length < 1,
                "Expanded canvas initially centers the content without changing saved positions");
            Snapshot(window, screenshots, "canvas-expanded-range.png");

            var firstPosition = Card().TranslatePoint(new Point(), scroll);
            typeof(MainWindow).GetMethod("ResizeCanvas", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
            Layout();
            Check((Card().TranslatePoint(new Point(), scroll) - firstPosition).Length < 0.1,
                "First extent refresh in expanded mode keeps all cards stationary");
            window.Width += 70; window.Height += 40; Layout();
            Check((Card().TranslatePoint(new Point(), scroll) - firstPosition).Length < 0.1,
                "Resizing the expanded viewport keeps its model origin stationary");

            Check(!Begin(MouseButton.Left, Card()) && !Begin(MouseButton.Middle, Card()) &&
                !Begin(MouseButton.Left, Visuals<Button>(Card()).First()) &&
                !Begin(MouseButton.Middle, Visuals<ScrollBar>(scroll).First()) &&
                !window.BeginCanvasPan(MouseButton.Left, new Point(-1, 10), extent) && !Begin(MouseButton.Right),
                "Viewport panning leaves cards, buttons, scrollbars and other mouse buttons alone");
            var before = Offsets();
            Check(Begin(MouseButton.Left) && viewport.IsMouseCaptured && ReferenceEquals(viewport.Cursor, AppCursors.Grabbing),
                "Default left-button blank drag captures the viewport and shows the panning cursor");
            window.UpdateCanvasPan(start - new Vector(75, 40), true); Layout();
            Check((Offsets() - before - new Vector(75, 40)).Length < 1 &&
                (Card().TranslatePoint(new Point(), scroll) - firstPosition + new Vector(75, 40)).Length < 1.5,
                "Blank drag moves only the viewport by the physical pointer distance");
            viewport.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Middle) { RoutedEvent = Mouse.PreviewMouseUpEvent });
            Check(window.IsCanvasPanning, "Releasing a different button does not end the active pan");
            viewport.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });
            Check(!window.IsCanvasPanning && !viewport.IsMouseCaptured && viewport.Cursor == null,
                "Releasing the initiating button restores capture and cursor state");

            Begin(MouseButton.Middle);
            window.UpdateCanvasPan(new Point(1000000, 1000000), true); Layout();
            Check(Offsets() == new Point(), "Dragging toward the upper-left edge stops at finite zero offsets");
            window.UpdateCanvasPan(new Point(-1000000, -1000000), true); Layout();
            Check(scroll.HorizontalOffset == scroll.ScrollableWidth && scroll.VerticalOffset == scroll.ScrollableHeight &&
                double.IsFinite(scroll.ExtentWidth) && double.IsFinite(scroll.ExtentHeight),
                "Dragging toward the opposite edge stops at finite canvas bounds");
            window.UpdateCanvasPan(start, false);
            Check(!window.IsCanvasPanning && !viewport.IsMouseCaptured, "Missed mouse-up is cleaned up when the initiating button is no longer pressed");
            window.ResetCanvasView(); Layout();
            Begin(MouseButton.Middle); Mouse.Capture(null);
            Check(!window.IsCanvasPanning && viewport.Cursor == null, "Losing capture ends viewport panning");
            Begin(MouseButton.Left);
            typeof(Window).GetMethod("OnDeactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);
            Check(!window.IsCanvasPanning && !viewport.IsMouseCaptured, "Window deactivation releases an active blank drag");
            Check(File.ReadAllText(store.FilePath) == originalFile &&
                items.Items.Cast<Favorite>().Select(f => (f.Id, f.X, f.Y)).SequenceEqual(coordinates),
                "Viewport dragging, resizing and reset neither write data nor change card coordinates");

            var anchor = new Point(300, 190);
            var modelAnchor = scroll.TranslatePoint(anchor, items);
            window.SetCanvasZoom(1.5, anchor); Layout();
            Check((items.TranslatePoint(modelAnchor, scroll) - anchor).Length < 1,
                "Zoom includes expanded padding when preserving its pointer anchor");
            before = Offsets(); Begin(MouseButton.Middle);
            window.UpdateCanvasPan(start - new Vector(44, 28), true); Layout(); window.FinishCanvasPan();
            Check((Offsets() - before - new Vector(44, 28)).Length < 1,
                "Panning speed stays in screen pixels after zooming");
            var first = Card(); var model = (Favorite)first.Tag;
            var modelBefore = new Point(model.X, model.Y); var screenBefore = first.TranslatePoint(new Point(), scroll);
            window.MoveCanvasFavorite(model, modelBefore + new Vector(20, 15)); Layout();
            Check((first.TranslatePoint(new Point(), scroll) - screenBefore - new Vector(30, 22.5)).Length < 1,
                "Card dragging in expanded mode still moves only that card at the current scale");
            window.MoveCanvasFavorite(model, modelBefore); Layout();
            window.FitCanvasView(); Layout();
            Check(Visuals<CanvasCard>(items).All(c =>
            {
                var bounds = c.TransformToAncestor(scroll).TransformBounds(new Rect(c.RenderSize));
                return bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= scroll.ViewportWidth && bounds.Bottom < scroll.ViewportHeight - 60;
            }), "Fit centers expanded content and leaves its toolbar clear");
            window.SetCanvasZoom(0.1); Layout();
            Check(scroll.ScrollableWidth > 0 && scroll.ScrollableHeight > 0,
                "Expanded canvas retains bounded scrolling even at minimum zoom");
            window.ResetCanvasView(); Layout();
            Check(window.CanvasZoom == 1 && (items.TranslatePoint(contentCenter, scroll) - new Point(scroll.ViewportWidth / 2, (scroll.ViewportHeight - 80) / 2)).Length < 1,
                "Expanded reset restores 100 percent and the initial centered view");

            foreach (var mode in Enum.GetValues<CanvasPanButtons>())
            {
                var preferences = store.Load().Library.Preferences;
                preferences.PanButtons = mode; window.ApplyPreferences(preferences); Layout();
                foreach (var button in new[] { MouseButton.Left, MouseButton.Middle })
                {
                    var expected = mode == CanvasPanButtons.LeftOrMiddle || mode == CanvasPanButtons.Left && button == MouseButton.Left || mode == CanvasPanButtons.Middle && button == MouseButton.Middle;
                    Check(Begin(button) == expected, $"Pan setting {mode} handles {button} as configured");
                    window.FinishCanvasPan();
                }
            }

            var settings = new SettingsDialog(window, store.Load().Library.Preferences);
            settings.Show(); settings.UpdateLayout(); Pump();
            var pan = Visuals<ComboBox>(settings).Single(c => c.Name == "CanvasPanButtonsBox");
            var range = Visuals<ComboBox>(settings).Single(c => c.Name == "CanvasRangeBox");
            Check(pan.Items.Count == 4 && range.Items.Count == 2, "Settings exposes all mouse-button and range choices");
            pan.SelectedItem = pan.Items.Cast<ComboBoxItem>().Single(i => (CanvasPanButtons)i.Tag == CanvasPanButtons.Middle);
            range.SelectedIndex = 1;
            settings.UpdateLayout(); Pump();
            Snapshot(settings, screenshots, "settings-canvas-navigation.png");
            Visuals<Button>(settings).Single(b => b.Name == "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ApplyPreferences(settings.Preferences); Layout();
            Check(store.Load().Library.Preferences is { PanButtons: CanvasPanButtons.Middle, CanvasRange: CanvasRangeMode.Content } &&
                extent.Padding == new Thickness() && Offsets() == new Point(),
                "Saving navigation settings restores the original content range immediately");
            Check(items.Items.Cast<Favorite>().Select(f => (f.Id, f.X, f.Y)).SequenceEqual(coordinates),
                "Switching canvas range leaves every stored card coordinate unchanged");
            Begin(MouseButton.Middle); Click(window, "CompactButton");
            Check(!window.IsCanvasPanning && !viewport.IsMouseCaptured && !Begin(MouseButton.Middle) && items.LayoutTransform.Value.IsIdentity,
                "Switching to a list ends panning and restores ordinary list layout");
            Click(window, "CanvasButton");
            var expanded = store.Load().Library.Preferences; expanded.CanvasRange = CanvasRangeMode.Expanded;
            window.ApplyPreferences(expanded); Layout();
            Begin(MouseButton.Middle); window.SetCanvasZoom(0.75); Layout();
            Check(!window.IsCanvasPanning, "Zooming clears an active viewport drag");
            Begin(MouseButton.Middle);
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(!window.IsCanvasPanning && !viewport.IsMouseCaptured, "Escape cancels a blank viewport drag");
            var source = Directory.CreateDirectory(Path.Combine(folder, "dropped")).FullName;
            var release = new Point(400, 250);
            var logicalRelease = scroll.TranslatePoint(release, items);
            var drop = window.DropFoldersAsync([source], scroll.TranslatePoint(release, window));
            PumpUntil(() => drop.IsCompleted); drop.GetAwaiter().GetResult(); Layout();
            var droppedCard = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Path == source);
            Check((droppedCard.TranslatePoint(new Point(123, 78), scroll) - release).Length < 1 &&
                Math.Abs(((Favorite)droppedCard.Tag).X - (logicalRelease.X - 123)) < 0.01,
                "Drop after expanded panning and zooming remains centered at its release point");
            Snapshot(window, screenshots, "canvas-expanded-drop.png");
        }
        finally { window.Close(); }

        window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var extent = (Border)window.FindName("CanvasExtent");
            Check(store.Load().Library.Preferences is { PanButtons: CanvasPanButtons.Middle, CanvasRange: CanvasRangeMode.Expanded } &&
                !window.BeginCanvasPan(MouseButton.Left, new Point(100, 100), extent) &&
                window.BeginCanvasPan(MouseButton.Middle, new Point(100, 100), extent),
                "Restart restores both navigation choices and their behavior");
            window.FinishCanvasPan();
            ((TextBox)window.FindName("SearchBox")).Text = "no matching favorite";
            PumpUntil(() => ((Border)window.FindName("EmptyPanel")).Visibility == Visibility.Visible);
            var empty = (Border)window.FindName("EmptyPanel");
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            Check(empty.ActualWidth <= scroll.ViewportWidth + 1 && empty.ActualHeight <= scroll.ViewportHeight + 1,
                "The empty-state overlay leaves canvas scrollbars uncovered");
            Check(window.BeginCanvasPan(MouseButton.Middle, new Point(100, 100), empty),
                "Empty and search-result overlays still allow blank viewport panning");
            window.FinishCanvasPan();
            Snapshot(window, screenshots, "canvas-expanded-empty.png");
        }
        finally { window.Close(); }
    }

    private static void CheckCanvasEdgeDrag(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "canvas-edge-drag");
        var data = new Library { View = ShelfView.Canvas };
        var moving = data.AddFavorite(Path.Combine(folder, "moving"), "边缘卡片", "", null, (1700, 1300));
        var stationary = data.AddFavorite(Path.Combine(folder, "stationary"), "保持位置", "", null, (900, 700));
        data.AddFavorite(Path.Combine(folder, "extent"), "范围参照", "", null, (4200, 3200));
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var search = (TextBox)window.FindName("SearchBox");
            void Layout() { window.UpdateLayout(); Pump(); }
            Point Offsets() => new(scroll.HorizontalOffset, scroll.VerticalOffset);
            void PlaceCard(CanvasCard card, Point desired)
            {
                var current = card.TranslatePoint(new Point(), scroll);
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + current.X - desired.X);
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + current.Y - desired.Y);
                Layout();
            }
            foreach (var range in Enum.GetValues<CanvasRangeMode>())
            {
                var preferences = store.Load().Library.Preferences; preferences.CanvasRange = range;
                window.ApplyPreferences(preferences); Layout();
                var card = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == moving.Id);
                var otherCard = Visuals<CanvasCard>(items).Single(c => ((Favorite)c.Tag).Id == stationary.Id);
                var model = (Favorite)card.Tag;
                var saved = File.ReadAllText(store.FilePath);
                foreach (var zoom in new[] { 1d, 0.75, 1.5 })
                {
                    window.SetCanvasZoom(zoom); Layout();
                    foreach (var edge in new[] { "left", "right", "top", "bottom" })
                    {
                        search.Focus(); Layout();
                        var desired = edge switch
                        {
                            "left" => new Point(-123 * zoom, 100),
                            "right" => new Point(scroll.ViewportWidth - 123 * zoom, 100),
                            "top" => new Point(150, -78 * zoom),
                            _ => new Point(150, scroll.ViewportHeight - 78 * zoom)
                        };
                        PlaceCard(card, desired);
                        var offset = Offsets();
                        var cardBefore = card.TranslatePoint(new Point(), scroll);
                        var stationaryBefore = otherCard.TranslatePoint(new Point(), scroll);
                        var grab = edge switch
                        {
                            "left" => new Point(185, 65),
                            "right" => new Point(60, 65),
                            "top" => new Point(60, 115),
                            _ => new Point(60, 35)
                        };
                        var pointer = card.TranslatePoint(grab, scroll);
                        Check(pointer.X >= 0 && pointer.Y >= 0 && pointer.X < scroll.ViewportWidth && pointer.Y < scroll.ViewportHeight,
                            $"{range} {zoom:P0} {edge}: press starts on the visible half of an edge card");
                        if (range == CanvasRangeMode.Expanded && zoom == 1 && edge == "right") Snapshot(window, screenshots, "canvas-edge-before.png");
                        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                        card.Focus(); Layout();
                        Console.WriteLine($"EDGE {range} zoom={zoom} {edge}: focus scroll {offset}->{Offsets()}, card {cardBefore}->{card.TranslatePoint(new Point(), scroll)}");
                        Check((Offsets() - offset).Length < 0.1 && (card.TranslatePoint(new Point(), scroll) - cardBefore).Length < 1.5 && card.IsKeyboardFocused,
                            $"{range} {zoom:P0} {edge}: mouse focus selects the card without moving the viewport");

                        var delta = new Vector(edge == "right" ? -30 : 25, edge == "bottom" ? -25 : 20);
                        var logicalPointer = scroll.TranslatePoint(pointer + delta, items);
                        window.MoveCanvasFavorite(model, new Point(logicalPointer.X - grab.X, logicalPointer.Y - grab.Y)); Layout();
                        Check((Offsets() - offset).Length < 0.1 && (card.TranslatePoint(grab, scroll) - pointer - delta).Length < 1.5 &&
                            (otherCard.TranslatePoint(new Point(), scroll) - stationaryBefore).Length < 1.5,
                            $"{range} {zoom:P0} {edge}: first drag follows the pointer and leaves the viewport and other cards fixed");
                        if (range == CanvasRangeMode.Expanded && zoom == 1 && edge == "right") Snapshot(window, screenshots, "canvas-edge-after.png");
                        if (range == CanvasRangeMode.Expanded && zoom == 1 && edge is "right" or "bottom")
                        {
                            var surface = (FrameworkElement)window.Content;
                            var outside = edge == "right" ? new Point(scroll.ActualWidth + 4, card.TranslatePoint(new Point(60, 60), scroll).Y) :
                                new Point(card.TranslatePoint(new Point(60, 60), scroll).X, scroll.ActualHeight + 4);
                            var sample = scroll.TranslatePoint(outside, surface);
                            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(surface);
                            var pixel = new byte[4];
                            bitmap.CopyPixels(new Int32Rect((int)sample.X, (int)sample.Y, 1, 1), pixel, 4, 0);
                            Check(pixel[0] == 255 && pixel[1] == 255 && pixel[2] == 255 && pixel[3] == 255,
                                $"Dragging at the {edge} edge cannot paint a card beyond the canvas viewport");
                        }
                        card.ReleasePress();
                        window.MoveCanvasFavorite(model, new Point(moving.X, moving.Y)); Layout();
                    }
                    Check(File.ReadAllText(store.FilePath) == saved, $"{range} {zoom:P0}: focusing and laying out edge cards does not save or rearrange the collection");
                }

                // Keyboard focus still needs to reveal a card after deliberate panning.
                search.Focus(); Layout();
                PlaceCard(card, new Point(scroll.ViewportWidth - 70, 100));
                var keyboardBefore = Offsets();
                card.Focus(); Layout();
                var keyboardBounds = card.TransformToAncestor(scroll).TransformBounds(new Rect(card.RenderSize));
                Check((Offsets() - keyboardBefore).Length > 1 && keyboardBounds.Left >= -1 && keyboardBounds.Right <= scroll.ViewportWidth + 1,
                    $"{range}: keyboard focus still reveals a clipped canvas card");
            }
        }
        finally { window.Close(); }
    }

    private static void CheckScrollbarsAndHelp(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "scrollbars-help");
        var data = new Library { View = ShelfView.Canvas };
        data.AddFavorite(Path.Combine(folder, "one"), "开发项目", "", null, (60, 70));
        data.AddFavorite(Path.Combine(folder, "two"), "参考资料", "", null, (1100, 900));
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var savedBefore = File.ReadAllText(store.FilePath);
            var scroll = (ScrollViewer)window.FindName("ItemsScroll");
            var vertical = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var horizontal = (ScrollBar)scroll.Template.FindName("PART_HorizontalScrollBar", scroll);
            var corner = (Border)scroll.Template.FindName("ScrollCorner", scroll);
            var size = (double)window.FindResource("ScrollBarSize");
            void Layout() { window.UpdateLayout(); Pump(); }
            Check(vertical.IsVisible && horizontal.IsVisible && vertical.ActualWidth == size && horizontal.ActualHeight == size,
                "Both canvas scrollbars use the shared slim dimensions");
            Check(ReferenceEquals(vertical.Style, horizontal.Style) && !Visuals<RepeatButton>(vertical).Any(b => b.Name.Contains("Line")),
                "Horizontal and vertical bars share an arrow-free template");
            Check(corner.Background is SolidColorBrush brush && brush.Color.A == 0 && !corner.IsHitTestVisible &&
                corner.ActualWidth == size && corner.ActualHeight == size,
                "Scrollbar intersection is transparent and cannot intercept input");
            var verticalTrack = (Track)vertical.Template.FindName("PART_Track", vertical);
            var horizontalTrack = (Track)horizontal.Template.FindName("PART_Track", horizontal);
            Check(verticalTrack.IsDirectionReversed && !horizontalTrack.IsDirectionReversed &&
                verticalTrack.Thumb.ActualHeight >= 24 && horizontalTrack.Thumb.ActualWidth >= 24,
                "Both scrollbar thumbs retain a usable minimum size and the correct direction");
            var grip = (Border)verticalTrack.Thumb.Template.FindName("Grip", verticalTrack.Thumb);
            Check(grip.CornerRadius.TopLeft == 3 && ReferenceEquals(grip.Background, window.FindResource("ScrollThumb")) &&
                verticalTrack.Thumb.Template.Triggers.OfType<Trigger>().Any(t => t.Property == Thumb.IsDraggingProperty),
                "Scrollbar thumbs use rounded shared colors with dragging feedback");

            scroll.ScrollToHorizontalOffset(120); scroll.ScrollToVerticalOffset(90); Layout();
            Check(Math.Abs(vertical.Value - 90) < 0.1 && Math.Abs(horizontal.Value - 120) < 0.1 &&
                Math.Abs(verticalTrack.Maximum - scroll.ScrollableHeight) < 0.1 && Math.Abs(horizontalTrack.ViewportSize - scroll.ViewportWidth) < 0.1,
                "Restyled tracks stay synchronized with viewport offsets, extents and size");
            verticalTrack.Thumb.RaiseEvent(new DragDeltaEventArgs(0, 16) { RoutedEvent = Thumb.DragDeltaEvent }); Layout();
            Check(scroll.VerticalOffset > 90 && scroll.HorizontalOffset == 120,
                "Dragging the vertical thumb scrolls content down without shifting horizontally");
            var beforeHorizontalDrag = scroll.HorizontalOffset;
            var afterVerticalDrag = scroll.VerticalOffset;
            horizontalTrack.Thumb.RaiseEvent(new DragDeltaEventArgs(16, 0) { RoutedEvent = Thumb.DragDeltaEvent }); Layout();
            Check(scroll.HorizontalOffset > beforeHorizontalDrag && scroll.VerticalOffset == afterVerticalDrag,
                "Dragging the horizontal thumb scrolls content right without shifting vertically");
            var beforePage = scroll.HorizontalOffset;
            ScrollBar.PageRightCommand.Execute(null, horizontal); Layout();
            Check(scroll.HorizontalOffset > beforePage, "Clicking a scrollbar track retains page scrolling");
            beforePage = scroll.VerticalOffset;
            ScrollBar.PageDownCommand.Execute(null, vertical); Layout();
            Check(scroll.VerticalOffset > beforePage, "Vertical track paging also reaches the scroll viewer");
            scroll.ScrollToVerticalOffset(90); Layout();
            scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.MouseWheelEvent }); Layout();
            Check(scroll.VerticalOffset > 90, "Restyled scroll viewer retains ordinary mouse-wheel navigation");
            window.FitCanvasView(); Layout();
            Snapshot(window, screenshots, "scrollbars-and-help.png");
            SnapshotElement(scroll, screenshots, "canvas-scrollbars.png");

            var help = (Button)window.FindName("HelpButton");
            var backup = (Button)window.FindName("DataButton");
            var settingsButton = (Button)window.FindName("SettingsButton");
            Check(help.IsVisible && help.Content as string == "使用帮助" &&
                backup.TranslatePoint(new Point(), window).Y < help.TranslatePoint(new Point(), window).Y &&
                help.TranslatePoint(new Point(), window).Y < settingsButton.TranslatePoint(new Point(), window).Y,
                "Help is a visible sidebar entry between backup and settings");
            backup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout();
            var menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                .SelectMany(s => Visuals<ContextMenu>(s.RootVisual)).Single(m => m.IsOpen && m.PlacementTarget == backup);
            Check(menu.Items.OfType<MenuItem>().Count() == 4 &&
                !menu.Items.OfType<MenuItem>().Any(m => (m.Header as string)?.Contains("帮助") == true),
                "Backup menu keeps its four data actions and no longer nests help");
            menu.IsOpen = false; Layout();

            var settings = new SettingsDialog(window, data.Preferences) { SizeToContent = SizeToContent.Manual, Height = 350 };
            try
            {
                settings.Show(); settings.UpdateLayout(); Pump();
                var settingsScroll = Visuals<ScrollViewer>(settings).First();
                Check(ReferenceEquals(settingsScroll.Template, scroll.Template) && settingsScroll.ScrollableHeight > 0,
                    "Small settings windows reuse the scroll style and allow overflowing controls to scroll");
                settingsScroll.ScrollToEnd(); settings.UpdateLayout(); Pump();
                var save = Visuals<Button>(settings).Single(b => b.Name == "SaveSettingsButton");
                Check(settingsScroll.VerticalOffset > 0 && save.TranslatePoint(new Point(0, save.ActualHeight), settingsScroll).Y <= settingsScroll.ViewportHeight + 1,
                    "Scrolling a short settings window brings its save button into view");
                Snapshot(settings, screenshots, "settings-scrollbar.png");
            }
            finally { settings.Close(); }
            Check(File.ReadAllText(store.FilePath) == savedBefore, "Scrollbar navigation and opening the data menu leave collection data untouched");

            using var cursorStream = Application.GetResourceStream(new Uri("/FolderShelf;component/Assets/Grab.cur", UriKind.Relative)).Stream;
            using var reader = new BinaryReader(cursorStream);
            Check(reader.ReadUInt16() == 0 && reader.ReadUInt16() == 2 && reader.ReadUInt16() == 3,
                "Grabbing cursor is a packaged CUR resource with three DPI sizes");
            var cursorFrames = new List<(int Size, uint Length, uint Offset)>();
            foreach (var expectedSize in new[] { 32, 48, 64 })
            {
                var width = reader.ReadByte(); var height = reader.ReadByte();
                reader.ReadUInt16();
                var hotspotX = reader.ReadUInt16(); var hotspotY = reader.ReadUInt16();
                var length = reader.ReadUInt32(); var offset = reader.ReadUInt32();
                Check(width == expectedSize && height == expectedSize && hotspotX == width / 2 && hotspotY == height / 2 && offset + length <= cursorStream.Length,
                    $"Grabbing cursor includes a valid {expectedSize}px frame and centered hotspot");
                cursorFrames.Add((width, length, offset));
            }
            foreach (var frame in cursorFrames)
            {
                cursorStream.Position = frame.Offset;
                using var frameStream = new MemoryStream(reader.ReadBytes((int)frame.Length));
                var bitmap = BitmapFrame.Create(frameStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(bitmap.PixelWidth == frame.Size && bitmap.PixelHeight == frame.Size,
                    $"Grabbing cursor {frame.Size}px artwork decodes successfully");
                if (screenshots != null)
                {
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(bitmap);
                    using var preview = File.Create(Path.Combine(screenshots, $"grabbing-cursor-{frame.Size}.png")); encoder.Save(preview);
                }
            }
            Click(window, "CompactButton");
            Check(horizontal.Visibility == Visibility.Collapsed && scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled,
                "Compact lists still disable horizontal scrolling with the shared template");
        }
        finally { window.Close(); }
    }

    private static void CheckSharedControls(string tempRoot, string? screenshots)
    {
        var folder = Path.Combine(tempRoot, "shared-controls");
        var source = Directory.CreateDirectory(Path.Combine(folder, "favorite")).FullName;
        var data = new Library { View = ShelfView.List };
        var favorite = data.AddFavorite(source, "测试收藏", "", null);
        var store = new LibraryStore(Path.Combine(folder, "library.json")); store.Save(data);
        var window = new MainWindow(folder);
        try
        {
            window.Show(); window.UpdateLayout(); Pump();
            var items = (ItemsControl)window.FindName("FavoriteItems");
            var row = Visuals<Border>(items).Single(b => b.Tag is Favorite);
            row.Focus(); window.UpdateLayout(); Pump();
            var selected = row.Background;
            var surfaceStyle = row.Style.BasedOn;
            Check(ReferenceEquals(selected, window.FindResource("ItemSelected")), "Compact row selection uses the shared selected brush");
            Click(window, "ExpandedButton");
            row = Visuals<Border>(items).Single(b => b.Tag is Favorite); row.Focus(); window.UpdateLayout(); Pump();
            Check(ReferenceEquals(row.Background, selected) && ReferenceEquals(row.Style.BasedOn, surfaceStyle), "Expanded and compact rows reuse the same state style and brush instances");
            Click(window, "CanvasButton");
            var card = Visuals<CanvasCard>(items).Single(); card.Focus(); window.UpdateLayout(); Pump();
            Check(ReferenceEquals(card.Background, selected) && ReferenceEquals(card.Style.BasedOn, surfaceStyle), "Canvas selection and hover inherit exactly the same shared style as lists");

            var settings = new SettingsDialog(window, data.Preferences);
            settings.Show(); settings.UpdateLayout(); Pump();
            var combo = Visuals<ComboBox>(settings).First();
            Check(combo.Template.FindName("PART_DropDownToggle", combo) is ToggleButton && combo.Background == Brushes.White,
                "Settings dropdown uses the white rounded application template");
            combo.IsDropDownOpen = true; settings.UpdateLayout(); Pump();
            var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
            Check(popup.IsOpen && popup.Child is Border popupBorder && popupBorder.CornerRadius.TopLeft == 6 && popupBorder.ActualWidth >= combo.ActualWidth,
                "Dropdown popup is rounded and at least as wide as the control");
            Snapshot(settings, screenshots, "settings-restyled.png");
            SnapshotElement((FrameworkElement)popup.Child, screenshots, "dropdown-options.png");
            combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(settings)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
            Check(!combo.IsDropDownOpen, "Dropdown still supports Escape keyboard dismissal");
            settings.UpdateLayout(); Pump();
            combo.SelectedIndex = 0; combo.Focus(); settings.UpdateLayout(); Pump();
            combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(settings)!, Environment.TickCount, Key.Down) { RoutedEvent = Keyboard.KeyDownEvent });
            Check(combo.SelectedIndex == 1, "Restyled dropdown retains keyboard selection");
            settings.Close();

            string? shortcutDetail = null;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                var confirm = Application.Current.Windows.OfType<ConfirmationDialog>().Single();
                confirm.UpdateLayout(); Pump();
                shortcutDetail = Visuals<TextBlock>(confirm).Single(t => t.Name == "ConfirmationDetail").Text;
                Check(Keyboard.FocusedElement is Button { Name: "CancelConfirmationButton" }, "Removal confirmation initially focuses cancel");
                Snapshot(confirm, screenshots, "removal-confirmation.png");
                Visuals<Button>(confirm).Single(b => b.Name == "CancelConfirmationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Check(!window.RemoveFavorite(favorite) && store.Load().Library.Favorites.Count == 1, "Cancelling shortcut removal preserves the favorite");

            var editor = new EditDialog(window, data, favorite, null);
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                editor.UpdateLayout();
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var confirm = Application.Current.Windows.OfType<ConfirmationDialog>().Single();
                    confirm.UpdateLayout(); Pump();
                    var detail = Visuals<TextBlock>(confirm).Single(t => t.Name == "ConfirmationDetail").Text;
                    Check(confirm.Title == "移除收藏" && detail == shortcutDetail, "Editor button and Delete route share the same removal confirmation copy and window type");
                    Visuals<Button>(confirm).Single(b => b.Name == "CancelConfirmationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                Visuals<Button>(editor).Single(b => b.Content as string == "移除收藏").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.Close();
            }));
            editor.ShowDialog();
            Check(!editor.DeleteRequested && Directory.Exists(source), "Cancelling editor removal leaves record intent and disk data untouched");

            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                var confirm = Application.Current.Windows.OfType<ConfirmationDialog>().Single();
                Visuals<Button>(confirm).Single(b => b.Name == "ConfirmRemovalButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Check(window.RemoveFavorite(favorite) && store.Load().Library.Favorites.Count == 0 && Directory.Exists(source), "Confirming the shared dialog removes only the collection record");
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
        var surface = (FrameworkElement)window.Content;
        SnapshotElement(surface, output, fileName, dpi);
    }

    private static void SnapshotElement(FrameworkElement surface, string? output, string fileName, double dpi = 96)
    {
        if (output == null) return;
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * dpi / 96), (int)Math.Ceiling(surface.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, fileName));
        encoder.Save(stream);
    }

}
