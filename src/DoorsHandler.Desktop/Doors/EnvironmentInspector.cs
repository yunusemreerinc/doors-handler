using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using DoorsHandler.Core;
using DoorsHandler.Core.Diagnostics;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.Doors;

/// <summary>
/// The Windows side of the diagnostics: this app, the DOORS COM registration and the DOORS
/// processes of this Windows session. Only reads the registry and process information.
/// </summary>
internal sealed class EnvironmentInspector(bool demo) : IEnvironmentInspector
{
    private const string Area = DiagnosticsRunner.EnvironmentArea;

    public IReadOnlyList<DiagnosticResult> Inspect() =>
    [
        App(),
        Safe("DOORS COM registration", ComRegistration),
        Safe("DOORS client processes", Processes),
    ];

    private static DiagnosticResult App()
    {
        var facts = EnvironmentInfo.Describe().Append(new(".NET", RuntimeInformation.FrameworkDescription)).ToList();
        return new(Area, "This app", DiagnosticStatus.Passed,
            $"DOORS Handler {AppInfo.Version}, {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}.",
            string.Join("\n", facts.Select(f => $"{f.Key}: {f.Value}")));
    }

    private DiagnosticResult ComRegistration()
    {
        var clsid = ReadDefault(RegistryHive.ClassesRoot, RegistryView.Default, $@"{ComDxlExecutor.ProgId}\CLSID");
        if (string.IsNullOrWhiteSpace(clsid))
        {
            var (reason, suggestion) = DoorsErrorReport.Explain(DoorsErrorKind.NotInstalled);
            return new(Area, string.Empty, demo ? DiagnosticStatus.Passed : DiagnosticStatus.Failed,
                demo ? "DOORS is not installed here (not needed for demo data)." : reason,
                demo ? string.Empty : suggestion);
        }

        var lines = new List<string> { $"ProgID: {ComDxlExecutor.ProgId}", $"CLSID: {clsid}" };
        string? server = null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            var path = ReadDefault(RegistryHive.ClassesRoot, view, $@"CLSID\{clsid}\LocalServer32");
            var name = view == RegistryView.Registry64 ? "64-bit registry" : "32-bit registry";
            lines.Add($"Server ({name}): {(string.IsNullOrWhiteSpace(path) ? "not registered" : path)}");
            server ??= string.IsNullOrWhiteSpace(path) ? null : path;
        }

        if (server is null)
        {
            return new(Area, string.Empty, DiagnosticStatus.Failed,
                "DOORS.Application is registered, but no DOORS program is registered to start for it. The DOORS installation may be damaged.",
                string.Join("\n", lines));
        }

        var exe = ExecutablePath(server);
        var exists = exe is not null && File.Exists(exe);
        var version = exists ? FileVersionInfo.GetVersionInfo(exe!).FileVersion : null;
        lines.Add($"Program file: {exe ?? "?"}{(exe is not null && !exists ? " (file not found)" : string.Empty)}");
        if (version is not null) lines.Add($"File version: {version}");
        return exe is not null && !exists
            ? new(Area, string.Empty, DiagnosticStatus.Warning, "The registered DOORS program file was not found; Windows may not be able to start DOORS.", string.Join("\n", lines))
            : new(Area, string.Empty, DiagnosticStatus.Passed, $"DOORS is registered{(version is null ? "" : $" (version {version})")}.", string.Join("\n", lines));
    }

    private DiagnosticResult Processes()
    {
        using var current = Process.GetCurrentProcess();
        var lines = new List<string>();
        var count = 0;
        var denied = false;
        foreach (var process in Process.GetProcessesByName(DoorsProcesses.ProcessName))
        {
            using (process)
            {
                int session;
                try
                {
                    session = process.SessionId;
                }
                catch (Exception)
                {
                    continue;
                }

                if (session != current.SessionId) continue;
                count++;
                try
                {
                    var file = process.MainModule?.FileName ?? "?";
                    var version = process.MainModule?.FileVersionInfo.FileVersion;
                    lines.Add($"PID {process.Id}: {file}{(version is null ? "" : $" (version {version})")}");
                }
                catch (Win32Exception)
                {
                    denied = true;
                    lines.Add($"PID {process.Id}: details not accessible");
                }
                catch (InvalidOperationException)
                {
                    lines.Add($"PID {process.Id}: exited");
                }
            }
        }

        if (denied && !Environment.IsPrivilegedProcess)
        {
            var (reason, suggestion) = DoorsErrorReport.Explain(DoorsErrorKind.AccessDenied);
            return new(Area, string.Empty, DiagnosticStatus.Warning,
                "Windows doesn't let this app read the DOORS process; DOORS probably runs as administrator while this app does not.",
                string.Join("\n", lines.Append(string.Empty).Append(reason).Append(suggestion)));
        }

        return count switch
        {
            0 => new(Area, string.Empty, demo ? DiagnosticStatus.Passed : DiagnosticStatus.Warning,
                demo ? "No DOORS client is running (not needed for demo data)." : "No DOORS client is running in this Windows session. Connect starts one.",
                string.Empty),
            1 => new(Area, string.Empty, DiagnosticStatus.Passed, "One DOORS client is running.", string.Join("\n", lines)),
            _ => new(Area, string.Empty, DiagnosticStatus.Warning,
                $"{count} DOORS clients are running. The app connects to the one Windows chooses, which may not be the one you expect; close the others.",
                string.Join("\n", lines)),
        };
    }

    /// <summary>The program path from a LocalServer32 value, which may be quoted and followed by arguments.</summary>
    internal static string? ExecutablePath(string command)
    {
        var value = Environment.ExpandEnvironmentVariables(command.Trim());
        if (value.StartsWith('"'))
        {
            var end = value.IndexOf('"', 1);
            return end > 1 ? value[1..end] : null;
        }

        var exe = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? value[..(exe + 4)] : value;
    }

    private static string? ReadDefault(RegistryHive hive, RegistryView view, string subKey)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(subKey);
        return key?.GetValue(null) as string;
    }

    private static DiagnosticResult Safe(string name, Func<DiagnosticResult> check)
    {
        try
        {
            return check() with { Name = name };
        }
        catch (Exception ex)
        {
            return new(Area, name, DiagnosticStatus.Failed, $"Could not be checked: {ex.Message}", ex.ToString());
        }
    }
}
