using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CS2AutoRes.Tests")]

namespace CS2AutoRes;

public static class NirCmd
{
    private const string ArchiveHash = "51e34ed379dd099a96bbf0a2266003361e2864fe3ef2f8baed76634909763a7c";
    private const string Terms = "NirCmd v2.87 - Copyright (c) 2003 - 2024 Nir Sofer\r\n\r\nLicense\r\nThis utility is released as freeware. You are allowed to freely distribute this utility via floppy disk, CD-ROM, Internet, or in any other way, as long as you don't charge anything for this.  If you distribute this utility, you must include all files in the distribution package, without any modification !\r\n\r\nhttps://www.nirsoft.net/utils/nircmd.html\r\n";
    private static readonly Dictionary<string, string> Hashes = new(StringComparer.Ordinal)
    {
        ["NirCmd.chm"] = "573aa5b8db5f7b73cd0cb166514a197553e73659e881707c781691cbf2034516",
        ["nircmd.exe"] = "2e81e048ab419fdc6e5f4336a951bd282ed6b740048dc38d7673678ee3490cda",
        ["nircmdc.exe"] = "c3e28c6e201d5c0206d941bed96c1c6219397da9b563771d856da1b6cc390554"
    };

    public static Task<string> EnsureAsync()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local))
            throw new InvalidOperationException("Could not prepare NirCmd: Local AppData is unavailable.");
        return EnsureAsync(Path.Combine(local, "CS2AutoRes"), DownloadAsync, ArchiveHash, Hashes);
    }

    internal static Task<string> EnsureAsync(string appDirectory, Func<Task<byte[]>> download, string archiveHash, Dictionary<string, string> hashes) => Task.Run(async () =>
    {
        try
        {
            return await EnsureCoreAsync(appDirectory, download, archiveHash, hashes);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not prepare the verified NirCmd 2.87 distribution. Check your internet connection and permissions, then try again. " + ex.Message, ex);
        }
    });

    private static async Task<byte[]> DownloadAsync()
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler);
        return await DownloadAsync(client, new Uri("https://www.nirsoft.net/utils/nircmd-x64.zip"), TimeSpan.FromSeconds(30));
    }

    internal static async Task<byte[]> DownloadAsync(HttpClient client, Uri source, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            using var response = await client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream();
            byte[] buffer = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
            {
                if (output.Length + count > 20 * 1024 * 1024) throw new InvalidDataException("NirCmd download exceeds the size limit.");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException("The NirCmd download timed out.", ex);
        }
    }

    private static async Task<string> EnsureCoreAsync(string appDirectory, Func<Task<byte[]>> download, string archiveHash, Dictionary<string, string> hashes)
    {
        if (!ValidHash(archiveHash) || hashes.Count != 3 || !new[] { "NirCmd.chm", "nircmd.exe", "nircmdc.exe" }.All(n => hashes.TryGetValue(n, out var h) && ValidHash(h)))
            throw new InvalidDataException("A required NirCmd SHA-256 pin is missing or invalid.");
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Current Windows user is unavailable.");
        string root = Path.Combine(appDirectory, "NirCmd");
        CreateProtected(appDirectory, user);
        CreateProtected(root, user);
        using var installationLock = new FileStream(Path.Combine(root, ".install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string destination = Path.Combine(root, "2.87");
        if (VerifyInstallation(destination, user, hashes)) return Path.Combine(destination, "nircmd.exe");

        byte[] bytes = await download();
        if (!Matches(bytes, archiveHash)) throw new InvalidDataException("The NirCmd archive SHA-256 does not match the pinned 2.87 release.");
        string stage = Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(root, ".backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProtected(stage, user);
            using (var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read))
            {
                if (archive.Entries.Count != hashes.Count || archive.Entries.Any(e => !hashes.ContainsKey(e.FullName)) || archive.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != hashes.Count)
                    throw new InvalidDataException("The NirCmd archive does not contain exactly the expected files.");
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length > 20 * 1024 * 1024) throw new InvalidDataException("A NirCmd archive entry is too large.");
                    using var input = entry.Open();
                    using var output = new FileStream(Path.Combine(stage, entry.FullName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    input.CopyTo(output);
                }
            }
            await File.WriteAllTextAsync(Path.Combine(stage, "NirCmd-license.txt"), Terms, new UTF8Encoding(false));
            if (!VerifyInstallation(stage, user, hashes)) throw new InvalidDataException("The extracted NirCmd files or their protection could not be verified.");
            bool hadPrevious = Directory.Exists(destination);
            if (hadPrevious) Directory.Move(destination, backup);
            try { Directory.Move(stage, destination); }
            catch
            {
                if (hadPrevious) Directory.Move(backup, destination);
                throw;
            }
            if (hadPrevious) Directory.Delete(backup, true);
            return Path.Combine(destination, "nircmd.exe");
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static bool ValidHash(string hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    private static bool Matches(byte[] bytes, string hash) => Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase);

    private static void CreateProtected(string path, SecurityIdentifier user)
    {
        if (!Directory.Exists(path))
        {
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in Allowed(user))
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).Create(security);
        }
        if (!Protected(new DirectoryInfo(path), user, true)) throw new UnauthorizedAccessException($"The folder '{path}' is not restricted to your Windows account, SYSTEM and Administrators.");
    }

    private static SecurityIdentifier[] Allowed(SecurityIdentifier user) =>
        [user, new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null)];

    private static bool Protected(FileSystemInfo info, SecurityIdentifier user, bool directory)
    {
        info.Refresh();
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        FileSystemSecurity acl = directory ? ((DirectoryInfo)info).GetAccessControl() : ((FileInfo)info).GetAccessControl();
        var allowed = Allowed(user);
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !allowed.Contains(owner)) return false;
        if (directory && !acl.AreAccessRulesProtected) return false;
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if (rules.Any(r => r.AccessControlType == AccessControlType.Allow && !allowed.Contains((SecurityIdentifier)r.IdentityReference))) return false;
        return allowed.All(sid => rules.Any(r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(sid) && (r.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl));
    }

    private static bool VerifyInstallation(string directory, SecurityIdentifier user, Dictionary<string, string> hashes)
    {
        if (!Directory.Exists(directory) || !Protected(new DirectoryInfo(directory), user, true)) return false;
        var expected = hashes.Keys.Append("NirCmd-license.txt").ToHashSet(StringComparer.Ordinal);
        var files = Directory.GetFileSystemEntries(directory);
        if (files.Length != expected.Count || files.Any(p => !expected.Contains(Path.GetFileName(p)))) return false;
        foreach (string path in files)
        {
            if (!Protected(new FileInfo(path), user, false)) return false;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!GetFileInformationByHandle(file.SafeFileHandle, out var info) || info.NumberOfLinks != 1) return false;
            string expectedHash = Path.GetFileName(path) == "NirCmd-license.txt" ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Terms))) : hashes[Path.GetFileName(path)];
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes, CreationTimeLow, CreationTimeHigh, LastAccessTimeLow, LastAccessTimeHigh, LastWriteTimeLow, LastWriteTimeHigh, VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);
}
