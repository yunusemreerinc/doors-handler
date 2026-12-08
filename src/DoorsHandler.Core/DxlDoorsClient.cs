using DoorsHandler.Core.Dxl;

namespace DoorsHandler.Core;

/// <summary><see cref="IDoorsClient"/> that talks to DOORS by running DXL through an <see cref="IDxlExecutor"/>.</summary>
public sealed class DxlDoorsClient : IDoorsClient
{
    /// <summary>Default time to wait for DOORS to start and for the user to log in.</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMinutes(2);

    private readonly IDxlExecutor _executor;
    private FigureApiSupport? _figureSupport;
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
    /// Connects to DOORS. When Windows has to start DOORS, it hands over the DOORS object before
    /// DOORS has finished starting and before the user has logged in. Until then DOORS rejects
    /// scripts ("busy") or returns nothing, so those answers are retried until DOORS is ready or
    /// <see cref="ConnectTimeout"/> runs out. Any other failure (e.g. DOORS was closed) ends at once.
    /// </summary>
    public async Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        DoorsException? notReady = null;
        while (true)
        {
            var remaining = ConnectTimeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw ConnectTimedOut(notReady, null);
            }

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

            var left = ConnectTimeout - elapsed.Elapsed;
            var pause = left < StartupRetryDelay ? left : StartupRetryDelay;
            if (pause > TimeSpan.Zero)
            {
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>What a DOORS client that is still starting or showing its login window answers.</summary>
    private static bool IsStillStarting(DoorsException ex) =>
        ex.Kind is DoorsErrorKind.Busy or DoorsErrorKind.ScriptFailed;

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

    private void EnsureConnected()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsConnected)
        {
            throw new InvalidOperationException("Connect to DOORS first.");
        }
    }

    /// <summary>Runs a script without a timeout (the user can cancel); marks the client disconnected if DOORS went away.</summary>
    private async Task<string> RunAsync(string dxl, CancellationToken cancellationToken)
    {
        try
        {
            return await Send(dxl, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DoorsException ex) when (ex.Kind == DoorsErrorKind.ConnectionLost)
        {
            IsConnected = false;
            throw;
        }
    }

    /// <summary>Every script goes through here, so each one starts with the current run-limit pragma.</summary>
    private Task<string> Send(string dxl, CancellationToken cancellationToken) =>
        _executor.ExecuteAsync(DxlScripts.WithRunLimit(dxl, ExecutionCycleLimit), cancellationToken);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsConnected = false;
        _executor.Dispose();
    }
}
