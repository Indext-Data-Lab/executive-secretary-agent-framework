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
    private const int SW_SHOW = 5;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;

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
                // If the app is hidden to tray (WPF Hide()), SW_RESTORE may not show it.
                ShowWindow(hWnd, SW_SHOW);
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
        IntPtr best = IntPtr.Zero;
        int bestScore = int.MinValue;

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

                // Prefer real app window over splash/tool windows.
                long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                bool isTool = (exStyle & WS_EX_TOOLWINDOW) != 0;
                bool isApp = (exStyle & WS_EX_APPWINDOW) != 0;
                bool isVisible = IsWindowVisible(hWnd);
                bool titleMatch = title.Contains("Indext Stealth", StringComparison.OrdinalIgnoreCase) ||
                                  title.Contains("Indext", StringComparison.OrdinalIgnoreCase);

                int score = 0;
                if (titleMatch) score += 50;
                if (isVisible) score += 20;
                if (isApp) score += 10;
                if (isTool) score -= 40;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = hWnd;
                }
                return true;
            },
            IntPtr.Zero);

        return best;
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
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);
}
