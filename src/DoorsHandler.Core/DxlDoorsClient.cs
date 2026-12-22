using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core;

/// <summary><see cref="IDoorsClient"/> that talks to DOORS by running DXL through an <see cref="IDxlExecutor"/>.</summary>
public sealed class DxlDoorsClient : IDoorsClient, IDoorsDiagnostics, IDoorsWriter
{
    /// <summary>Default time to wait for DOORS to start and for the user to log in.</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMinutes(5);

    private readonly IDxlExecutor _executor;
    private FigureApiSupport? _figureSupport;
    private LinkApiSupport? _linkSupport;
    private WriteApiSupport? _writeSupport;
    private bool _disposed;

    /// <summary>Pause between connection attempts while DOORS is still starting or waiting for login.</summary>
    public static readonly TimeSpan DefaultStartupRetryDelay = TimeSpan.FromSeconds(2);

    public DxlDoorsClient(IDxlExecutor executor, TimeSpan? connectTimeout = null, TimeSpan? startupRetryDelay = null)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        ConnectTimeout = connectTimeout ?? DefaultConnectTimeout;
        StartupRetryDelay = startupRetryDelay ?? DefaultStartupRetryDelay;
    }

    public TimeSpan StartupRetryDelay { get; }

    /// <summary>
    /// Receives a message when connecting has to wait for DOORS to finish starting or for the user
    /// to log in. Set it to a <see cref="Progress{T}"/> created on the UI thread.
    /// </summary>
    public IProgress<string>? ConnectProgress { get; set; }

    public TimeSpan ConnectTimeout { get; }

    /// <summary>
    /// DOORS' DXL execution-cycle limit for the scripts this client runs; 0 means no limit, so DOORS
    /// never stops them with its "Continue / Double time / Halt" prompt. Read when each script is
    /// sent, so a change applies from the next script.
    /// </summary>
    public int ExecutionCycleLimit
    {
        get => _executionCycleLimit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _executionCycleLimit = value;
        }
    }

    private int _executionCycleLimit;

    public bool IsConnected { get; private set; }

    /// <summary>
    /// How long to wait for a DOORS process to appear after starting DOORS failed, before giving up.
    /// Only used when the executor implements <see cref="IDoorsStartupControl"/>.
    /// </summary>
    public TimeSpan DoorsAppearTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long the single running DOORS must have shown its main window before the client asks
    /// Windows for DOORS the normal way (which could start DOORS) one more time.
    /// </summary>
    public TimeSpan MainWindowSettleTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Connects to DOORS. When Windows has to start DOORS, it can hand over the DOORS object before
    /// DOORS has finished starting and before the user has logged in. Until then DOORS rejects
    /// scripts ("busy") or returns nothing, so those answers are retried until DOORS is ready or
    /// <see cref="ConnectTimeout"/> runs out.
    /// <para>
    /// Some DOORS installations instead make the start itself fail while the login window is still
    /// open. If the executor implements <see cref="IDoorsStartupControl"/> and a DOORS process is
    /// running, the client then waits for that DOORS without ever starting another one: it only
    /// attaches to a DOORS that is already running, and asks Windows the normal way once more only
    /// when exactly one DOORS is running and has shown its main window (i.e. the user has logged in)
    /// for <see cref="MainWindowSettleTime"/>. If that still starts a second DOORS, it stops with
    /// <see cref="DoorsErrorKind.SecondDoorsStarted"/>.
    /// </para>
    /// Any other failure (e.g. DOORS was closed) ends at once.
    /// </summary>
    public async Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var startup = _executor as IDoorsStartupControl;
        LoginWait? login = null;
        DoorsException? notReady = null;
        try
        {
            while (true)
            {
                var remaining = ConnectTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw ConnectTimedOut(notReady, null);
                }

                // Number of DOORS processes before an attempt that is allowed to start DOORS while
                // waiting for login; null for attempts that may only attach to a running DOORS.
                var clientsBeforeLaunch = login?.PrepareAttempt(elapsed.Elapsed);
                try
                {
                    // A COM call cannot be aborted, so on timeout/cancel we stop waiting for it;
                    // the caller disposes this client and a new one is created for the next attempt.
                    var raw = await Send(DxlScripts.SessionInfo(), cancellationToken)
                        .WaitAsync(remaining, cancellationToken)
                        .ConfigureAwait(false);
                    var info = DxlResultParser.ParseSessionInfo(raw);
                    IsConnected = true;
                    return info;
                }
                catch (TimeoutException ex)
                {
                    login?.ThrowIfSecondDoorsStarted(clientsBeforeLaunch, ex);
                    throw ConnectTimedOut(notReady, ex);
                }
                catch (DoorsException ex) when (IsStillStarting(ex))
                {
                    if (notReady is null)
                    {
                        ConnectProgress?.Report("Waiting for DOORS to finish starting… Log in to DOORS to continue.");
                    }

                    notReady = ex;
                }
                catch (DoorsException ex) when (startup is not null && IsStartFailure(ex))
                {
                    if (login is null)
                    {
                        // Closing DOORS (or cancelling its login) is final; only wait while one is running.
                        if (ex.Kind == DoorsErrorKind.ConnectionLost && startup.CountRunningClients() == 0)
                        {
                            throw;
                        }

                        login = new LoginWait(startup, ex, elapsed.Elapsed, DoorsAppearTimeout, MainWindowSettleTime);
                        ConnectProgress?.Report(
                            "DOORS is starting. Log in to DOORS; DOORS Handler connects as soon as DOORS is ready.");
                    }
                    else
                    {
                        login.ThrowIfSecondDoorsStarted(clientsBeforeLaunch, ex);
                    }

                    notReady = ex;
                }
                finally
                {
                    if (clientsBeforeLaunch is not null)
                    {
                        startup!.AllowStartingDoors = false;
                    }
                }

                var left = ConnectTimeout - elapsed.Elapsed;
                var pause = left < StartupRetryDelay ? left : StartupRetryDelay;
                if (pause > TimeSpan.Zero)
                {
                    await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (startup is not null)
            {
                startup.AllowStartingDoors = true;
            }
        }
    }

    /// <summary>What a DOORS client that is still starting or showing its login window answers.</summary>
    private static bool IsStillStarting(DoorsException ex) =>
        ex.Kind is DoorsErrorKind.Busy or DoorsErrorKind.ScriptFailed;

    /// <summary>What starting DOORS answers on installations that only accept connections after login.</summary>
    private static bool IsStartFailure(DoorsException ex) =>
        ex.Kind is DoorsErrorKind.StartFailed or DoorsErrorKind.ConnectionLost;

    /// <summary>State of waiting for the user to log in to a DOORS that could not be connected to yet.</summary>
    private sealed class LoginWait
    {
        private readonly IDoorsStartupControl _startup;
        private readonly DoorsException _firstError;
        private readonly TimeSpan _since;
        private readonly TimeSpan _appearTimeout;
        private readonly TimeSpan _settleTime;
        private bool _seenClient;
        private TimeSpan? _mainWindowSince;
        private bool _launchTried;

        public LoginWait(IDoorsStartupControl startup, DoorsException firstError, TimeSpan now,
            TimeSpan appearTimeout, TimeSpan settleTime)
        {
            _startup = startup;
            _firstError = firstError;
            _since = now;
            _appearTimeout = appearTimeout;
            _settleTime = settleTime;
            startup.AllowStartingDoors = false;
        }

        /// <summary>
        /// Checks the running DOORS clients before the next attempt. Returns their number when this
        /// attempt may start DOORS (once, after login), otherwise null (attach to a running DOORS only).
        /// </summary>
        public int? PrepareAttempt(TimeSpan now)
        {
            var clients = _startup.CountRunningClients();
            if (clients == 0)
            {
                if (_seenClient)
                {
                    throw new DoorsException(
                        DoorsErrorKind.ConnectionLost,
                        "DOORS was closed before it was ready (for example, its login was cancelled).",
                        _firstError);
                }

                if (now - _since >= _appearTimeout)
                {
                    // DOORS never showed up: report why starting it failed.
                    throw _firstError;
                }

                _mainWindowSince = null;
                return null;
            }

            _seenClient = true;
            if (clients == 1 && _startup.ClientShowsMainWindow())
            {
                _mainWindowSince ??= now;
            }
            else
            {
                _mainWindowSince = null;
            }

            if (_launchTried || _mainWindowSince is not { } shownSince || now - shownSince < _settleTime)
            {
                return null;
            }

            _launchTried = true;
            _startup.AllowStartingDoors = true;
            return clients;
        }

        public void ThrowIfSecondDoorsStarted(int? clientsBeforeLaunch, Exception cause)
        {
            if (clientsBeforeLaunch is { } before && _startup.CountRunningClients() > before)
            {
                throw new DoorsException(
                    DoorsErrorKind.SecondDoorsStarted,
                    "Connecting to DOORS after you logged in started a second DOORS client instead of using the running one.",
                    cause);
            }
        }
    }

    private DoorsException ConnectTimedOut(DoorsException? lastAnswer, Exception? timeout)
    {
        var message = $"DOORS did not become ready within {ConnectTimeout.TotalSeconds:0} seconds.";
        if (lastAnswer is not null)
        {
            message += $" Last answer from DOORS: {lastAnswer.Message}";
        }

        return new DoorsException(DoorsErrorKind.Timeout, message, (Exception?)lastAnswer ?? timeout);
    }

    public async Task<DoorsListing> ListItemsAsync(string rootPath, bool recursive, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        // No timeout: scanning a large database legitimately takes long. The user can cancel.
        var raw = await RunAsync(DxlScripts.ListItems(rootPath, recursive), cancellationToken).ConfigureAwait(false);
        return DxlResultParser.ParseListing(raw);
    }

    public async Task<DoorsModuleContent> ReadModuleAsync(string moduleFullName, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        // No timeout: large modules legitimately take long to read. The user can cancel.
        var raw = await RunAsync(DxlScripts.ReadModule(moduleFullName), cancellationToken).ConfigureAwait(false);
        return DxlResultParser.ParseModuleContent(raw);
    }

    public async Task<DoorsPing> PingAsync(string text, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var raw = await RunAsync(DxlScripts.Ping(text), cancellationToken).ConfigureAwait(false);
        watch.Stop();
        var (session, echo) = DxlResultParser.ParsePing(raw);
        return new DoorsPing(session, echo, watch.Elapsed);
    }

    public async Task<DxlSupport> CheckDxlSupportAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        _figureSupport ??= DxlResultParser.ParseFigureProbe(await RunAsync(FigureScripts.Probe(), cancellationToken).ConfigureAwait(false));
        _linkSupport ??= DxlResultParser.ParseLinkProbe(await RunAsync(LinkScripts.Probe(), cancellationToken).ConfigureAwait(false));
        return new DxlSupport(_figureSupport, _linkSupport);
    }

    public async Task<DoorsBaselineList> ListBaselinesAsync(string moduleFullName, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var raw = await RunAsync(DxlScripts.ListBaselines(moduleFullName), cancellationToken).ConfigureAwait(false);
        return DxlResultParser.ParseBaselines(raw);
    }

    public async Task<DoorsModuleContent> ReadBaselineAsync(string moduleFullName, DoorsBaseline baseline, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var raw = await RunAsync(DxlScripts.ReadModule(moduleFullName, baseline), cancellationToken).ConfigureAwait(false);
        return DxlResultParser.ParseModuleContent(raw);
    }

    public async Task<DoorsFigureExport> ExportFiguresAsync(string moduleFullName, string directory, CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        // Which DXL figure functions exist differs between DOORS versions; ask once per connection.
        _figureSupport ??= DxlResultParser.ParseFigureProbe(await RunAsync(FigureScripts.Probe(), cancellationToken).ConfigureAwait(false));
        if (!_figureSupport.Any)
        {
            throw new DoorsException(DoorsErrorKind.FiguresNotSupported,
                "None of the DXL functions for saving figures compiled in this DOORS client. DOORS reported:"
                + Environment.NewLine + _figureSupport.Details);
        }

        var raw = await RunAsync(FigureScripts.ExportFigures(moduleFullName, directory, _figureSupport), cancellationToken)
            .ConfigureAwait(false);
        return DxlResultParser.ParseFigures(raw);
    }

    public async Task<DoorsModuleLinks> ReadLinksAsync(string moduleFullName, bool openLinkedModules, CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        // Which DXL link functions exist differs between DOORS versions; ask once per connection.
        _linkSupport ??= DxlResultParser.ParseLinkProbe(await RunAsync(LinkScripts.Probe(), cancellationToken).ConfigureAwait(false));
        if (!_linkSupport.Any)
        {
            throw new DoorsException(DoorsErrorKind.LinksNotSupported,
                "None of the DXL functions for reading links compiled in this DOORS client. DOORS reported:"
                + Environment.NewLine + _linkSupport.Details);
        }

        var raw = await RunAsync(LinkScripts.ReadLinks(moduleFullName, _linkSupport, openLinkedModules), cancellationToken)
            .ConfigureAwait(false);
        var links = DxlResultParser.ParseLinks(raw);
        var missing = _linkSupport.Target is null ? "outgoing" : _linkSupport.Source is null ? "incoming" : null;
        return missing is null
            ? links
            : links with { Warnings = [.. links.Warnings, $"This DOORS version can't report {missing} links, so only the other direction was read."] };
    }

    public async Task<WriteApiSupport> CheckWriteSupportAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        return _writeSupport ??= DxlResultParser.ParseWriteProbe(await RunAsync(WriteScripts.Probe(), cancellationToken).ConfigureAwait(false));
    }

    public async Task<string> CreateTestModuleAsync(string folder, string name, CancellationToken cancellationToken = default)
    {
        var support = await CheckWriteSupportAsync(cancellationToken).ConfigureAwait(false);
        if (!support.CreateTestModule) throw WritingNotSupported(support);
        var raw = await RunAsync(WriteScripts.CreateTestModule(folder, name), CancellationToken.None, unlimited: true).ConfigureAwait(false);
        return DxlResultParser.ParseCreatedModule(raw);
    }

    public async Task<ModuleChangeCheck> CheckChangesAsync(
        string moduleFullName, IReadOnlyList<ValueChange> changes, CancellationToken cancellationToken = default)
    {
        var support = await CheckWriteSupportAsync(cancellationToken).ConfigureAwait(false);
        if (!support.CanWrite) throw WritingNotSupported(support);
        var raw = await RunAsync(WriteScripts.CheckChanges(moduleFullName, changes), cancellationToken).ConfigureAwait(false);
        return DxlResultParser.ParseChangeChecks(raw, moduleFullName, changes.Count);
    }

    public async Task<ModuleWriteResult> ApplyChangesAsync(string moduleFullName, IReadOnlyList<ValueChange> changes)
    {
        var support = await CheckWriteSupportAsync().ConfigureAwait(false);
        if (!support.CanWrite) throw WritingNotSupported(support);
        try
        {
            // Never cancelled or stopped by the run limit: "Halt" would leave the module open and half changed.
            var raw = await RunAsync(WriteScripts.ApplyChanges(moduleFullName, changes, support.EditCode!), CancellationToken.None, unlimited: true)
                .ConfigureAwait(false);
            return DxlResultParser.ParseWriteResult(raw, changes.Count);
        }
        catch (DoorsException ex) when (ex.Kind is not (DoorsErrorKind.ModuleNotAccessible or DoorsErrorKind.Busy))
        {
            // Busy: DOORS rejected the script without running it. ModuleNotAccessible: reported by the script
            // before it changed anything. After anything else the module's state isn't known.
            throw new DoorsException(DoorsErrorKind.WriteUnconfirmed,
                $"DOORS did not confirm whether the changes to '{moduleFullName}' were saved: {ex.Message}", ex);
        }
    }

    private static DoorsException WritingNotSupported(WriteApiSupport support) =>
        new(DoorsErrorKind.WritingNotSupported,
            "The scripts for changing values did not compile in this DOORS client. DOORS reported:" + Environment.NewLine + support.Details);

    private void EnsureConnected()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsConnected)
        {
            throw new InvalidOperationException("Connect to DOORS first.");
        }
    }

    /// <summary>Runs a script without a timeout (the user can cancel); marks the client disconnected if DOORS went away.</summary>
    private async Task<string> RunAsync(string dxl, CancellationToken cancellationToken, bool unlimited = false)
    {
        try
        {
            return await Send(dxl, cancellationToken, unlimited).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DoorsException ex) when (ex.Kind == DoorsErrorKind.ConnectionLost)
        {
            IsConnected = false;
            throw;
        }
    }

    /// <summary>Every script goes through here, so each one starts with the current run-limit pragma.</summary>
    private Task<string> Send(string dxl, CancellationToken cancellationToken, bool unlimited = false) =>
        _executor.ExecuteAsync(DxlScripts.WithRunLimit(dxl, unlimited ? 0 : ExecutionCycleLimit), cancellationToken);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsConnected = false;
        _executor.Dispose();
    }
}
