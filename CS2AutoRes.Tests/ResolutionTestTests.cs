using System.Threading.Channels;

namespace CS2AutoRes.Tests;

[TestClass]
public sealed class ResolutionTestTests
{
    private static readonly DisplayMode Before = new(1920, 1080, 60, 32, 0) { Timing = new RefreshRate(60, 1) };
    private static readonly DisplayMode Game = new(1440, 1080, 60, 32, 0) { Timing = new RefreshRate(60, 1) };
    private static readonly DisplayMode FractionalGame = Game with { Timing = new RefreshRate(60000, 1001) };
    private static readonly DisplayMode OtherFractionalGame = Game with { Timing = new RefreshRate(59950, 1000) };
    private static DisplaySnapshot Snapshot(string? id, DisplayMode? current, params DisplayMode[] modes) =>
        new([new DisplayMonitor("Monitor", "adapter", id, true)], current, modes);

    [TestMethod]
    public void ValidationRejectsChangedPrimaryUnavailableModeAndFlagVariants()
    {
        var original = Snapshot("first", Before, Before, Game);
        Assert.IsNotNull(ResolutionTest.Validate(original, Snapshot("second", Before, Before, Game), Game, out _));
        Assert.IsNotNull(ResolutionTest.Validate(original, Snapshot("first", Before, Before), Game, out _));
        Assert.IsNotNull(ResolutionTest.Validate(original, Snapshot("first", null, Before, Game), Game, out _));
        Assert.IsNotNull(ResolutionTest.Validate(original, Snapshot("first", Before, Before, Game, Game with { Flags = 2 }), Game, out _));
        Assert.IsNotNull(ResolutionTest.Validate(original, Snapshot("first", Before with { Flags = 2 }, Before, Game), Game, out _));
        Assert.IsNull(ResolutionTest.Validate(original, original, Game, out var previous));
        Assert.AreEqual(Before, previous);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ValidationRejectsEachSameLabelFractionalMode(bool selectFirst)
    {
        var snapshot = Snapshot("first", Before, Before, FractionalGame, OtherFractionalGame);
        AssertFractionalRejection(snapshot, selectFirst ? FractionalGame : OtherFractionalGame, "selected game mode");
    }

    [TestMethod]
    public void ValidationRejectsExactModeSharingACommandKeyWithAnotherTiming()
    {
        AssertFractionalRejection(Snapshot("first", Before, Before, Game, FractionalGame), Game, "selected game mode");
    }

    [TestMethod]
    [DataRow(60000, 1001)]
    [DataRow(61, 1)]
    public void ValidationRejectsEvenUniqueTimingIfItDiffersFromTheCommandLabel(int numerator, int denominator)
    {
        var game = Game with { Timing = new RefreshRate((uint)numerator, (uint)denominator) };
        AssertFractionalRejection(Snapshot("first", Before, Before, game), game, "selected game mode");
    }

    [TestMethod]
    public void ValidationRejectsExactModeSharingACommandKeyWithUnknownTiming()
    {
        AssertUnknownRejection(Snapshot("first", Before, Before, Game, Game with { Timing = null }), Game, "selected game mode");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ValidationRequiresMeasuredRollbackTimingInTheCatalog(bool hasMeasuredTiming)
    {
        var snapshot = Snapshot("first", hasMeasuredTiming ? Before : Before with { Timing = null },
            Before with { Timing = null }, Game);
        AssertUnknownRejection(snapshot, Game, "current mode needed for rollback");
    }

    [TestMethod]
    public void ValidationRejectsFractionalCurrentModeEvenWithAnExactGameMode()
    {
        var current = Before with { Timing = FractionalGame.Timing };
        AssertFractionalRejection(Snapshot("first", current, current, Game), Game, "current mode needed for rollback");
    }

    private static void AssertFractionalRejection(DisplaySnapshot snapshot, DisplayMode game, string role)
    {
        string? reason = ResolutionTest.Validate(snapshot, snapshot, game, out var previous);
        Assert.AreEqual($"NirCmd cannot select the {role} unambiguously. The command uses a whole-number refresh-rate label, but the driver reports a fractional or conflicting timing. No display change was made.", reason);
        Assert.AreEqual(default, previous);
    }

    private static void AssertUnknownRejection(DisplaySnapshot snapshot, DisplayMode game, string role)
    {
        string? reason = ResolutionTest.Validate(snapshot, snapshot, game, out var previous);
        Assert.AreEqual($"Windows did not report an exact, unambiguous refresh rate for the {role}. Choose a mode with a verified whole-number refresh rate. No display change was made.", reason);
        Assert.AreEqual(default, previous);
    }

    [TestMethod]
    public async Task ConfirmationBeforeDeadlineKeepsMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.Advance(TimeSpan.FromSeconds(14));
        environment.Send("CONFIRM");
        await environment.Expect("KEPT");
        await run;
        CollectionAssert.AreEqual(new[] { Game }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task UnconfirmedAppliedModeRestoresCapturedModeAt15Seconds()
    {
        var desktop = Before with { Width = 1280, Height = 720 };
        var snapshot = Snapshot("first", Before, Before, Game, desktop);
        var selection = new DisplaySelection(snapshot);
        Assert.IsTrue(selection.SelectGame(Game));
        Assert.IsTrue(selection.SelectDesktop(desktop));
        Assert.IsNull(ResolutionTest.Validate(selection.Snapshot, snapshot, selection.GameMode, out var previous));

        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, previous);
        try
        {
            await environment.Expect("START ");
            environment.CompleteApply(Game);
            await environment.Expect("APPLIED");
            var deadline = TimeSpan.FromSeconds(15);
            await environment.ExpectDelayAt(deadline);
            environment.Advance(TimeSpan.FromMilliseconds(14999));
            Assert.AreEqual(Game, environment.CurrentMode());
            Assert.IsFalse(environment.HasStartedRestore);

            environment.Advance(deadline);
            Assert.AreEqual((Before, deadline, true), await environment.ExpectRestore());
            await environment.Expect("RESULT The test expired or was cancelled. The previous mode was restored.");
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(Before, environment.CurrentMode());
            Assert.AreNotEqual(selection.DesktopMode, environment.CurrentMode());
            CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
            environment.AssertNoMessage();
        }
        finally
        {
            environment.Advance(TimeSpan.FromSeconds(15));
            if (!environment.ApplyExited) environment.CompleteApply(Game);
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task ConfirmationAtDeadlineRestoresActualPreviousMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        var deadline = TimeSpan.FromSeconds(15);
        environment.SetClock(deadline);
        environment.Send("CONFIRM");
        Assert.AreEqual("CONFIRM", await environment.PendingReceive!.WaitAsync(TimeSpan.FromSeconds(5)));
        environment.Advance(deadline);
        await environment.Expect("RESULT The test expired or was cancelled. The previous mode was restored.");
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task ConfirmationProcessedAfterDeadlineRestoresMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.SetClock(TimeSpan.FromSeconds(16));
        environment.Send("CONFIRM");
        await environment.Expect("RESULT ");
        await run;
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task FailedApplyRestoresPreviousMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.FailApply();
        await environment.Expect("RESULT ");
        await run;
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task MismatchedApplyRestoresPreviousMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Before);
        await environment.Expect("RESULT ");
        await run;
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task SameWindowsLabelWithWrongSignalTimingIsNotApplied()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(FractionalGame);
        await environment.Expect("RESULT The requested mode did not become active.");
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task SuccessfulRecoveryWithWrongSignalTimingIsNotReportedAsRestored()
    {
        var environment = new FakeEnvironment { RecoveryReadback = Before with { Timing = FractionalGame.Timing } };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.Advance(TimeSpan.FromSeconds(15));
        await environment.Expect("RESULT The test expired or was cancelled. Recovery did not restore the previous mode");
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DelayedApplyIsStoppedBeforeRecovery(bool exitRacesKill)
    {
        var environment = new FakeEnvironment { ApplyExitsDuringKill = exitRacesKill };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.Advance(TimeSpan.FromSeconds(15));
        var restore = await environment.ExpectRestore();
        Assert.IsTrue(restore.ApplyExited);
        await environment.Expect("RESULT The test expired or was cancelled. The previous mode was restored.");
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(environment.ApplyKilled);
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task ChangedPrimaryDoesNotApplyRecoveryToAnotherDisplay()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.LoseDisplay();
        environment.Advance(TimeSpan.FromSeconds(15));
        await environment.Expect("RESULT The original primary display is unavailable");
        await run;
        CollectionAssert.AreEqual(new[] { Game }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task StuckApplyDoesNotDelayRecoveryOrWinAfterLateCompletion()
    {
        var blockedResult = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var environment = new FakeEnvironment { IgnoreApplyKill = true, IgnoreRestoreKill = true, ResultSend = blockedResult.Task };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        try
        {
            await environment.Expect("START ");
            environment.SetMode(Game);
            var deadline = TimeSpan.FromSeconds(15);
            environment.Advance(deadline);
            var provisional = await environment.ExpectRestore();
            Assert.AreEqual((Before, deadline, false), provisional);
            Assert.AreEqual(Before, environment.CurrentMode());
            Assert.IsTrue(environment.ApplyKilled);
            await environment.Expect("RESULT The test process has not exited. Recovery cannot be verified; check display settings.");
            environment.AssertNoMessage();
            Assert.IsFalse(run.IsCompleted);

            environment.CompleteApply(Game);
            var final = await environment.ExpectRestore();
            Assert.AreEqual(Before, final.Mode);
            Assert.IsTrue(final.ApplyExited);
            Assert.IsFalse(run.IsCompleted, "The provisional command has not exited.");
            environment.CompleteRestore();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(Before, environment.CurrentMode());
            CollectionAssert.AreEqual(new[] { Game, Before, Before }, environment.Started.ToArray());
            environment.AssertNoMessage();
        }
        finally
        {
            if (!environment.ApplyExited) environment.CompleteApply(Game);
            environment.CompleteRestore();
            blockedResult.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnobservableApplyExitDoesNotCertifyRecovery(bool cancelled)
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.SetMode(Game);
        environment.LoseApplyExit(cancelled);
        await environment.Expect("RESULT The test process has not exited. Recovery cannot be verified; check display settings.");
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
        environment.AssertNoMessage();
    }

    [TestMethod]
    public async Task TestWaitsForUnstoppableRecoveryBeforeReleasingWorker()
    {
        var environment = new FakeEnvironment { IgnoreRestoreKill = true };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        try
        {
            await environment.Expect("START ");
            environment.CompleteApply(Game);
            await environment.Expect("APPLIED");
            await environment.ExpectDelayAt(TimeSpan.FromSeconds(15));
            environment.Advance(TimeSpan.FromSeconds(15));
            await environment.ExpectRestore();
            await environment.ExpectDelayAt(TimeSpan.FromSeconds(25));
            environment.Advance(TimeSpan.FromSeconds(25));
            await environment.Expect("RESULT The test expired or was cancelled. The recovery command timed out; check display settings.");
            Assert.IsTrue(environment.RestoreKilled);
            Assert.IsFalse(run.IsCompleted);
        }
        finally
        {
            if (!environment.ApplyExited) environment.CompleteApply(Game);
            environment.CompleteRestore();
            environment.Advance(TimeSpan.FromSeconds(25));
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task DisconnectedConfiguratorRestoresMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.Disconnect();
        await run;
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    private sealed class FakeEnvironment : ResolutionTest.IEnvironment
    {
        private readonly Channel<string> incoming = Channel.CreateUnbounded<string>();
        private readonly Channel<string> outgoing = Channel.CreateUnbounded<string>();
        private readonly Channel<(DisplayMode Mode, TimeSpan Time, bool ApplyExited)> restores =
            Channel.CreateUnbounded<(DisplayMode, TimeSpan, bool)>();
        private readonly Channel<TimeSpan> reportedDeadlines = Channel.CreateUnbounded<TimeSpan>();
        private readonly Lock clock = new();
        private readonly List<(TimeSpan Due, TaskCompletionSource Signal)> delays = [];
        private TimeSpan now;
        private readonly FakeProcess apply = new();
        private readonly FakeProcess firstRestore = new();
        private DisplayMode? current = Before;
        public List<DisplayMode> Started { get; } = [];
        public bool ApplyKilled => apply.Killed;
        public bool ApplyExited => apply.Exit.IsCompletedSuccessfully;
        public bool RestoreKilled => firstRestore.Killed;
        public bool HasStartedRestore => restores.Reader.TryPeek(out _);
        public Task<string?>? PendingReceive { get; private set; }
        public bool ApplyExitsDuringKill { set => apply.ThrowAfterKill = value; }
        public bool IgnoreApplyKill { set => apply.IgnoreKill = value; }
        public bool IgnoreRestoreKill { set => firstRestore.IgnoreKill = value; }
        public DisplayMode? RecoveryReadback { get; init; }
        public Task ResultSend { get; init; } = Task.CompletedTask;
        public TimeSpan Now { get { lock (clock) return now; } }

        public Task Delay(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero) return Task.CompletedTask;
            lock (clock)
            {
                var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var due = now + duration;
                delays.Add((due, signal));
                reportedDeadlines.Writer.TryWrite(due);
                return signal.Task;
            }
        }
        public ResolutionTest.IDisplayProcess Start(DisplayMode mode)
        {
            Started.Add(mode);
            if (Started.Count == 1) return apply;
            var restore = Started.Count == 2 ? firstRestore : new FakeProcess();
            current = RecoveryReadback ?? mode;
            if (!restore.IgnoreKill) restore.Complete(0);
            restores.Writer.TryWrite((mode, Now, ApplyExited));
            return restore;
        }
        public DisplayMode? CurrentMode() => current;
        public Task<string?> ReceiveAsync() => PendingReceive = ReadMessageAsync();
        private async Task<string?> ReadMessageAsync() => await incoming.Reader.WaitToReadAsync() ? await incoming.Reader.ReadAsync() : null;
        public Task SendAsync(string message)
        {
            outgoing.Writer.TryWrite(message);
            return message.StartsWith("RESULT ", StringComparison.Ordinal) ? ResultSend : Task.CompletedTask;
        }
        public void CompleteApply(DisplayMode mode) { current = mode; apply.Complete(0); }
        public void FailApply() => apply.Complete(1);
        public void LoseApplyExit(bool cancelled) => apply.LoseExit(cancelled);
        public void LoseDisplay() => current = null;
        public void SetMode(DisplayMode mode) => current = mode;
        public void CompleteRestore() => firstRestore.Complete(0);
        public void Advance(TimeSpan time)
        {
            lock (clock)
            {
                now = time;
                for (int i = delays.Count - 1; i >= 0; i--)
                {
                    if (delays[i].Due > now) continue;
                    delays[i].Signal.SetResult();
                    delays.RemoveAt(i);
                }
            }
        }

        public void SetClock(TimeSpan time) { lock (clock) now = time; }
        public void Send(string message) => incoming.Writer.TryWrite(message);
        public void Disconnect() => incoming.Writer.TryComplete();
        public void AssertNoMessage() => Assert.IsFalse(outgoing.Reader.TryPeek(out var message), $"Unexpected message: {message}");
        public async Task<(DisplayMode Mode, TimeSpan Time, bool ApplyExited)> ExpectRestore()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await restores.Reader.ReadAsync(timeout.Token);
        }

        public async Task ExpectDelayAt(TimeSpan expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.AreEqual(expected, await reportedDeadlines.Reader.ReadAsync(timeout.Token));
        }

        public async Task Expect(string prefix)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            StringAssert.StartsWith(await outgoing.Reader.ReadAsync(timeout.Token), prefix);
        }
    }

    private sealed class FakeProcess : ResolutionTest.IDisplayProcess
    {
        private readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Exit => exit.Task;
        public bool Killed { get; private set; }
        public bool IgnoreKill { get; set; }
        public bool ThrowAfterKill { get; set; }
        public void Complete(int code) => exit.TrySetResult(code);
        public void LoseExit(bool cancelled)
        {
            if (cancelled) exit.TrySetCanceled();
            else exit.TrySetException(new InvalidOperationException("Exit observation failed."));
        }
        public void Kill()
        {
            Killed = true;
            if (!IgnoreKill) Complete(-1);
            if (ThrowAfterKill) throw new InvalidOperationException("The process has already exited.");
        }
        public void Dispose() { }
    }
}
