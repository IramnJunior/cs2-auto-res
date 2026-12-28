using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace CS2AutoRes;

public static class ResolutionTest
{
    private const string WorkerArgument = "--resolution-test-worker";
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(15);

    public static string? Validate(DisplaySnapshot original, DisplaySnapshot fresh, DisplayMode? selected, out DisplayMode previous)
    {
        previous = default;
        var oldPrimary = original.Monitors.Where(m => m.IsPrimary).ToArray();
        var newPrimary = fresh.Monitors.Where(m => m.IsPrimary).ToArray();
        if (oldPrimary.Length != 1 || newPrimary.Length != 1 || string.IsNullOrWhiteSpace(oldPrimary[0].Identity) || oldPrimary[0].Identity != newPrimary[0].Identity)
            return "The primary monitor changed or its identity is unavailable. Refresh displays and select a mode again.";
        if (selected is not { } game || fresh.CurrentMode is not { } current || !fresh.Modes.Contains(game) ||
            game.Width <= 0 || game.Height <= 0 || game.BitsPerPixel <= 0 || game.Frequency <= 1 ||
            current.Width <= 0 || current.Height <= 0 || current.BitsPerPixel <= 0 || current.Frequency <= 1)
            return "The selected mode or the current primary display mode is no longer available. Refresh displays and try again.";
        string? reason = GetNirCmdBlockReason(fresh, game, "selected game mode") ??
            GetNirCmdBlockReason(fresh, current, "current mode needed for rollback");
        if (reason is null) previous = current;
        return reason;
    }

    private static string? GetNirCmdBlockReason(DisplaySnapshot snapshot, DisplayMode mode, string role)
    {
        const string flagsReason = "NirCmd cannot reliably represent the display flags for the selected or current mode. No display change was made.";
        if (mode.Flags != 0) return flagsReason;

        bool exactMatch = false, conflictingTiming = false, unknownTiming = false;
        foreach (var candidate in snapshot.Modes)
        {
            if (candidate.Width != mode.Width || candidate.Height != mode.Height ||
                candidate.BitsPerPixel != mode.BitsPerPixel || candidate.Frequency != mode.Frequency) continue;
            if (candidate.Flags != mode.Flags) return flagsReason;
            if (candidate == mode) exactMatch = true;
            else if (candidate.Timing is { Numerator: > 0, Denominator: > 0 }) conflictingTiming = true;
            else unknownTiming = true;
        }

        if (mode.Timing is { Numerator: > 0, Denominator: > 0 } timing)
        {
            if (timing.Denominator != 1 || timing.Numerator != mode.Frequency || conflictingTiming)
                return $"NirCmd cannot select the {role} unambiguously. The command uses a whole-number refresh-rate label, but the driver reports a fractional or conflicting timing. No display change was made.";
            if (exactMatch && !unknownTiming) return null;
        }
        return $"Windows did not report an exact, unambiguous refresh rate for the {role}. Choose a mode with a verified whole-number refresh rate. No display change was made.";
    }

