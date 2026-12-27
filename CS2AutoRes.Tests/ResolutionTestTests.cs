using System.Threading.Channels;

namespace CS2AutoRes.Tests;

[TestClass]
public sealed class ResolutionTestTests
{
    private static readonly DisplayMode Before = new(1920, 1080, 60, 32, 0);
    private static readonly DisplayMode Game = new(1440, 1080, 60, 32, 0);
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
        public TimeSpan Now { get; private set; }
        public Task Delay(TimeSpan duration) => expired.Task;
        public ResolutionTest.IDisplayProcess Start(DisplayMode mode)
        {
            Started.Add(mode);
            if (Started.Count == 1) return apply;
            current = mode;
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
        public async Task Expect(string prefix) => Assert.IsTrue((await outgoing.Reader.ReadAsync()).StartsWith(prefix, StringComparison.Ordinal));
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
