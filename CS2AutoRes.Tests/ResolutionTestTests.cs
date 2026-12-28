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
    public async Task ConfirmationAtDeadlineRestoresActualPreviousMode()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.Advance(TimeSpan.FromSeconds(15));
        environment.Send("CONFIRM");
        await environment.Expect("RESULT ");
        await run;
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
    public async Task DelayedApplyIsStoppedBeforeRecovery()
    {
        var environment = new FakeEnvironment();
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.Advance(TimeSpan.FromSeconds(15));
        await environment.Expect("RESULT ");
        await run;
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
    public async Task TestWaitsForUnstoppableApplyBeforeRecovering()
    {
        var environment = new FakeEnvironment { IgnoreApplyKill = true };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.Advance(TimeSpan.FromSeconds(15));
        await environment.Expect("RESULT The test process could not be stopped");
        Assert.IsFalse(run.IsCompleted);
        environment.CompleteApply(Game);
        await run;
        CollectionAssert.AreEqual(new[] { Game, Before }, environment.Started.ToArray());
    }

    [TestMethod]
    public async Task TestWaitsForUnstoppableRecoveryBeforeReleasingWorker()
    {
        var environment = new FakeEnvironment { IgnoreRestoreKill = true };
        var run = ResolutionTest.ExecuteAsync(environment, Game, Before);
        await environment.Expect("START ");
        environment.CompleteApply(Game);
        await environment.Expect("APPLIED");
        environment.Advance(TimeSpan.FromSeconds(15));
        await environment.Expect("RESULT The test expired");
        Assert.IsFalse(run.IsCompleted);
        environment.CompleteRestore();
        await run;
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
        private readonly TaskCompletionSource expired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly FakeProcess apply = new();
        private readonly FakeProcess restore = new();
        private DisplayMode? current = Before;
        public List<DisplayMode> Started { get; } = [];
        public bool ApplyKilled => apply.Killed;
        public bool IgnoreApplyKill { set => apply.IgnoreKill = value; }
        public bool IgnoreRestoreKill { set => restore.IgnoreKill = value; }
        public DisplayMode? RecoveryReadback { get; init; }
        public TimeSpan Now { get; private set; }
        public Task Delay(TimeSpan duration) => expired.Task;
        public ResolutionTest.IDisplayProcess Start(DisplayMode mode)
        {
            Started.Add(mode);
            if (Started.Count == 1) return apply;
            current = RecoveryReadback ?? mode;
            if (!restore.IgnoreKill) restore.Complete(0);
            return restore;
        }
        public DisplayMode? CurrentMode() => current;
        public async Task<string?> ReceiveAsync() => await incoming.Reader.WaitToReadAsync() ? await incoming.Reader.ReadAsync() : null;
        public Task SendAsync(string message) { outgoing.Writer.TryWrite(message); return Task.CompletedTask; }
        public void CompleteApply(DisplayMode mode) { current = mode; apply.Complete(0); }
        public void FailApply() => apply.Complete(1);
        public void LoseDisplay() => current = null;
        public void CompleteRestore() => restore.Complete(0);
        public void Advance(TimeSpan time) { Now = time; if (time >= TimeSpan.FromSeconds(15)) expired.TrySetResult(); }
        public void SetClock(TimeSpan time) => Now = time;
        public void Send(string message) => incoming.Writer.TryWrite(message);
        public void Disconnect() => incoming.Writer.TryComplete();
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
        public void Complete(int code) => exit.TrySetResult(code);
        public void Kill() { Killed = true; if (!IgnoreKill) Complete(-1); }
        public void Dispose() { }
    }
}
