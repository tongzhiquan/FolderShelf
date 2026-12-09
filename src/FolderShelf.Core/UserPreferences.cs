namespace FolderShelf.Core;

public enum CanvasDropAlignment { Center, TopLeft }

public sealed class UserPreferences
{
    public CanvasDropAlignment DropAlignment { get; set; } = CanvasDropAlignment.Center;
    public bool ConfirmRemoval { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public int PathCheckTimeoutSeconds { get; set; } = 5;

    public UserPreferences Copy() => (UserPreferences)MemberwiseClone();

    public void Validate()
    {
        if (!Enum.IsDefined(DropAlignment)) DropAlignment = CanvasDropAlignment.Center;
        if (PathCheckTimeoutSeconds is < 1 or > 30) PathCheckTimeoutSeconds = 5;
    }
}
