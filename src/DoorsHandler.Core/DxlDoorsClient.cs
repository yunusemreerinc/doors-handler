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

    public DxlDoorsClient(IDxlExecutor executor, TimeSpan? connectTimeout = null)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        ConnectTimeout = connectTimeout ?? DefaultConnectTimeout;
    }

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

    public async Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string raw;
        try
        {
            // A COM call cannot be aborted, so on timeout/cancel we stop waiting for it;
            // the caller disposes this client and a new one is created for the next attempt.
            raw = await Send(DxlScripts.SessionInfo(), cancellationToken)
                .WaitAsync(ConnectTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new DoorsException(
                DoorsErrorKind.Timeout,
                $"DOORS did not respond within {ConnectTimeout.TotalSeconds:0} seconds.",
                ex);
        }

        var info = DxlResultParser.ParseSessionInfo(raw);
        IsConnected = true;
        return info;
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
