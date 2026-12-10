namespace FolderShelf.Core;

public enum CanvasDropAlignment { Center, TopLeft }
public enum CanvasPanButtons { LeftOrMiddle, Left, Middle, None }
public enum CanvasRangeMode { Expanded, Content }

public sealed class UserPreferences
{
    public CanvasDropAlignment DropAlignment { get; set; } = CanvasDropAlignment.Center;
    public CanvasPanButtons PanButtons { get; set; } = CanvasPanButtons.LeftOrMiddle;
    public CanvasRangeMode CanvasRange { get; set; } = CanvasRangeMode.Expanded;
    public bool ConfirmRemoval { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public int PathCheckTimeoutSeconds { get; set; } = 5;

    public UserPreferences Copy() => (UserPreferences)MemberwiseClone();

    public void Validate()
    {
        if (!Enum.IsDefined(DropAlignment)) DropAlignment = CanvasDropAlignment.Center;
        if (!Enum.IsDefined(PanButtons)) PanButtons = CanvasPanButtons.LeftOrMiddle;
        if (!Enum.IsDefined(CanvasRange)) CanvasRange = CanvasRangeMode.Expanded;
        if (PathCheckTimeoutSeconds is < 1 or > 30) PathCheckTimeoutSeconds = 5;
    }
}
