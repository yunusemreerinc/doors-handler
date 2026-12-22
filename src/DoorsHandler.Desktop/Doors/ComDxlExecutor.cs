using System.Runtime.InteropServices;
using DoorsHandler.Core;

namespace DoorsHandler.Desktop.Doors;

/// <summary>
/// Runs DXL in the IBM DOORS (Classic) client through its COM automation server
/// (<c>DOORS.Application</c>): <c>runStr(dxl)</c> executes the script and the
/// <c>result</c> property returns whatever the script passed to <c>oleSetResult</c>.
/// </summary>
/// <remarks>
/// Late binding is used so no DOORS type library or interop assembly is needed at build time.
/// If the DOORS client is not running, Windows starts it and DOORS shows its login dialog.
/// Depending on the installation, the call returns once the user has logged in, or fails while the
/// login window is still open; <see cref="IDoorsStartupControl"/> lets the client wait for the login
/// in the second case without starting another DOORS.
/// Every failure is rethrown as a <see cref="DoorsException"/> whose <see cref="DoorsException.Kind"/>
/// says why it failed, so the UI can explain it to the user.
/// </remarks>
internal sealed class ComDxlExecutor : IDxlExecutor, IDoorsStartupControl
{
    public const string ProgId = "DOORS.Application";

    private readonly StaWorker _worker = new("DOORS COM");
    private object? _doors;
    private bool _disposed;
    private volatile bool _allowStartingDoors = true;

    public bool AllowStartingDoors
    {
        get => _allowStartingDoors;
        set => _allowStartingDoors = value;
    }

    public int CountRunningClients() => DoorsProcesses.CountRunning();

    public bool ClientShowsMainWindow() => DoorsProcesses.AnyShowsMainWindow();

    public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _worker.InvokeAsync(() => Run(dxl), cancellationToken);
    }

    private string Run(string dxl)
    {
        _doors ??= AllowStartingDoors ? CreateDoors() : AttachToRunningDoors();
        dynamic doors = _doors;
        try
        {
            doors.runStr(dxl);
            object? result = doors.result;
            return result as string ?? string.Empty;
        }
        catch (Exception ex) when (ex is not DoorsException)
        {
            var kind = DoorsErrorClassifier.FromHResult(ex.HResult, duringStartup: false);
            if (kind == DoorsErrorKind.ConnectionLost)
            {
                Release();
            }

            throw new DoorsException(kind, $"The DOORS command could not be run: {ex.Message}", ex);
        }
    }

    private static object CreateDoors()
    {
        var type = Type.GetTypeFromProgID(ProgId, throwOnError: false)
            ?? throw new DoorsException(
                DoorsErrorKind.NotInstalled,
                $"The '{ProgId}' COM server is not registered on this computer.");

        try
        {
            return Activator.CreateInstance(type)
                ?? throw new DoorsException(DoorsErrorKind.StartFailed, "The DOORS COM object could not be created.");
        }
        catch (Exception ex) when (ex is not DoorsException)
        {
            // Besides COMException, .NET maps some HRESULTs to other exception types
            // (e.g. E_ACCESSDENIED -> UnauthorizedAccessException), so classify by HResult.
            throw new DoorsException(
                DoorsErrorClassifier.FromHResult(ex.HResult, duringStartup: true),
                $"Could not start or connect to the DOORS client: {ex.Message}",
                ex);
        }
    }

    /// <summary>Connects only to a DOORS that has registered itself as running; never starts DOORS.</summary>
    private static object AttachToRunningDoors()
    {
        object? doors;
        try
        {
            doors = DoorsProcesses.GetRunningAutomationObject(ProgId);
        }
        catch (Exception ex) when (ex is not DoorsException)
        {
            throw new DoorsException(
                DoorsErrorClassifier.FromHResult(ex.HResult, duringStartup: true),
                $"Could not connect to the running DOORS client: {ex.Message}",
                ex);
        }

        return doors ?? throw new DoorsException(
            DoorsErrorKind.StartFailed,
            "The running DOORS client does not accept connections yet (it is starting or waiting for login).");
    }

    private void Release()
    {
        if (_doors is not null && Marshal.IsComObject(_doors))
        {
            try
            {
                Marshal.FinalReleaseComObject(_doors);
            }
            catch (Exception)
            {
                // The DOORS process may already be gone; nothing left to release.
            }
        }

        _doors = null;
    }

    /// <summary>
    /// Does not block: if a DOORS call is still running (e.g. waiting for the login window),
    /// the release is queued behind it and the worker thread ends once that call returns.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ = _worker.InvokeAsync(() => { Release(); return true; });
        _worker.Dispose();
    }
}
