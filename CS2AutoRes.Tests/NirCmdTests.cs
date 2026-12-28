using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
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

    [STATestMethod]
    public void StalledDownloadBodyShowsErrorAndAllowsASecondTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "nircmd-tests-" + Guid.NewGuid().ToString("N"));
        string expected = Path.Combine(root, "NirCmd", "2.87", "nircmd.exe");
        byte[] archive = Archive();
        string hash = Hash(archive);
        var pins = Pins();
        var budget = TimeSpan.FromSeconds(1);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var stop = new CancellationTokenSource();
        var prefixSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.Start();
        var source = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/archive.zip");

        var before = new DisplayMode(1920, 1080, 60, 32, 0) { Timing = new(60, 1) };
        var game = before with { Width = 640, Height = 480 };
        var snapshot = new DisplaySnapshot([new("Test monitor", "DISPLAY1", "test-primary", true)], before, [before, game]);
        var launches = new List<string>();
        Task<string>? preparation = null;
        using var form = new Form1(() => snapshot,
            () => preparation = Ensure(root, () => NirCmd.DownloadAsync(client, source, budget), hash, pins),
            (_, executable, _) => { launches.Add(executable); return Task.CompletedTask; });
        ExceptionDispatchInfo? failure = null;
        form.Shown += async (_, _) =>
        {
            try { await ExerciseButtonAsync(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { form.Close(); }
        };

        Task server = ServeAsync();
        try { Application.Run(form); }
        finally
        {
            stop.Cancel();
            try { server.GetAwaiter().GetResult(); }
            finally
            {
                ((Task?)preparation)?.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
        failure?.Throw();

        async Task ExerciseButtonAsync()
        {
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var controls = form.Controls.OfType<TableLayoutPanel>().Single().Controls;
            var combo = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Game display mode");
            var button = controls.OfType<Button>().Single(c => c.Text == "Test game mode");
            combo.SelectedItem = game;
            Assert.IsTrue(button.Enabled);

            var reenabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            button.EnabledChanged += (_, _) => { if (button.Enabled) reenabled.TrySetResult(); };
            button.PerformClick();
            await prefixSent.Task.WaitAsync(guard.Token);
            var status = controls.OfType<Label>().Single(c => c.Visible && c.Text == "Preparing verified NirCmd…");
            Assert.IsFalse(button.Enabled);

            try { await reenabled.Task.WaitAsync(guard.Token); }
            catch (OperationCanceledException) when (guard.IsCancellationRequested)
            {
                Assert.Fail($"The response body is still open and the button did not recover: {status.Text}");
            }
            Assert.IsTrue(status.Visible);
            StringAssert.StartsWith(status.Text, "Could not test the display mode:");
            StringAssert.Contains(status.Text, "The NirCmd download timed out.");
            StringAssert.Contains(status.Text, "try again");
            Assert.IsEmpty(launches);
            Assert.IsFalse(File.Exists(expected));
            Assert.AreEqual(game, combo.SelectedItem);
            Assert.IsTrue(button.Enabled);

            reenabled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            button.PerformClick();
            await reenabled.Task.WaitAsync(guard.Token);
            CollectionAssert.AreEqual(new[] { expected }, launches);
            CollectionAssert.AreEqual(Files["nircmd.exe"], File.ReadAllBytes(expected));
            Assert.AreEqual("", status.Text);
            Assert.IsTrue(button.Enabled);
        }

        async Task ServeAsync()
        {
            try
            {
                using var first = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                await ReplyAsync(first, archive.AsMemory(0, 1)).ConfigureAwait(false);
                prefixSent.SetResult();
                using var second = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                await ReplyAsync(second, archive).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        async Task ReplyAsync(TcpClient connection, ReadOnlyMemory<byte> body)
        {
            var stream = connection.GetStream();
            using var request = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (await request.ReadLineAsync(stop.Token).ConfigureAwait(false) is { Length: > 0 }) { }
            byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {archive.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers, stop.Token).ConfigureAwait(false);
            await stream.WriteAsync(body, stop.Token).ConfigureAwait(false);
            await stream.FlushAsync(stop.Token).ConfigureAwait(false);
        }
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
