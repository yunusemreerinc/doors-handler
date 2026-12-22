using System.Runtime.InteropServices;
using DoorsHandler.Core;

namespace DoorsHandler.Core.Tests;

public class DoorsErrorClassifierTests
{
    [Theory]
    [InlineData(0x80040154u, true, DoorsErrorKind.NotInstalled)]   // REGDB_E_CLASSNOTREG
    [InlineData(0x80080005u, true, DoorsErrorKind.StartFailed)]    // CO_E_SERVER_EXEC_FAILURE
    [InlineData(0x80070005u, true, DoorsErrorKind.AccessDenied)]   // E_ACCESSDENIED
    [InlineData(0x80070005u, false, DoorsErrorKind.AccessDenied)]
    [InlineData(0x80010001u, false, DoorsErrorKind.Busy)]          // RPC_E_CALL_REJECTED
    [InlineData(0x8001010Au, true, DoorsErrorKind.Busy)]           // RPC_E_SERVERCALL_RETRYLATER
    [InlineData(0x800706BAu, false, DoorsErrorKind.ConnectionLost)] // RPC_S_SERVER_UNAVAILABLE
    [InlineData(0x800706BAu, true, DoorsErrorKind.StartFailed)]    // ...while still starting up
    [InlineData(0x80010108u, false, DoorsErrorKind.ConnectionLost)] // RPC_E_DISCONNECTED
    [InlineData(0x80020009u, false, DoorsErrorKind.ScriptFailed)]  // DISP_E_EXCEPTION from runStr
    [InlineData(0x80004005u, true, DoorsErrorKind.StartFailed)]    // E_FAIL while starting
    public void FromHResult_MapsToExpectedKind(uint hresult, bool duringStartup, DoorsErrorKind expected)
    {
        Assert.Equal(expected, DoorsErrorClassifier.FromHResult(unchecked((int)hresult), duringStartup));
    }

    [Fact]
    public void Explain_GivesReasonAndSuggestionForEveryKind()
    {
        foreach (var kind in Enum.GetValues<DoorsErrorKind>())
        {
            var (reason, suggestion) = DoorsErrorReport.Explain(kind);
            Assert.False(string.IsNullOrWhiteSpace(reason), $"{kind} has no reason");
            Assert.False(string.IsNullOrWhiteSpace(suggestion), $"{kind} has no suggestion");
        }
    }
}

public class DoorsErrorReportTests
{
    private static readonly DateTime When = new(2026, 11, 12, 14, 30, 5);

    [Fact]
    public void Create_ForComFailure_ExplainsReasonAndKeepsTechnicalDetails()
    {
        var com = new COMException("Class not registered", unchecked((int)0x80040154));
        var ex = new DoorsException(DoorsErrorKind.NotInstalled, "'DOORS.Application' is not registered.", com);

        var report = DoorsErrorReport.Create("Could not connect to DOORS", ex,
            [new("Connection type", "IBM DOORS (local client)")], When);

        Assert.Equal("Could not connect to DOORS", report.Title);
        Assert.Equal(DoorsErrorKind.NotInstalled, report.Kind);
        Assert.Contains("DOORS client was not found", report.Reason);
        Assert.Contains("Demo data", report.Suggestion);
        Assert.Contains("2026-11-12 14:30:05", report.Details);
        Assert.Contains("Error kind: NotInstalled", report.Details);
        Assert.Contains("Connection type: IBM DOORS (local client)", report.Details);
        Assert.Contains("HRESULT 0x80040154", report.Details);
        Assert.Contains("Class not registered", report.Details);
    }

    [Fact]
    public void Create_ForRootNotFound_UsesSpecificMessageAsReason()
    {
        var ex = new DoorsException(DoorsErrorKind.RootNotFound, "Folder or project '/Missing' was not found in DOORS.");

        var report = DoorsErrorReport.Create("Could not list modules", ex, occurredAt: When);

        Assert.Contains("/Missing", report.Reason);
    }

