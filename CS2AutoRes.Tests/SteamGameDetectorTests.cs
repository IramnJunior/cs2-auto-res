namespace CS2AutoRes.Tests;

[TestClass]
public sealed class SteamGameDetectorTests
{
    private const string Steam = @"C:\Steam";
    private const string DefaultGame = @"C:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";
    private const string OtherGame = @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";

    [TestMethod]
    public void FindsGameInDefaultLibraryWithoutMetadata()
    {
        Assert.AreEqual(DefaultGame, SteamGameDetector.Detect(Steam, p => p == DefaultGame, _ => throw new FileNotFoundException()));
    }

    [TestMethod]
    public void FindsGameInModernLibraryOnAnotherDrive()
    {
        const string vdf = "\"libraryfolders\" { // libraries\n \"0\" { \"path\" \"C:\\\\Steam\" } \"1\" { \"path\" \"D:\\\\SteamLibrary\" \"apps\" { \"730\" \"1\" } } }";
        Assert.AreEqual(OtherGame, SteamGameDetector.Detect(Steam, p => p == OtherGame, _ => vdf));
    }

    [TestMethod]
    public void FindsGameInLegacyLibrary()
    {
        const string vdf = "\"LibraryFolders\" { \"1\" \"D:\\\\SteamLibrary\" }";
        Assert.AreEqual(OtherGame, SteamGameDetector.Detect(Steam, p => p == OtherGame, _ => vdf));
    }

    [TestMethod]
    public void IgnoresUnrelatedPathsAndUnavailableGames()
    {
        const string vdf = "\"libraryfolders\" { \"1\" { \"apps\" { \"path\" \"D:\\\\SteamLibrary\" } } }";
        Assert.IsNull(SteamGameDetector.Detect(Steam, p => p == OtherGame, _ => vdf));
        Assert.IsNull(SteamGameDetector.Detect(Steam, _ => false, _ => "\"libraryfolders\" {}"));
        Assert.IsNull(SteamGameDetector.Detect(null, _ => true, _ => ""));
    }

    [TestMethod]
    public void UnreadableOrMalformedMetadataAllowsManualSelection()
    {
        Assert.IsNull(SteamGameDetector.Detect(Steam, _ => false, _ => throw new UnauthorizedAccessException()));
        Assert.IsNull(SteamGameDetector.Detect(Steam, _ => false, _ => "\"libraryfolders\" { \"1\" {"));
    }
}
