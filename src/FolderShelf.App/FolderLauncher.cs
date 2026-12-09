using System.Diagnostics;
using FolderShelf.Core;

namespace FolderShelf.App;

public sealed class FolderLauncher
{
    private readonly Action<ProcessStartInfo> _start;

    public FolderLauncher(Action<ProcessStartInfo>? start = null)
    {
        _start = start ?? (info => Process.Start(info)?.Dispose());
    }

    public Task OpenAsync(string path)
    {
        var info = new ProcessStartInfo(Library.NormalizePath(path))
        {
            UseShellExecute = true,
            // Request a folder operation rather than the default verb of an arbitrary file.
            Verb = "explore",
            ErrorDialog = false
        };
        // Let the shell resolve the folder once. A separate Directory.Exists probe can
        // delay network/removable folders, and creating explorer.exe adds a process hop.
        // Shell execution can itself wait on Explorer/COM; keep it off the dispatcher.
        return Task.Run(() => _start(info));
    }
}
