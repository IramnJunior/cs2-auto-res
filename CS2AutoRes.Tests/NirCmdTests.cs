using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace CS2AutoRes.Tests;

[TestClass]
public sealed class NirCmdTests
{
    private static readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal)
    {
        ["NirCmd.chm"] = "help"u8.ToArray(),
        ["nircmd.exe"] = "program"u8.ToArray(),
        ["nircmdc.exe"] = "console"u8.ToArray()
    };

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static Dictionary<string, string> Pins() => Files.ToDictionary(f => f.Key, f => Hash(f.Value), StringComparer.Ordinal);

    private static byte[] Archive(bool extra = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var file in Files)
            {
                using var entry = zip.CreateEntry(file.Key).Open();
                entry.Write(file.Value);
            }
            if (extra) zip.CreateEntry("unexpected.txt");
        }
        return stream.ToArray();
    }

    private static Task<string> Ensure(string root, Func<Task<byte[]>> download, string hash, Dictionary<string, string> pins) =>
        NirCmd.EnsureAsync(root, download, hash, pins);

    private static async Task Fails(Task<string> task)
    {
        try { await task; Assert.Fail("An unverified installation was accepted."); }
        catch (InvalidOperationException e) when (e.InnerException is not null) { }
    }

    [TestMethod]
    public async Task InstallsVerifiedArchiveAndReusesWithoutNetwork()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        byte[] archive = Archive();
        int downloads = 0;
        try
        {
            Task<byte[]> Download() { downloads++; return Task.FromResult(archive); }
            string path = await Ensure(root, Download, Hash(archive), Pins());
            CollectionAssert.AreEqual(Files["nircmd.exe"], await File.ReadAllBytesAsync(path));
            Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "NirCmd-license.txt")));
            Assert.AreEqual(path, await Ensure(root, Download, Hash(archive), Pins()));
            Assert.AreEqual(1, downloads);
            await File.WriteAllTextAsync(path, "corrupt");
            await Ensure(root, Download, Hash(archive), Pins());
            Assert.AreEqual(2, downloads);
            CollectionAssert.AreEqual(Files["nircmd.exe"], await File.ReadAllBytesAsync(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task RejectsMissingPinBadHashBadArchiveAndNetworkFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        byte[] archive = Archive();
        try
        {
            var pins = Pins();
            pins.Remove("nircmdc.exe");
            await Fails(Ensure(root, () => Task.FromResult(archive), Hash(archive), pins));
            await Fails(Ensure(root, () => Task.FromResult(archive), new string('0', 64), Pins()));
            byte[] invalid = Encoding.UTF8.GetBytes("not a zip");
            await Fails(Ensure(root, () => Task.FromResult(invalid), Hash(invalid), Pins()));
            byte[] extra = Archive(true);
            await Fails(Ensure(root, () => Task.FromResult(extra), Hash(extra), Pins()));
            await Fails(Ensure(root, () => Task.FromException<byte[]>(new HttpRequestException("offline")), Hash(archive), Pins()));
            Assert.IsFalse(File.Exists(Path.Combine(root, "NirCmd", "2.87", "nircmd.exe")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task FailedWriteDoesNotReturnAnExecutable()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(root, "not a directory");
        try
        {
            byte[] archive = Archive();
            bool downloaded = false;
            await Fails(Ensure(root, () => { downloaded = true; return Task.FromResult(archive); }, Hash(archive), Pins()));
            Assert.IsFalse(downloaded);
            Assert.AreEqual("not a directory", await File.ReadAllTextAsync(root));
        }
        finally { File.Delete(root); }
    }

    [TestMethod]
    public async Task FailedReplacementPreservesPreviousFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        byte[] archive = Archive();
        try
        {
            string path = await Ensure(root, () => Task.FromResult(archive), Hash(archive), Pins());
            await File.WriteAllTextAsync(path, "corrupt");
            await Fails(Ensure(root, () => Task.FromException<byte[]>(new HttpRequestException("offline")), Hash(archive), Pins()));
            Assert.AreEqual("corrupt", await File.ReadAllTextAsync(path));
            CollectionAssert.AreEqual(Files["nircmdc.exe"], await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(path)!, "nircmdc.exe")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task RefusesUnprotectedExistingDirectoryBeforeDownloading()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var directory = new DirectoryInfo(root);
            var acl = directory.GetAccessControl();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
            directory.SetAccessControl(acl);
            byte[] archive = Archive();
            bool downloaded = false;
            await Fails(Ensure(root, () => { downloaded = true; return Task.FromResult(archive); }, Hash(archive), Pins()));
            Assert.IsFalse(downloaded);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
