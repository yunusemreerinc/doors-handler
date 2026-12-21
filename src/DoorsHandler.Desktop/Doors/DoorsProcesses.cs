using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DoorsHandler.Desktop.Doors;

/// <summary>
/// Looks at the DOORS client processes of the current Windows session without talking to them:
/// how many are running and whether one shows its main window (it does once the user has logged in).
/// Also attaches to a DOORS that has registered itself as running, which never starts DOORS.
/// </summary>
internal static class DoorsProcesses
{
    /// <summary>Process name of the DOORS Classic client (doors.exe).</summary>
    public const string ProcessName = "doors";

    private const int GwlStyle = -16;
    private const uint GwOwner = 4;
    private const long WsCaption = 0x00C00000;
    private const long WsMaximizeBox = 0x00010000;
    private const int MkEUnavailable = unchecked((int)0x800401E3);

    /// <summary>Smallest size of a window that counts as a main window (the login dialog is smaller and not resizable).</summary>
    private const int MinMainWindowWidth = 400;
    private const int MinMainWindowHeight = 300;

    public static int CountRunning()
    {
        var processes = SessionProcesses();
        try
        {
            return processes.Count;
        }
        finally
        {
            processes.ForEach(p => p.Dispose());
        }
    }

    /// <summary>
    /// True when a DOORS process has a visible top-level window with a title bar and a maximize box
    /// (e.g. the DOORS database explorer). Splash screens and the login dialog have neither.
    /// </summary>
    public static bool AnyShowsMainWindow()
    {
        var processes = SessionProcesses();
        try
        {
            if (processes.Count == 0) return false;
            var ids = processes.Select(p => (uint)p.Id).ToHashSet();
            var found = false;
            EnumWindows((hwnd, _) =>
            {
                if (IsMainWindow(hwnd, ids))
                {
                    found = true;
                    return false; // stop enumerating
                }

                return true;
            }, IntPtr.Zero);
            return found;
        }
        finally
        {
            processes.ForEach(p => p.Dispose());
        }
    }

    /// <summary>
    /// Returns the DOORS automation object registered in Windows' Running Object Table, or null when
    /// no running DOORS has registered (yet). Never starts DOORS.
    /// </summary>
    public static object? GetRunningAutomationObject(string progId)
    {
        var hr = CLSIDFromProgID(progId, out var clsid);
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        hr = GetActiveObject(ref clsid, IntPtr.Zero, out var instance);
        if (hr == MkEUnavailable)
        {
            return null;
        }

        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        return instance;
    }

    private static List<Process> SessionProcesses()
    {
        using var current = Process.GetCurrentProcess();
        var sessionId = current.SessionId;
        var result = new List<Process>();
        foreach (var process in Process.GetProcessesByName(ProcessName))
        {
            bool sameSession;
            try
            {
                sameSession = process.SessionId == sessionId && !process.HasExited;
            }
            catch (Exception)
            {
                // Exited meanwhile or not accessible: not a DOORS we can connect to.
                sameSession = false;
            }

            if (sameSession)
            {
                result.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static bool IsMainWindow(IntPtr hwnd, HashSet<uint> processIds)
    {
        GetWindowThreadProcessId(hwnd, out var processId);
        if (!processIds.Contains(processId) || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero)
        {
            return false;
        }

        var style = GetStyle(hwnd);
        if ((style & WsCaption) != WsCaption || (style & WsMaximizeBox) == 0)
        {
            return false;
        }

        if (IsIconic(hwnd))
        {
            return true; // minimized main window: its size says nothing
        }

        return GetWindowRect(hwnd, out var rect)
            && rect.Right - rect.Left >= MinMainWindowWidth
            && rect.Bottom - rect.Top >= MinMainWindowHeight;
    }

    private static long GetStyle(IntPtr hwnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GwlStyle).ToInt64() : GetWindowLong32(hwnd, GwlStyle);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object? instance);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hwnd, int index);
}
