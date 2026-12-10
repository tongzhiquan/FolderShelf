using System.Windows;
using System.Windows.Input;

namespace FolderShelf.App;

public static class AppCursors
{
    public static Cursor Grabbing { get; } = LoadGrabbing();

    private static Cursor LoadGrabbing()
    {
        using var stream = Application.GetResourceStream(new Uri("/FolderShelf;component/Assets/Grab.cur", UriKind.Relative)).Stream;
        return new Cursor(stream, scaleWithDpi: true);
    }
}
