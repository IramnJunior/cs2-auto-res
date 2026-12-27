namespace CS2AutoRes.Tests;

[TestClass]
public sealed class GameSelectionTests
{
    [TestMethod]
    public void SelectsAnExistingGameOutsideSteamLibraries()
    {
        const string game = @"D:\Games\CS2.EXE";
        var selection = new GameSelection(null, p => p == game);
        Assert.IsTrue(selection.Select(game));
        Assert.AreEqual(game, selection.Path);
        Assert.IsTrue(selection.IsAvailable);
    }

    [TestMethod]
    public void RejectsWrongOrMissingFileWithoutLosingPreviousDraft()
    {
        const string original = @"C:\Games\cs2.exe";
        var selection = new GameSelection(original, p => p == original || p == @"D:\Games\other.exe");
        Assert.IsFalse(selection.Select(@"D:\Games\other.exe"));
        Assert.IsFalse(selection.Select(@"D:\Missing\cs2.exe"));
        Assert.AreEqual(original, selection.Path);
        Assert.IsTrue(selection.IsAvailable);
    }

    [TestMethod]
    public void MovedGameBecomesUnavailableUntilReselected()
    {
        const string oldPath = @"C:\Games\cs2.exe";
        const string newPath = @"D:\Games\cs2.exe";
        var files = new HashSet<string> { oldPath };
        var selection = new GameSelection(oldPath, files.Contains);
        Assert.IsTrue(selection.IsAvailable);
        files.Remove(oldPath);
        files.Add(newPath);
        Assert.IsFalse(selection.IsAvailable);
        Assert.AreEqual(oldPath, selection.Path);
        Assert.IsTrue(selection.Select(newPath));
        Assert.IsTrue(selection.IsAvailable);
        Assert.AreEqual(newPath, selection.Path);
    }
}