    public static async Task RunAsync(Form owner, string executable, DisplaySelection displays)
    {
        try
        {
            var original = displays.Snapshot;
            var selected = displays.GameMode;
            var fresh = WindowsDisplays.Detect();
            var error = Validate(original, fresh, selected, out var previous);
            displays.Refresh(fresh);
            if (error != null) { Show(owner, error, MessageBoxIcon.Warning); return; }

            string name = "CS2AutoRes-" + Guid.NewGuid().ToString("N");
            string secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
            start.ArgumentList.Add(WorkerArgument);
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(secret);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            using var worker = Process.Start(start) ?? throw new InvalidOperationException("The rollback worker could not be started.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await pipe.WaitForConnectionAsync(timeout.Token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint clientId) || clientId != worker.Id)
                throw new InvalidOperationException("The rollback worker connection could not be authenticated.");
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
            if (await reader.ReadLineAsync(timeout.Token) != "READY " + secret)
                throw new InvalidOperationException("The rollback worker could not be authenticated or another test is already active.");
            await writer.WriteLineAsync(JsonSerializer.Serialize(new WorkerRequest(executable, selected!.Value, previous, fresh.Monitors.Single(m => m.IsPrimary).Identity!)));
            string? first = await reader.ReadLineAsync(timeout.Token);
            if (first is not null && first.StartsWith("BLOCKED ", StringComparison.Ordinal))
            {
                Show(owner, first[8..], MessageBoxIcon.Warning);
                return;
            }
            if (first == null || !first.StartsWith("START ", StringComparison.Ordinal) || !long.TryParse(first.AsSpan(6), out long deadline))
                throw new InvalidOperationException(first is { Length: > 0 } ? first : "The rollback worker did not start the test.");

            using var dialog = new ConfirmationDialog(deadline);
            bool sent = false;
            async void CancelOrConfirm(object? _, bool confirm)
            {
                if (sent) return;
                sent = true;
                try { await writer.WriteLineAsync(confirm ? "CONFIRM" : "CANCEL"); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
            dialog.Decision += CancelOrConfirm;
            FormClosedEventHandler ownerClosed = (_, _) => CancelOrConfirm(null, false);
            owner.FormClosed += ownerClosed;
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line == "APPLIED") { if (!owner.IsDisposed) dialog.Show(owner); }
                    else if (line == "KEPT") { dialog.Finish(); Show(owner, "The game mode was confirmed and kept.", MessageBoxIcon.Information); return; }
                    else if (line.StartsWith("RESULT ", StringComparison.Ordinal)) { dialog.Finish(); Show(owner, line[7..], MessageBoxIcon.Warning); return; }
                }
                dialog.Finish();
                Show(owner, "The rollback worker disconnected. The display may not have been restored; check your display settings.", MessageBoxIcon.Error);
            }
            finally { owner.FormClosed -= ownerClosed; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Show(owner, "The display test could not be completed: " + ex.Message + " If the test started, check your display settings; recovery is not guaranteed.", MessageBoxIcon.Error);
        }
    }

    private static void Show(Form owner, string message, MessageBoxIcon icon)
    {
        if (!owner.IsDisposed) MessageBox.Show(owner, message, "Test game mode", MessageBoxButtons.OK, icon);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    internal static bool IsWorker(string[] args) => args.Length == 4 && args[0] == WorkerArgument;

    internal static void RunWorker(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var mutex = new Mutex(false, @"Local\CS2AutoRes-ResolutionTest-" + identity.User!.Value);
        bool acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return;
            if (uint.TryParse(args[3], out uint parentId))
                WorkerAsync(args[1], args[2], parentId).GetAwaiter().GetResult();
        }
        catch (Exception) { }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }

    private static async Task WorkerAsync(string name, string secret, uint parentId)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(timeout.Token);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverId) || serverId != parentId) return;
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        await writer.WriteLineAsync("READY " + secret);
        var request = JsonSerializer.Deserialize<WorkerRequest>(await reader.ReadLineAsync(timeout.Token) ?? "null");
        if (request == null) return;
        var snapshot = WindowsDisplays.Detect();
        var primary = snapshot.Monitors.Where(m => m.IsPrimary).ToArray();
        const string changed = "The primary display or its mode changed before the test could start. Refresh displays and try again.";
        string? reason = primary.Length != 1 || primary[0].Identity != request.Identity
            ? changed : Validate(snapshot, snapshot, request.Target, out _);
        if (reason is null && snapshot.CurrentMode != request.Previous) reason = changed;
        if (reason is not null)
        {
            await writer.WriteLineAsync("BLOCKED " + reason);
            return;
        }
        await ExecuteAsync(new WorkerEnvironment(request.Executable, request.Identity, reader, writer), request.Target, request.Previous);
    }

    private sealed record WorkerRequest(string Executable, DisplayMode Target, DisplayMode Previous, string Identity);

    public interface IEnvironment
    {
        TimeSpan Now { get; }
        Task Delay(TimeSpan duration);
        IDisplayProcess Start(DisplayMode mode);
        DisplayMode? CurrentMode();
        Task<string?> ReceiveAsync();
        Task SendAsync(string message);
    }

    public interface IDisplayProcess : IDisposable
    {
        Task<int> Exit { get; }
        void Kill();
    }

    public static async Task ExecuteAsync(IEnvironment environment, DisplayMode target, DisplayMode previous)
    {
        IDisplayProcess? apply = null;
        try
        {
            bool applied = false;
            string reason = "The test expired or was cancelled.";
            Task<string?> incoming = environment.ReceiveAsync();
            TimeSpan deadline = environment.Now + Duration;
            try
            {
                apply = environment.Start(target);
                await environment.SendAsync("START " + (Stopwatch.GetTimestamp() + (long)((deadline - environment.Now).TotalSeconds * Stopwatch.Frequency)));
                Task expired = environment.Delay(MaxZero(deadline - environment.Now));
                while (true)
                {
                    if (environment.Now >= deadline) break;
                    if (incoming.IsCompleted)
                    {
                        string? message = await incoming;
                        if (environment.Now >= deadline) break;
                        if (message == null || message == "CANCEL") { reason = "The test was cancelled or the configurator disconnected."; break; }
                        if (message == "CONFIRM" && applied)
                        {
                            await environment.SendAsync("KEPT");
                            return;
                        }
                        incoming = environment.ReceiveAsync();
                    }
                    if (!applied && apply.Exit.IsCompleted)
                    {
                        int exit = await apply.Exit;
                        if (environment.Now >= deadline) break;
                        if (exit != 0 || environment.CurrentMode() != target)
                        { reason = "The requested mode did not become active."; break; }
                        if (environment.Now >= deadline) break;
                        applied = true;
                        await environment.SendAsync("APPLIED");
                    }
                    if (environment.Now >= deadline) break;
                    await Task.WhenAny(applied ? incoming : apply.Exit, incoming, expired);
                }
            }
            catch (Exception ex) { reason = "The display test failed: " + ex.Message; }

            Task<int>? applyExit = apply?.Exit;
            if (applyExit is { IsCompleted: false })
            {
                try { apply!.Kill(); }
                catch (Exception) { } // Exit can race the termination request; only the exit task proves the command stopped.
            }
            if (applyExit is null || applyExit.IsCompletedSuccessfully)
            {
                await RestoreAsync(environment, previous, reason, reportResult: true);
                return;
            }

            Task provisional = RestoreAsync(environment, previous, reason, reportResult: false);
            _ = TrySend(environment, "RESULT The test process has not exited. Recovery cannot be verified; check display settings.");
            try
            {
                try { await applyExit; }
                catch (Exception) { return; }
                // Order the final write after apply exits, even if the provisional command is still running.
                await RestoreAsync(environment, previous, reason, reportResult: false);
            }
            finally { await provisional; }
        }
        finally { apply?.Dispose(); }
    }

    private static async Task RestoreAsync(IEnvironment environment, DisplayMode previous, string reason, bool reportResult)
    {
        try
        {
            if (environment.CurrentMode() is null)
            {
                if (reportResult)
                    await TrySend(environment, "RESULT The original primary display is unavailable; recovery was not attempted. Check display settings.");
                return;
            }
            using var restore = environment.Start(previous);
            if (await Task.WhenAny(restore.Exit, environment.Delay(TimeSpan.FromSeconds(10))) != restore.Exit)
            {
                try { restore.Kill(); }
                catch (Exception ex)
                {
                    if (reportResult)
                        await TrySend(environment, "RESULT The recovery process could not be stopped; check display settings. " + ex.Message);
                }
                if (reportResult)
                    await TrySend(environment, "RESULT " + reason + " The recovery command timed out; check display settings.");
                await restore.Exit;
                return;
            }
            bool restored = await restore.Exit == 0 && environment.CurrentMode() == previous;
            if (reportResult)
                await TrySend(environment, "RESULT " + reason + (restored
                    ? " The previous mode was restored."
                    : " Recovery did not restore the previous mode; check display settings."));
        }
        catch (Exception ex)
        {
            if (reportResult)
                await TrySend(environment, "RESULT " + reason + " Recovery failed; check display settings. " + ex.Message);
        }
    }

    private static TimeSpan MaxZero(TimeSpan value) => value > TimeSpan.Zero ? value : TimeSpan.Zero;
    private static async Task TrySend(IEnvironment environment, string message) { try { await environment.SendAsync(message); } catch (Exception) { } }

    private sealed class WorkerEnvironment(string executable, string identity, StreamReader reader, StreamWriter writer) : IEnvironment
    {
        public TimeSpan Now => TimeSpan.FromSeconds((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
        public Task Delay(TimeSpan duration) => Task.Delay(duration);
        public DisplayMode? CurrentMode()
        {
            var snapshot = WindowsDisplays.DetectCurrent();
            var primary = snapshot.Monitors.Where(m => m.IsPrimary).ToArray();
            return primary.Length == 1 && primary[0].Identity == identity ? snapshot.CurrentMode : null;
        }
        public Task<string?> ReceiveAsync() => reader.ReadLineAsync();
        public Task SendAsync(string message) => writer.WriteLineAsync(message);
        public IDisplayProcess Start(DisplayMode mode)
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "setdisplay", mode.Width.ToString(), mode.Height.ToString(), mode.BitsPerPixel.ToString(), mode.Frequency.ToString() }) info.ArgumentList.Add(arg);
            return new DisplayProcess(Process.Start(info) ?? throw new InvalidOperationException("NirCmd could not be started."));
        }
    }

    private sealed class DisplayProcess : IDisplayProcess
    {
        private readonly Process process;
        public Task<int> Exit { get; }
        public DisplayProcess(Process process) { this.process = process; Exit = WaitAsync(); }
        private async Task<int> WaitAsync() { await process.WaitForExitAsync(); return process.ExitCode; }
        public void Kill() => process.Kill(true);
        public void Dispose() => process.Dispose();
    }

    private sealed class ConfirmationDialog : Form
    {
        private readonly Label label = new() { AutoSize = true, MaximumSize = new Size(420, 0) };
        private readonly Button keep = new() { Text = "Keep mode", AutoSize = true };
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
        private readonly long deadline;
        private bool finished;
        private bool confirmationPending;
        public event EventHandler<bool>? Decision;
        public ConfirmationDialog(long deadline)
        {
            this.deadline = deadline;
            Text = "Confirm display mode"; StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimizeBox = false; MaximizeBox = false; FormBorderStyle = FormBorderStyle.FixedDialog;
            var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Padding = new Padding(16) };
            var cancel = new Button { Text = "Restore previous mode", AutoSize = true };
            panel.Controls.Add(label); panel.Controls.Add(keep); panel.Controls.Add(cancel); Controls.Add(panel);
            keep.Click += (_, _) => { confirmationPending = true; keep.Enabled = false; cancel.Enabled = false; label.Text = "Waiting for confirmation…"; Decision?.Invoke(this, true); };
            cancel.Click += (_, _) => Close();
            FormClosing += (_, e) =>
            {
                if (confirmationPending && !finished) e.Cancel = true;
                else if (!finished) Decision?.Invoke(this, false);
            };
            timer.Tick += (_, _) => UpdateCountdown(); timer.Start(); UpdateCountdown();
        }
        private void UpdateCountdown()
        {
            if (!keep.Enabled) return;
            int seconds = Math.Max(0, (int)Math.Ceiling((double)(deadline - Stopwatch.GetTimestamp()) / Stopwatch.Frequency));
            label.Text = $"Keep this mode? {seconds} seconds remaining.\n\nIf you do not confirm, the app will attempt to restore the previous mode. Restoration is not guaranteed during shutdown, session termination, or process failure.";
            if (seconds == 0) keep.Enabled = false;
        }
        public void Finish() { finished = true; if (!IsDisposed) { timer.Stop(); Close(); } }
        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }
}
