using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Indext.Stealth.Launcher;

/// <summary>
/// When a second process starts, finds the first instance's main window and brings it to the foreground.
/// </summary>
internal static class SingleInstanceActivator
{
    private const int SW_RESTORE = 9;

    public static void TryActivateExisting()
    {
        var current = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(current.ProcessName))
        {
            if (p.Id == current.Id)
                continue;
            try
            {
                IntPtr hWnd = FindBestWindow(p.Id);
                if (hWnd == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero)
                    hWnd = p.MainWindowHandle;

                if (hWnd == IntPtr.Zero)
                    continue;

                // Allow this process to steal focus when user explicitly launched a second instance
                AllowSetForegroundWindow(unchecked((uint)-1));

                ShowWindow(hWnd, SW_RESTORE);
                SetForegroundWindow(hWnd);
                return;
            }
            catch
            {
                // ignore and try next
            }
        }
    }

    private static IntPtr FindBestWindow(int processId)
    {
        IntPtr matchTitle = IntPtr.Zero;
        IntPtr fallback = IntPtr.Zero;

        EnumWindows(
            (hWnd, _) =>
            {
                if (!IsWindow(hWnd))
                    return true;
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid != processId)
                    return true;
                if (GetParent(hWnd) != IntPtr.Zero)
                    return true;

                int len = GetWindowTextLength(hWnd);
                if (len <= 0)
                    return true;

                var sb = new StringBuilder(len + 1);
                _ = GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (title.Contains("Indext Stealth", StringComparison.OrdinalIgnoreCase))
                {
                    matchTitle = hWnd;
                    return false;
                }

                if (fallback == IntPtr.Zero)
                    fallback = hWnd;
                return true;
            },
            IntPtr.Zero);

        return matchTitle != IntPtr.Zero ? matchTitle : fallback;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);
}
