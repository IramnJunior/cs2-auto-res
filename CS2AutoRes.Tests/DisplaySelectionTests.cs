namespace CS2AutoRes.Tests;

[TestClass]
public sealed class DisplaySelectionTests
{
    private static readonly DisplayMode Custom59 = new(1440, 1080, 59, 32, 0);
    private static readonly DisplayMode Custom60 = new(1440, 1080, 60, 32, 0);
    private static readonly DisplayMode Interlaced = new(1440, 1080, 60, 32, 2);

    private static DisplaySnapshot Snapshot(string? identity, params DisplayMode[] modes) =>
        new([new DisplayMonitor("Monitor", "adapter", identity, true)], Custom60, modes);

    [TestMethod]
    public void SelectsOnlyExactDriverModesIncludingCustomAndDifferentFlags()
    {
        var selection = new DisplaySelection(Snapshot("first", Custom59, Custom60, Interlaced));
        Assert.AreEqual(Custom60, selection.DesktopMode);
        Assert.IsNull(selection.GameMode);
        Assert.IsTrue(selection.SelectGame(Custom59));
        Assert.AreEqual(Custom59, selection.GameMode);
        Assert.IsTrue(selection.SelectDesktop(Interlaced));
        Assert.AreEqual(Interlaced, selection.DesktopMode);
        Assert.IsFalse(selection.SelectGame(new DisplayMode(1440, 1080, 61, 32, 0)));
        Assert.AreEqual(Custom59, selection.GameMode);
    }

    [TestMethod]
    public void ChangedPrimaryClearsDraftEvenWhenModesMatch()
    {
        var selection = new DisplaySelection(Snapshot("first", Custom59, Custom60));
        selection.SelectGame(Custom59);
        selection.Refresh(Snapshot("second", Custom59, Custom60));
        Assert.IsNull(selection.GameMode);
        Assert.IsNull(selection.DesktopMode);
    }

    [TestMethod]
    public void RefreshKeepsOnlyModesStillAvailableOnSamePrimary()
    {
        var selection = new DisplaySelection(Snapshot("first", Custom59, Custom60));
        selection.SelectGame(Custom59);
        selection.Refresh(Snapshot("first", Custom59));
        Assert.AreEqual(Custom59, selection.GameMode);
        Assert.IsNull(selection.DesktopMode);
        selection.Refresh(Snapshot("first"));
        Assert.IsNull(selection.GameMode);
    }

    [TestMethod]
    public void UnknownPrimaryIdentityCannotPreserveSelections()
    {
        var selection = new DisplaySelection(Snapshot(null, Custom59, Custom60));
        selection.SelectGame(Custom59);
        selection.Refresh(Snapshot(null, Custom59, Custom60));
        Assert.IsNull(selection.GameMode);
        Assert.IsNull(selection.DesktopMode);
    }

    [TestMethod]
    public void DoesNotInventAnUnavailableCurrentMode()
    {
        var selection = new DisplaySelection(Snapshot("first", Custom59));
        Assert.IsNull(selection.DesktopMode);
        Assert.IsFalse(selection.SelectDesktop(Custom60));
    }

    [TestMethod]
    public void DefaultsDesktopAfterInitialDetectionRecovers()
    {
        var selection = new DisplaySelection(new DisplaySnapshot([], null, []));
        selection.Refresh(Snapshot("first", Custom59, Custom60));
        Assert.AreEqual(Custom60, selection.DesktopMode);
        selection.Refresh(Snapshot("second", Custom59, Custom60));
        Assert.IsNull(selection.DesktopMode);
    }

    [TestMethod]
    public void CannotSelectWhenCurrentModeIsUnavailable()
    {
        var snapshot = Snapshot("first", Custom59, Custom60) with { CurrentMode = null };
        var selection = new DisplaySelection(snapshot);
        Assert.IsFalse(selection.SelectGame(Custom59));
        Assert.IsFalse(selection.SelectDesktop(Custom60));
    }
}
