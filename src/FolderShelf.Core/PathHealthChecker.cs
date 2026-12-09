namespace FolderShelf.Core;

public enum PathHealth { Available, Missing, Unavailable, TimedOut, NotChecked }
public sealed record PathTarget(Guid Id, string Name, string Path);
public sealed record PathProbe(PathHealth Health, string Detail);
public sealed record PathCheckResult(PathTarget Target, PathHealth Health, string Detail);
public sealed record PathCheckProgress(int Completed, int Total, PathCheckResult Result);

public sealed class PathHealthChecker(Func<string, PathProbe>? probe = null)
{
    // A timed-out OS filesystem call cannot be force-cancelled. Keep the slot until
    // it actually returns, including across subsequent scans, to bound blocked work.
    private static readonly SemaphoreSlim ProbeSlots = new(4, 4);
    private readonly Func<string, PathProbe> _probe = probe ?? Probe;

    public async Task<IReadOnlyList<PathCheckResult>> CheckAsync(IEnumerable<PathTarget> targets, TimeSpan timeout,
        IProgress<PathCheckProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromSeconds(30)) throw new ArgumentOutOfRangeException(nameof(timeout));
        var snapshot = targets.ToArray();
        var results = new PathCheckResult[snapshot.Length];
        var next = -1;
        var completed = 0;
        async Task Worker()
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = Interlocked.Increment(ref next);
                if (index >= snapshot.Length) return;
                var target = snapshot[index];
                var result = await CheckOneAsync(target, timeout, cancellationToken).ConfigureAwait(false);
                results[index] = result;
                progress?.Report(new(Interlocked.Increment(ref completed), snapshot.Length, result));
            }
        }
        await Task.WhenAll(Enumerable.Range(0, Math.Min(4, snapshot.Length)).Select(_ => Worker())).ConfigureAwait(false);
        return results;
    }

    private async Task<PathCheckResult> CheckOneAsync(PathTarget target, TimeSpan timeout, CancellationToken token)
    {
        if (!await ProbeSlots.WaitAsync(0, token).ConfigureAwait(false))
            return new(target, PathHealth.NotChecked, "其他目录仍在等待系统响应，请稍后重试");
        var operation = Task.Run(() =>
        {
            try { return _probe(target.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            { return new PathProbe(PathHealth.Unavailable, ex.Message); }
            finally { ProbeSlots.Release(); }
        }, CancellationToken.None);
        try
        {
            var result = await operation.WaitAsync(timeout, token).ConfigureAwait(false);
            return new(target, result.Health, result.Detail);
        }
        catch (TimeoutException) { return new(target, PathHealth.TimedOut, "响应超时，无法判断目录是否存在"); }
    }

    public static PathProbe Probe(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.Directory)
                ? new(PathHealth.Available, "目录可访问")
                : new(PathHealth.Missing, "该路径已变为普通文件");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A disconnected drive/share may report DirectoryNotFound too. Only
            // classify as missing if its root can still be reached.
            var root = Path.GetPathRoot(path);
            try
            {
                if (string.IsNullOrEmpty(root) || !File.GetAttributes(root).HasFlag(FileAttributes.Directory))
                    return new(PathHealth.Unavailable, "磁盘或共享目录不可访问");
            }
            catch (Exception rootError) when (rootError is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            { return new(PathHealth.Unavailable, "磁盘或共享目录不可访问"); }
            return new(PathHealth.Missing, "目录路径已不存在");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return new(PathHealth.Unavailable, ex.Message); }
    }
}
