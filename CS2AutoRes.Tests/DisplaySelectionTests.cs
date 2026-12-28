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
    public void SameLabelFractionalModesStayDistinctAndOnlyMissingDraftClears()
    {
        var first = Custom60 with { Timing = new RefreshRate(60000, 1001) };
        var second = Custom60 with { Timing = new RefreshRate(59950, 1000) };
        var snapshot = Snapshot("first") with { Modes = WindowsDisplays.MergeDriverModes([Custom60], [first, second]) };
        var selection = new DisplaySelection(snapshot);

        Assert.IsTrue(selection.SelectGame(first));
        Assert.IsTrue(selection.SelectDesktop(second));
        Assert.AreEqual(first, selection.GameMode);
        Assert.AreEqual(second, selection.DesktopMode);
        StringAssert.Contains(selection.GameMode.ToString(), "60000/1001");
        StringAssert.Contains(selection.DesktopMode.ToString(), "1199/20");
        Assert.AreNotEqual(selection.GameMode.ToString(), selection.DesktopMode.ToString());

        selection.Refresh(snapshot with { Modes = WindowsDisplays.MergeDriverModes([Custom60], [second]) });
        Assert.IsNull(selection.GameMode);
        Assert.AreEqual(second, selection.DesktopMode);
    }

    [TestMethod]
    public void DriverProjectionKeepsUnknownAndCustomModesWithoutAddingDriverOnlyModes()
    {
        var exact = Custom60 with { Timing = new RefreshRate(60, 1) };
        var driverOnly = exact with { Width = 1920 };
        var modes = WindowsDisplays.MergeDriverModes([Custom59, Custom60, Interlaced],
            [exact, Custom60, exact, driverOnly]);

        CollectionAssert.AreEqual(new[] { Custom59, exact, Custom60, Interlaced }, modes.ToArray());
    }

    [TestMethod]
    public void WorkerJsonRoundTripPreservesExactModeIdentity()
    {
        const string json = """
            {"Width":1440,"Height":1080,"Frequency":60,"BitsPerPixel":32,"Flags":0,
             "Timing":{"Numerator":59950,"Denominator":1000}}
            """;
        var mode = System.Text.Json.JsonSerializer.Deserialize<DisplayMode>(json);

        Assert.AreEqual(Custom60 with { Timing = new RefreshRate(1199, 20) }, mode);
        Assert.AreEqual(mode, System.Text.Json.JsonSerializer.Deserialize<DisplayMode>(
            System.Text.Json.JsonSerializer.Serialize(mode)));
    }

    [TestMethod]
    public void ChangedPrimaryClearsDraftEvenWhenModesMatch()
    {
        var first = Custom60 with { Timing = new RefreshRate(60000, 1001) };
        var second = Custom60 with { Timing = new RefreshRate(59950, 1000) };
        var selection = new DisplaySelection(Snapshot("first", first, second));
        Assert.IsTrue(selection.SelectGame(first));
        Assert.IsTrue(selection.SelectDesktop(second));
        selection.Refresh(Snapshot("second", first, second));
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
