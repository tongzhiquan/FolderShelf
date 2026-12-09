using System.Text.Json;
using System.Text.Json.Serialization;

namespace FolderShelf.Core;

public enum ShelfView { Cards, List, Canvas }

public sealed class FolderGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "新分组";
}

public sealed class Favorite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? GroupId { get; set; }
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Note { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class Library
{
    public int Version { get; set; } = 1;
    public List<FolderGroup> Groups { get; set; } = [];
    public List<Favorite> Favorites { get; set; } = [];
    public ShelfView View { get; set; } = ShelfView.List;
    public bool CompactList { get; set; } = true;
    public UserPreferences Preferences { get; set; } = new();
    public Guid? SelectedGroupId { get; set; }
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 780;

    public static Library Create() => new() { Groups = [new() { Name = "常用目录" }] };

    public IEnumerable<Favorite> Search(Guid? groupId, string query)
    {
        var descendants = groupId is { } id ? Descendants(id) : null;
        query = query.Trim();
        return Favorites.Where(f => (groupId == Guid.Empty ? f.GroupId == null : descendants == null || f.GroupId is { } g && descendants.Contains(g)) &&
            (query.Length == 0 || f.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             f.Path.Contains(query, StringComparison.OrdinalIgnoreCase) || f.Note.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }

    public HashSet<Guid> Descendants(Guid id)
    {
        HashSet<Guid> result = [id];
        var pending = new Queue<Guid>();
        pending.Enqueue(id);
        while (pending.TryDequeue(out var parent))
            foreach (var child in Groups.Where(g => g.ParentId == parent))
                if (result.Add(child.Id)) pending.Enqueue(child.Id);
        return result;
    }

    public FolderGroup AddGroup(string name, Guid? parent = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("请输入分组名称。");
        ValidateGroupPlacement(parent);
        var group = new FolderGroup { Name = name, ParentId = parent };
        Groups.Add(group);
        return group;
    }

    public bool MoveGroup(Guid id, Guid? parent)
    {
        var group = Groups.SingleOrDefault(g => g.Id == id);
        if (group == null) return false;
        try { ValidateGroupPlacement(parent, id); }
        catch (ArgumentException) { return false; }
        group.ParentId = parent;
        Groups.Remove(group);
        Groups.Add(group);
        return true;
    }

    public void ReorderGroup(Guid id, Guid target)
    {
        var source = Groups.Single(g => g.Id == id);
        var destination = Groups.Single(g => g.Id == target);
        if (id == target || Descendants(id).Contains(target)) return;
        try { ValidateGroupPlacement(destination.ParentId, id); }
        catch (ArgumentException) { return; }
        source.ParentId = destination.ParentId;
        Groups.Remove(source);
        Groups.Insert(Groups.IndexOf(destination), source);
    }

    public void RemoveGroup(Guid id)
    {
        var removed = Descendants(id);
        var parent = Groups.Single(g => g.Id == id).ParentId;
        foreach (var favorite in Favorites.Where(f => f.GroupId is { } g && removed.Contains(g))) favorite.GroupId = parent;
        Groups.RemoveAll(g => removed.Contains(g.Id));
        if (SelectedGroupId is { } selected && removed.Contains(selected)) SelectedGroupId = parent;
    }

    public Favorite AddFavorite(string path, string name, string note, Guid? groupId, (double X, double Y)? position = null)
    {
        path = NormalizePath(path);
        if (Favorites.Any(f => string.Equals(NormalizePath(f.Path), path, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("这个目录已经收藏，可通过搜索找到它。");
        if (position is { } requested && (!double.IsFinite(requested.X) || !double.IsFinite(requested.Y) ||
            requested.X < 0 || requested.Y < 0 || requested.X > 100000 || requested.Y > 100000))
            throw new ArgumentException("画布坐标无效。", nameof(position));
        if (position == null)
        {
            var slot = 0;
            while (Favorites.Any(f => Math.Abs(f.X - slot % 3 * 264) < 246 && Math.Abs(f.Y - slot / 3 * 174) < 156)) slot++;
            position = (slot % 3 * 264, slot / 3 * 174);
        }
        var favorite = new Favorite { Path = path, Name = name.Trim(), Note = note.Trim(), GroupId = groupId,
            X = position.Value.X, Y = position.Value.Y };
        if (favorite.Name.Length == 0) favorite.Name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        if (favorite.Name.Length == 0) favorite.Name = path;
        Favorites.Add(favorite);
        return favorite;
    }

    public void MoveFavorite(Guid id, Guid? groupId, Guid? before = null)
    {
        if (groupId != null && !Groups.Any(g => g.Id == groupId)) throw new ArgumentException("目标分组不存在。");
        var favorite = Favorites.Single(f => f.Id == id);
        if (id == before) return;
        favorite.GroupId = groupId;
        Favorites.Remove(favorite);
        var index = before is { } b ? Favorites.FindIndex(f => f.Id == b) : -1;
        if (index < 0) Favorites.Add(favorite); else Favorites.Insert(index, favorite);
    }

    public static string NormalizePath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("请输入完整目录路径，例如 C:\\Projects。");
        return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    }

    private int Depth(Guid? id)
    {
        var depth = 0;
        while (id is { } current)
        {
            if (++depth > 32) throw new ArgumentException("分组最多支持 32 层。");
            id = Groups.Single(g => g.Id == current).ParentId;
        }
        return depth;
    }

    public void ValidateGroupPlacement(Guid? parent, Guid? movingGroup = null)
    {
        if (parent != null && !Groups.Any(g => g.Id == parent)) throw new ArgumentException("上级分组不存在。");
        var height = 1;
        if (movingGroup is { } id)
        {
            if (!Groups.Any(g => g.Id == id)) throw new ArgumentException("分组不存在。");
            var descendants = Descendants(id);
            if (parent is { } p && descendants.Contains(p)) throw new ArgumentException("不能把分组移入自身或子分组。");
            height = descendants.Max(child => Depth(child) - Depth(id)) + 1;
        }
        if (Depth(parent) + height > 32) throw new ArgumentException("分组最多支持 32 层。");
    }

    public void Validate()
    {
        if (Version != 1) throw new InvalidDataException("不支持此版本的收藏文件。");
        Preferences ??= new();
        Preferences.Validate();
        if (Groups == null || Favorites == null || Groups.Any(g => g == null) || Favorites.Any(f => f == null))
            throw new InvalidDataException("收藏文件内容不完整。");
        if (Groups.Count > 10000 || Favorites.Count > 100000) throw new InvalidDataException("收藏文件过大。");
        var ids = Groups.Select(g => g.Id).ToHashSet();
        if (ids.Count != Groups.Count || ids.Contains(Guid.Empty) || Favorites.Select(f => f.Id).Distinct().Count() != Favorites.Count || Favorites.Any(f => f.Id == Guid.Empty))
            throw new InvalidDataException("收藏文件包含重复或无效标识。");
        foreach (var group in Groups)
        {
            if (string.IsNullOrWhiteSpace(group.Name)) throw new InvalidDataException("分组名称为空。");
            HashSet<Guid> chain = [group.Id];
            var parent = group.ParentId;
            while (parent is { } p)
            {
                if (!ids.Contains(p) || !chain.Add(p) || chain.Count > 32) throw new InvalidDataException("分组层级无效、超过 32 层或存在循环。");
                parent = Groups.Single(g => g.Id == p).ParentId;
            }
        }
        foreach (var favorite in Favorites)
        {
            if (favorite.GroupId is { } g && !ids.Contains(g)) throw new InvalidDataException("收藏引用了不存在的分组。");
            if (string.IsNullOrWhiteSpace(favorite.Name) || favorite.Path == null || favorite.Note == null) throw new InvalidDataException("收藏内容不完整。");
            try { favorite.Path = NormalizePath(favorite.Path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { throw new InvalidDataException("收藏路径无效。", ex); }
            if (!double.IsFinite(favorite.X) || !double.IsFinite(favorite.Y) || favorite.X < 0 || favorite.Y < 0 || favorite.X > 100000 || favorite.Y > 100000)
                throw new InvalidDataException("画布坐标无效。");
        }
        if (Favorites.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Favorites.Count) throw new InvalidDataException("收藏文件包含重复目录。");
        // Keep the legacy enum value readable so existing backups migrate without data loss.
        if (!Enum.IsDefined(View) || View == ShelfView.Cards) View = ShelfView.List;
        if (SelectedGroupId is { } selected && selected != Guid.Empty && !ids.Contains(selected)) SelectedGroupId = null;
        if (!double.IsFinite(WindowWidth) || WindowWidth < 900 || WindowWidth > 10000) WindowWidth = 1180;
        if (!double.IsFinite(WindowHeight) || WindowHeight < 600 || WindowHeight > 10000) WindowHeight = 780;
    }
}

public sealed record LoadResult(Library Library, string? Warning = null, bool CanSave = true);

public sealed class LibraryStore(string filePath)
{
    public string FilePath { get; } = System.IO.Path.GetFullPath(filePath);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public Library Read(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 32 * 1024 * 1024) throw new InvalidDataException("收藏文件超过 32 MB 限制。");
        var library = JsonSerializer.Deserialize<Library>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("收藏文件为空。");
        library.Validate();
        return library;
    }

    public LoadResult Load()
    {
        if (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak")) return new(Library.Create());
        try { return new(Read(FilePath)); }
        catch (Exception ex) when (IsReadError(ex))
        {
            try
            {
                var backup = Read(FilePath + ".bak");
                // Preserve the unreadable primary before allowing another save to replace it.
                if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
                File.Copy(FilePath + ".bak", FilePath, true);
                return new(backup, "收藏文件读取失败，已从备份恢复；原文件已保留。");
            }
            catch (Exception backupEx) when (IsReadError(backupEx))
            {
                return new(Library.Create(), "收藏文件和备份均无法读取。为保护数据，已关闭自动保存。请检查数据目录，或导入有效备份恢复。", false);
            }
        }
    }

    public void Save(Library library) => Write(library, FilePath);

    public void Write(Library library, string path)
    {
        library.Validate();
        path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(library, Options));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static bool IsReadError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;
}
