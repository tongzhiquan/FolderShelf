using FolderShelf.Core;

var tempRoot = Path.Combine(Path.GetTempPath(), "FolderShelf-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
var passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
void Reject(Action action, string message)
{
    try { action(); } catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { return; }
    throw new Exception(message);
}
void Test(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine("PASS " + name);
}
Favorite Add(Library library, string name, Guid? group = null) => library.AddFavorite(Path.Combine(tempRoot, name), name, "note " + name, group);

try
{
    Test("Search includes nested groups and matches paths / notes without case sensitivity", () =>
    {
        var l = Library.Create();
        var root = l.Groups[0];
        var nested = l.AddGroup("nested", root.Id);
        Add(l, "Alpha", nested.Id); Add(l, "Beta");
        Check(l.Search(root.Id, "ALPHA").Count() == 1, "nested search");
        Check(l.Search(null, "note Beta").Count() == 1, "note search");
        Check(l.Search(root.Id, "Beta").Count() == 0, "scope");
    });
    Test("Duplicate paths are normalized, rejected, and drive roots stay absolute", () =>
    {
        var l = new Library(); Add(l, "Alpha");
        Reject(() => l.AddFavorite(Path.Combine(tempRoot, "ALPHA") + Path.DirectorySeparatorChar, "duplicate", "", null), "duplicate accepted");
        Reject(() => Library.NormalizePath("relative"), "relative path accepted");
        var root = Path.GetPathRoot(tempRoot)!;
        Check(Library.NormalizePath(root) == root, "root changed");
    });
    Test("Group moves reject ancestor cycles and reorder siblings", () =>
    {
        var l = new Library();
        var a = l.AddGroup("A"); var b = l.AddGroup("B", a.Id); var c = l.AddGroup("C");
        Check(!l.MoveGroup(a.Id, b.Id), "cycle allowed");
        Check(!l.MoveGroup(a.Id, Guid.NewGuid()), "missing parent allowed");
        l.ReorderGroup(c.Id, a.Id);
        Check(l.Groups[0].Id == c.Id, "group reorder failed");
        Check(l.MoveGroup(b.Id, null), "root move failed");
        l.Validate();
    });
    Test("Deleting a branch preserves all favorites under its parent", () =>
    {
        var l = new Library(); var parent = l.AddGroup("parent"); var child = l.AddGroup("child", parent.Id); var leaf = l.AddGroup("leaf", child.Id);
        var f = Add(l, "A", leaf.Id); l.SelectedGroupId = leaf.Id;
        l.RemoveGroup(child.Id);
        Check(l.Groups.Count == 1 && f.GroupId == parent.Id && l.SelectedGroupId == parent.Id, "favorite or selection lost");
        l.RemoveGroup(parent.Id);
        Check(l.Favorites.Count == 1 && f.GroupId == null, "root delete lost favorite");
    });
    Test("Favorite reorder and cross-group moves preserve identity and path", () =>
    {
        var l = Library.Create(); var a = Add(l, "A"); var b = Add(l, "B"); var c = Add(l, "C");
        l.MoveFavorite(c.Id, null, a.Id);
        Check(l.Favorites[0] == c, "reorder failed");
        l.MoveFavorite(b.Id, l.Groups[0].Id);
        Check(b.GroupId == l.Groups[0].Id && b.Path.EndsWith("B"), "move failed");
        l.MoveFavorite(a.Id, null, a.Id);
        Check(l.Favorites.Count == 3, "self reorder lost item");
    });
    Test("Round trip retains Unicode, view, canvas coordinates and group selection", () =>
    {
        var l = Library.Create(); var f = Add(l, "中文 空格", l.Groups[0].Id); f.X = 143.5; f.Y = 390;
        l.View = ShelfView.Canvas; l.SelectedGroupId = l.Groups[0].Id;
        var store = new LibraryStore(Path.Combine(tempRoot, "roundtrip.json")); store.Save(l);
        var copy = store.Load().Library;
        Check(copy.Favorites[0].Name == "中文 空格" && copy.Favorites[0].X == 143.5 && copy.Favorites[0].Y == 390 && copy.View == ShelfView.Canvas && copy.SelectedGroupId == l.SelectedGroupId, "roundtrip mismatch");
    });
    Test("Atomic save retains previous revision as backup", () =>
    {
        var l = new Library(); Add(l, "A"); var store = new LibraryStore(Path.Combine(tempRoot, "backup.json"));
        store.Save(l); Add(l, "B"); store.Save(l);
        Check(store.Read(store.FilePath).Favorites.Count == 2 && store.Read(store.FilePath + ".bak").Favorites.Count == 1, "backup invalid");
        Check(!Directory.EnumerateFiles(tempRoot, "*.tmp").Any(), "temporary file leaked");
    });
    Test("Corrupted primary recovers backup and preserves damaged bytes", () =>
    {
        var l = new Library(); Add(l, "A"); var store = new LibraryStore(Path.Combine(tempRoot, "recover.json"));
        store.Save(l); Add(l, "B"); store.Save(l); File.WriteAllText(store.FilePath, "{ damaged");
        var result = store.Load();
        Check(result.CanSave && result.Warning != null && result.Library.Favorites.Count == 1, "recovery failed");
        Check(Directory.GetFiles(tempRoot, "recover.json.damaged-*").Length == 1, "damaged file lost");
        store.Save(result.Library);
        Check(store.Read(store.FilePath + ".bak").Favorites.Count == 1, "recovered backup overwritten by corrupt data");
    });
    Test("Unrecoverable data disables saving and is left untouched", () =>
    {
        var store = new LibraryStore(Path.Combine(tempRoot, "broken.json"));
        File.WriteAllText(store.FilePath, "broken"); File.WriteAllText(store.FilePath + ".bak", "broken backup");
        var result = store.Load();
        Check(!result.CanSave && result.Warning != null && File.ReadAllText(store.FilePath) == "broken", "corrupt files overwritten");
    });
    Test("Missing primary still recovers existing backup", () =>
    {
        var store = new LibraryStore(Path.Combine(tempRoot, "missing.json")); var l = new Library(); Add(l, "A");
        store.Write(l, store.FilePath + ".bak");
        Check(store.Load().Library.Favorites.Count == 1 && File.Exists(store.FilePath), "orphan backup recovery failed");
    });
    Test("Import rejects cycles, orphan references, invalid coordinates and unsupported schemas", () =>
    {
        var l = Library.Create(); l.Groups[0].ParentId = l.Groups[0].Id; Reject(l.Validate, "cycle accepted");
        l = new Library(); var f = Add(l, "A", Guid.NewGuid()); Reject(l.Validate, "orphan favorite accepted");
        f.GroupId = null; f.X = double.NaN; Reject(l.Validate, "NaN accepted");
        f.X = -1; Reject(l.Validate, "negative coordinate accepted");
        f.X = 0; l.Version = 2; Reject(l.Validate, "future schema accepted");
    });
    Test("Invalid import cannot overwrite a valid saved library", () =>
    {
        var store = new LibraryStore(Path.Combine(tempRoot, "valid.json")); var l = new Library(); Add(l, "A"); store.Save(l);
        var original = File.ReadAllText(store.FilePath); l.Favorites.Add(l.Favorites[0]);
        Reject(() => store.Save(l), "invalid library saved");
        Check(File.ReadAllText(store.FilePath) == original, "valid library changed");
    });
    Test("Deep trees are rejected before UI recursion", () =>
    {
        var l = new Library(); Guid? parent = null;
        // Simulate an untrusted import, bypassing interactive creation safeguards.
        for (var i = 0; i < 34; i++) { var g = new FolderGroup { Name = "group " + i, ParentId = parent }; l.Groups.Add(g); parent = g.Id; }
        Reject(l.Validate, "excessive nesting accepted");
    });
    Test("Interactive group creation enforces depth before mutation", () =>
    {
        var l = new Library(); Guid? parent = null;
        for (var i = 0; i < 32; i++) parent = l.AddGroup("group " + i, parent).Id;
        Reject(() => l.AddGroup("too deep", parent), "deep group created");
        Check(l.Groups.Count == 32, "rejected group was inserted");
        var other = l.AddGroup("other");
        Check(!l.MoveGroup(other.Id, parent), "deep move accepted");
        l.Validate();
    });
    Test("New canvas positions avoid deleted slots, manual placements and other groups", () =>
    {
        var l = Library.Create(); var a = Add(l, "A"); var b = Add(l, "B", l.Groups[0].Id); var c = Add(l, "C");
        l.Favorites.Remove(a); var d = Add(l, "D");
        Check(d.X != b.X && d.X != c.X, "new favorite overlapped existing slot");
        var x = b.X; var y = b.Y; l.MoveFavorite(b.Id, null);
        Check(b.X == x && b.Y == y, "group move changed manual canvas position");
    });
    Test("Export and import preserve manual favorite and group order", () =>
    {
        var store = new LibraryStore(Path.Combine(tempRoot, "export.json")); var l = new Library();
        var a = l.AddGroup("A"); var b = l.AddGroup("B"); l.ReorderGroup(b.Id, a.Id);
        var f1 = Add(l, "A", a.Id); var f2 = Add(l, "B", b.Id); l.MoveFavorite(f2.Id, b.Id, f1.Id);
        store.Write(l, store.FilePath); var copy = store.Read(store.FilePath);
        Check(copy.Groups[0].Id == b.Id && copy.Favorites[0].Id == f2.Id, "order lost");
    });
    Test("Ungrouped filter includes only favorites with no group and searches within them", () =>
    {
        var l = Library.Create(); Add(l, "Grouped", l.Groups[0].Id); var ungrouped = Add(l, "Loose");
        Check(l.Search(Guid.Empty, "").Single() == ungrouped, "ungrouped scope includes grouped favorite");
        Check(!l.Search(Guid.Empty, "Grouped").Any() && l.Search(Guid.Empty, "LOOSE").Count() == 1, "ungrouped search escaped scope");
        l.MoveFavorite(ungrouped.Id, l.Groups[0].Id);
        Check(!l.Search(Guid.Empty, "").Any(), "moved favorite still ungrouped");
    });
    Test("Old card preferences migrate to list while preserving layout and favorites", () =>
    {
        var l = Library.Create(); var f = Add(l, "A"); f.X = 234; l.View = ShelfView.Cards;
        var store = new LibraryStore(Path.Combine(tempRoot, "migration.json"));
        store.Save(l); var copy = store.Load().Library;
        Check(copy.View == ShelfView.List && copy.CompactList && copy.Favorites[0].X == 234, "legacy view migration lost data");
    });
    Test("Ungrouped navigation and expanded density survive a save and restart", () =>
    {
        var l = Library.Create(); Add(l, "A"); l.SelectedGroupId = Guid.Empty; l.CompactList = false;
        var store = new LibraryStore(Path.Combine(tempRoot, "density.json")); store.Save(l); var copy = store.Load().Library;
        Check(copy.SelectedGroupId == Guid.Empty && !copy.CompactList && copy.Favorites[0].GroupId == null, "ungrouped or density preference lost");
    });
    Test("Explicit canvas placement takes priority over occupied global slots and preserves existing cards", () =>
    {
        var l = Library.Create(); var original = Add(l, "A", l.Groups[0].Id);
        var dropped = l.AddFavorite(Path.Combine(tempRoot, "B"), "B", "", null, (original.X, original.Y));
        Check(dropped.X == 0 && dropped.Y == 0 && original.X == 0 && original.Y == 0, "explicit position shifted to another slot");
        var precise = l.AddFavorite(Path.Combine(tempRoot, "C"), "C", "", null, (135.25, 240.75));
        Check(precise.X == 135.25 && precise.Y == 240.75, "fractional drop coordinates changed");
        var store = new LibraryStore(Path.Combine(tempRoot, "position.json")); store.Save(l);
        Check(store.Load().Library.Favorites.Single(f => f.Id == precise.Id).Y == 240.75, "drop position lost on save");
    });
    Test("Explicit positions reject invalid coordinates before adding a favorite", () =>
    {
        var l = new Library();
        foreach (var point in new[] { (double.NaN, 0d), (0d, double.PositiveInfinity), (-1d, 0d), (0d, 100001d) })
            Reject(() => l.AddFavorite(Path.Combine(tempRoot, "bad-position"), "bad", "", null, point), "invalid position accepted");
        Check(l.Favorites.Count == 0, "rejected positions changed the library");
    });
    Test("Preferences default safely for old files and persist without a schema change", () =>
    {
        var store = new LibraryStore(Path.Combine(tempRoot, "preferences.json"));
        File.WriteAllText(store.FilePath, "{\"Version\":1,\"Groups\":[],\"Favorites\":[]}");
        var l = store.Read(store.FilePath);
        Check(l.Preferences is { DropAlignment: CanvasDropAlignment.Center, PanButtons: CanvasPanButtons.LeftOrMiddle, CanvasRange: CanvasRangeMode.Expanded, ConfirmRemoval: true, AlwaysOnTop: false, PathCheckTimeoutSeconds: 5 }, "legacy file lacks safe preferences");
        l.Preferences = new() { DropAlignment = CanvasDropAlignment.TopLeft, PanButtons = CanvasPanButtons.Middle, CanvasRange = CanvasRangeMode.Content, ConfirmRemoval = false, AlwaysOnTop = true, PathCheckTimeoutSeconds = 10 };
        store.Save(l); var copy = store.Read(store.FilePath);
        Check(copy.Version == 1 && copy.Preferences is { DropAlignment: CanvasDropAlignment.TopLeft, PanButtons: CanvasPanButtons.Middle, CanvasRange: CanvasRangeMode.Content, ConfirmRemoval: false, AlwaysOnTop: true, PathCheckTimeoutSeconds: 10 }, "preferences lost on roundtrip");
        copy.Preferences.DropAlignment = (CanvasDropAlignment)999; copy.Preferences.PanButtons = (CanvasPanButtons)999;
        copy.Preferences.CanvasRange = (CanvasRangeMode)999; copy.Preferences.PathCheckTimeoutSeconds = -1; copy.Validate();
        Check(copy.Preferences is { DropAlignment: CanvasDropAlignment.Center, PanButtons: CanvasPanButtons.LeftOrMiddle, CanvasRange: CanvasRangeMode.Expanded, PathCheckTimeoutSeconds: 5 }, "invalid settings not repaired");
        File.WriteAllText(store.FilePath, "{\"Version\":1,\"Groups\":[],\"Favorites\":[],\"Preferences\":null}");
        Check(store.Read(store.FilePath).Preferences.ConfirmRemoval, "null preferences not restored");
    });
    Test("Path detection distinguishes accessible folders, missing paths and ordinary files", () =>
    {
        var file = Path.Combine(tempRoot, "ordinary.txt"); File.WriteAllText(file, "data");
        Check(PathHealthChecker.Probe(tempRoot).Health == PathHealth.Available, "existing folder marked missing");
        Check(PathHealthChecker.Probe(Path.Combine(tempRoot, "no-such-folder", "child")).Health == PathHealth.Missing, "missing folder not detected");
        Check(PathHealthChecker.Probe(file).Health == PathHealth.Missing, "ordinary file treated as a folder");
        var targets = new[] { new PathTarget(Guid.NewGuid(), "folder", tempRoot), new PathTarget(Guid.NewGuid(), "file", file) };
        var result = new PathHealthChecker().CheckAsync(targets, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        Check(result.Count == 2 && result[0].Target.Id == targets[0].Id && result[1].Health == PathHealth.Missing, "scan result order or IDs lost");
        Check(File.ReadAllText(file) == "data", "path scan modified file data");
    });
    Test("Path detection reports access errors as uncertain instead of missing", () =>
    {
        var checker = new PathHealthChecker(_ => throw new UnauthorizedAccessException("denied"));
        var result = checker.CheckAsync([new(Guid.NewGuid(), "restricted", tempRoot)], TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Check(result.Single().Health == PathHealth.Unavailable, "permission error treated as a missing directory");
    });
    Test("Slow path detection times out with bounded outstanding system probes", () =>
    {
        using var release = new ManualResetEventSlim(false);
        var active = 0; var maximum = 0; var finished = 0;
        var checker = new PathHealthChecker(_ =>
        {
            var count = Interlocked.Increment(ref active); int observed;
            do { observed = maximum; } while (count > observed && Interlocked.CompareExchange(ref maximum, count, observed) != observed);
            try { release.Wait(TimeSpan.FromSeconds(5)); return new(PathHealth.Available, "ok"); }
            finally { Interlocked.Decrement(ref active); Interlocked.Increment(ref finished); }
        });
        try
        {
            var targets = Enumerable.Range(0, 12).Select(i => new PathTarget(Guid.NewGuid(), "slow " + i, tempRoot)).ToArray();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = checker.CheckAsync(targets, TimeSpan.FromMilliseconds(100)).GetAwaiter().GetResult();
            Check(watch.Elapsed < TimeSpan.FromSeconds(3) && maximum <= 4, "slow scan blocked or exceeded concurrency limit");
            Check(result.Count(r => r.Health == PathHealth.TimedOut) == 4 && result.Count(r => r.Health == PathHealth.NotChecked) == 8, "slow probes marked missing or unbounded work launched");
        }
        finally { release.Set(); SpinWait.SpinUntil(() => Volatile.Read(ref finished) == 4, TimeSpan.FromSeconds(3)); }
    });
    Test("Path detection can be cancelled while a system probe is blocked", () =>
    {
        using var release = new ManualResetEventSlim(false); using var started = new ManualResetEventSlim(false); using var cancel = new CancellationTokenSource();
        var finished = false;
        var checker = new PathHealthChecker(_ => { started.Set(); try { release.Wait(TimeSpan.FromSeconds(5)); return new(PathHealth.Available, "ok"); } finally { Volatile.Write(ref finished, true); } });
        try
        {
            var task = checker.CheckAsync([new(Guid.NewGuid(), "slow", tempRoot)], TimeSpan.FromSeconds(5), cancellationToken: cancel.Token);
            Check(started.Wait(TimeSpan.FromSeconds(2)), "probe not started"); cancel.Cancel();
            try { task.GetAwaiter().GetResult(); throw new Exception("cancellation ignored"); } catch (OperationCanceledException) { }
        }
        finally { release.Set(); SpinWait.SpinUntil(() => Volatile.Read(ref finished), TimeSpan.FromSeconds(3)); }
    });
    Console.WriteLine($"{passed} tests passed.");
}
finally { Directory.Delete(tempRoot, true); }