    [Fact]
    public void Create_ForUnexpectedException_IncludesItsMessage()
    {
        var report = DoorsErrorReport.Create("Could not connect to DOORS", new InvalidCastException("boom"), occurredAt: When);

        Assert.Equal(DoorsErrorKind.Unknown, report.Kind);
        Assert.Contains("boom", report.Reason);
        Assert.Contains("InvalidCastException", report.Details);
    }

    [Fact]
    public void ToClipboardText_ContainsAllSections()
    {
        var report = DoorsErrorReport.Create("Title",
            new DoorsException(DoorsErrorKind.Busy, "busy"), occurredAt: When);

        var text = report.ToClipboardText();

        Assert.StartsWith("Title", text);
        Assert.Contains("Reason: " + report.Reason, text);
        Assert.Contains("What you can do: " + report.Suggestion, text);
        Assert.Contains(report.Details, text);
    }
}

public class DxlDoorsClientErrorTests
{
    private sealed class HangingExecutor : IDxlExecutor
    {
        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default) =>
            new TaskCompletionSource<string>().Task; // never completes, like a DOORS login window left open

        public void Dispose() { }
    }

    private sealed class ThrowingExecutor(Exception exception) : IDxlExecutor
    {
        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(exception);

        public void Dispose() { }
    }

    [Fact]
    public async Task Connect_WhenDoorsDoesNotAnswer_FailsWithTimeout()
    {
        using var client = new DxlDoorsClient(new HangingExecutor(), TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.Timeout, ex.Kind);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Connect_CanBeCancelledWhileWaiting()
    {
        using var client = new DxlDoorsClient(new HangingExecutor());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(cts.Token));
    }

    [Fact]
    public async Task Connect_PassesExecutorErrorsThrough()
    {
        var failure = new DoorsException(DoorsErrorKind.AccessDenied, "denied");
        using var client = new DxlDoorsClient(new ThrowingExecutor(failure));

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Same(failure, ex);
    }

    [Fact]
    public async Task Connect_WhenDoorsNeverAnswers_TimesOutWithItsLastAnswer()
    {
        // An empty answer is what a DOORS that is still starting returns, so it is retried until the timeout.
        using var client = new DxlDoorsClient(new EmptyExecutor(), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.Timeout, ex.Kind);
        Assert.Contains("empty response", ex.Message);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Connect_WhileDoorsStartsUp_RetriesUntilTheUserHasLoggedIn()
    {
        // Windows hands over a freshly started DOORS before it is ready: busy, then empty, then ready.
        var executor = new SequenceExecutor(
            () => Task.FromException<string>(new DoorsException(DoorsErrorKind.Busy, "login window open")),
            () => Task.FromResult(string.Empty),
            () => Task.FromResult("OK\nS\tjdoe\tdb\t9.7\n"));
        var messages = new List<string>();
        using var client = new DxlDoorsClient(executor, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(10))
        {
            ConnectProgress = new SynchronousProgress(messages.Add),
        };

        var session = await client.ConnectAsync();

        Assert.Equal("jdoe", session.UserName);
        Assert.True(client.IsConnected);
        Assert.Equal(3, executor.Calls);
        Assert.Contains("Log in to DOORS", Assert.Single(messages)); // reported once, not per attempt
    }

    [Fact]
    public async Task Connect_WhenDoorsIsClosedDuringStartup_FailsAtOnce()
    {
        var executor = new SequenceExecutor(
            () => Task.FromException<string>(new DoorsException(DoorsErrorKind.ConnectionLost, "closed")));
        using var client = new DxlDoorsClient(executor, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(10));

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.ConnectionLost, ex.Kind);
        Assert.Equal(1, executor.Calls);
    }

    [Fact]
    public async Task Connect_CanBeCancelledWhileWaitingForLogin()
    {
        using var client = new DxlDoorsClient(new BusyExecutor(), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(20));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(cts.Token));
    }

    [Fact]
    public async Task List_WhenConnectionIsLost_MarksClientDisconnected()
    {
        var executor = new SequenceExecutor(
            () => Task.FromResult("OK\nS\tu\tdb\t9.7\n"),
            () => Task.FromException<string>(new DoorsException(DoorsErrorKind.ConnectionLost, "gone")));
        using var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ListItemsAsync("/", true));

        Assert.Equal(DoorsErrorKind.ConnectionLost, ex.Kind);
        Assert.False(client.IsConnected);
    }

    // --- Waiting for login on DOORS installations where starting DOORS fails until the user has logged in ---

    private static DoorsException StartFailed(string message = "start failed") => new(DoorsErrorKind.StartFailed, message);

    private static DxlDoorsClient LoginClient(FakeDoorsComputer doors, List<string>? messages = null, int timeoutMs = 10_000) =>
        new(doors, TimeSpan.FromMilliseconds(timeoutMs), TimeSpan.FromMilliseconds(5))
        {
            DoorsAppearTimeout = TimeSpan.FromMilliseconds(100),
            MainWindowSettleTime = TimeSpan.FromMilliseconds(50),
            ConnectProgress = messages is null ? null : new SynchronousProgress(messages.Add),
        };

    private const string Ready = "OK\nS\tjdoe\tdb\t9.7\n";

    [Fact]
    public async Task Connect_WhenStartFailsDuringLogin_AttachesToTheRunningDoorsWithoutStartingAnother()
    {
        var doors = new FakeDoorsComputer { Clients = 1 };
        doors.OnCall = attempt => attempt.Number < 4 ? throw StartFailed() : Ready;
        var messages = new List<string>();
        using var client = LoginClient(doors, messages);

        var session = await client.ConnectAsync();

        Assert.Equal("jdoe", session.UserName);
        // Only the very first attempt may start DOORS; the rest only attach to the running one.
        Assert.Equal([true, false, false, false], doors.Attempts.Select(a => a.MayStartDoors));
        Assert.Contains("Log in to DOORS", Assert.Single(messages));
        Assert.True(doors.AllowStartingDoors); // restored for later calls
    }

    [Fact]
    public async Task Connect_WhenDoorsNeverRegistersAsRunning_AsksAgainOnlyAfterLogin()
    {
        var doors = new FakeDoorsComputer { Clients = 1 };
        doors.OnCall = attempt =>
        {
            if (attempt.Number == 5) doors.MainWindow = true; // the user has logged in
            return attempt.MayStartDoors && attempt.MainWindowShown ? Ready : throw StartFailed();
        };
        using var client = LoginClient(doors);

        await client.ConnectAsync();

        var launches = doors.Attempts.Where(a => a.MayStartDoors).ToList();
        Assert.Equal(2, launches.Count); // the initial one and one after login
        Assert.True(launches[1].MainWindowShown);
        Assert.True(doors.Attempts.Count > 5);
    }

    [Fact]
    public async Task Connect_WhenAskingAgainStartsASecondDoors_StopsAndSaysSo()
    {
        var doors = new FakeDoorsComputer { Clients = 1, MainWindow = true };
        doors.OnCall = attempt =>
        {
            if (attempt.MayStartDoors && attempt.Number > 1) doors.Clients++;
            throw StartFailed();
        };
        using var client = LoginClient(doors);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.SecondDoorsStarted, ex.Kind);
        Assert.Equal(2, doors.Attempts.Count(a => a.MayStartDoors));
        Assert.True(doors.AllowStartingDoors);
    }

    [Fact]
    public async Task Connect_WithMoreThanOneDoorsRunning_NeverStartsAnother()
    {
        var doors = new FakeDoorsComputer { Clients = 2, MainWindow = true };
        doors.OnCall = _ => throw StartFailed();
        using var client = LoginClient(doors, timeoutMs: 300);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.Timeout, ex.Kind);
        Assert.Equal(1, doors.Attempts.Count(a => a.MayStartDoors));
    }

    [Fact]
    public async Task Connect_WhenNoDoorsAppears_ReportsWhyStartingFailed()
    {
        var doors = new FakeDoorsComputer { Clients = 0 };
        doors.OnCall = attempt => throw StartFailed($"attempt {attempt.Number}");
        using var client = LoginClient(doors);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.StartFailed, ex.Kind);
        Assert.Equal("attempt 1", ex.Message);
    }

    [Fact]
    public async Task Connect_WhenDoorsIsClosedBeforeLogin_FailsWithConnectionLost()
    {
        var doors = new FakeDoorsComputer { Clients = 1 };
        doors.OnCall = attempt =>
        {
            if (attempt.Number == 3) doors.Clients = 0;
            throw StartFailed();
        };
        using var client = LoginClient(doors);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.ConnectionLost, ex.Kind);
        Assert.Contains("closed before", ex.Message);
    }

    [Fact]
    public async Task Connect_WhenConnectionIsLostAndNoDoorsRuns_FailsAtOnce()
    {
        var doors = new FakeDoorsComputer { Clients = 0 };
        doors.OnCall = _ => throw new DoorsException(DoorsErrorKind.ConnectionLost, "closed");
        using var client = LoginClient(doors);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ConnectAsync());

        Assert.Equal(DoorsErrorKind.ConnectionLost, ex.Kind);
        Assert.Single(doors.Attempts);
    }

    [Fact]
    public async Task Connect_WhenConnectionIsLostWhileDoorsRuns_WaitsForLogin()
    {
        var doors = new FakeDoorsComputer { Clients = 1 };
        doors.OnCall = attempt => attempt.Number == 1
            ? throw new DoorsException(DoorsErrorKind.ConnectionLost, "launcher exited")
            : attempt.Number < 3 ? throw StartFailed() : Ready;
        using var client = LoginClient(doors);

        await client.ConnectAsync();

        Assert.Equal([true, false, false], doors.Attempts.Select(a => a.MayStartDoors));
    }

    [Fact]
    public async Task Connect_CanBeCancelledWhileWaitingForLoginToRunningDoors()
    {
        var doors = new FakeDoorsComputer { Clients = 1 };
        doors.OnCall = _ => throw StartFailed();
        using var client = LoginClient(doors);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(cts.Token));
        Assert.True(doors.AllowStartingDoors);
    }

    private sealed record Attempt(int Number, bool MayStartDoors, bool MainWindowShown);

    /// <summary>Simulated computer with DOORS processes; <see cref="OnCall"/> answers each attempt.</summary>
    private sealed class FakeDoorsComputer : IDxlExecutor, IDoorsStartupControl
    {
        public int Clients { get; set; }
        public bool MainWindow { get; set; }
        public bool AllowStartingDoors { get; set; } = true;
        public Func<Attempt, string> OnCall { get; set; } = _ => Ready;
        public List<Attempt> Attempts { get; } = [];

        public int CountRunningClients() => Clients;

        public bool ClientShowsMainWindow() => MainWindow;

        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default)
        {
            var attempt = new Attempt(Attempts.Count + 1, AllowStartingDoors, MainWindow);
            Attempts.Add(attempt);
            try
            {
                return Task.FromResult(OnCall(attempt));
            }
            catch (Exception ex)
            {
                return Task.FromException<string>(ex);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class SequenceExecutor(params Func<Task<string>>[] steps) : IDxlExecutor
    {
        private readonly Queue<Func<Task<string>>> _steps = new(steps);
        public int Calls { get; private set; }

        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default)
        {
            Calls++;
            return _steps.Dequeue()();
        }

        public void Dispose() { }
    }

    private sealed class BusyExecutor : IDxlExecutor
    {
        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(new DoorsException(DoorsErrorKind.Busy, "login window open"));

        public void Dispose() { }
    }

    private sealed class SynchronousProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed class EmptyExecutor : IDxlExecutor
    {
        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty); // what runStr returns when DOORS rejected the DXL

        public void Dispose() { }
    }
}
