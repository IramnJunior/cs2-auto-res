namespace CS2AutoRes;

public sealed class DisplaySelection
{
    public DisplaySnapshot Snapshot { get; private set; }
    public DisplayMode? GameMode { get; private set; }
    public DisplayMode? DesktopMode { get; private set; }
    public bool IsAvailable => Snapshot.Monitors.Any(m => m.IsPrimary) && Snapshot.CurrentMode is not null && Snapshot.Modes.Count > 0;
    private bool detected;

    public DisplaySelection(DisplaySnapshot snapshot)
    {
        Snapshot = snapshot;
        SetInitialDesktop();
    }

    private void SetInitialDesktop()
    {
        if (detected || !IsAvailable) return;
        detected = true;
        if (Snapshot.CurrentMode is { } current && Snapshot.Modes.Contains(current))
            DesktopMode = current;
    }

    public bool SelectGame(DisplayMode mode)
    {
        if (!IsAvailable || !Snapshot.Modes.Contains(mode)) return false;
        GameMode = mode;
        return true;
    }

    public bool SelectDesktop(DisplayMode mode)
    {
        if (!IsAvailable || !Snapshot.Modes.Contains(mode)) return false;
        DesktopMode = mode;
        return true;
    }

    public void Refresh(DisplaySnapshot snapshot)
    {
        var oldPrimary = Snapshot.Monitors.Where(m => m.IsPrimary).ToArray();
        var newPrimary = snapshot.Monitors.Where(m => m.IsPrimary).ToArray();
        bool samePrimary = oldPrimary.Length == 1 && newPrimary.Length == 1 &&
            oldPrimary[0].Identity is { Length: > 0 } identity && identity == newPrimary[0].Identity;
        Snapshot = snapshot;
        if (!samePrimary || !IsAvailable || GameMode is { } game && !snapshot.Modes.Contains(game)) GameMode = null;
        if (!samePrimary || !IsAvailable || DesktopMode is { } desktop && !snapshot.Modes.Contains(desktop)) DesktopMode = null;
        SetInitialDesktop();
    }
}
