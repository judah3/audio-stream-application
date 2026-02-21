using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AudioStreamingApp.Models;

namespace AudioStreamingApp.Services;

public sealed class ProcessEnumerationService
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public IReadOnlyList<ProcessItem> GetVisibleWindowProcesses()
    {
        var items = new Dictionary<int, ProcessItem>();

        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            var length = GetWindowTextLength(hWnd);
            if (length == 0)
            {
                return true;
            }

            var builder = new StringBuilder(length + 1);
            _ = GetWindowText(hWnd, builder, builder.Capacity);
            var title = builder.ToString().Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0 || items.ContainsKey((int)pid))
            {
                return true;
            }

            try
            {
                var process = Process.GetProcessById((int)pid);
                items[(int)pid] = new ProcessItem
                {
                    ProcessId = (int)pid,
                    ProcessName = process.ProcessName,
                    WindowTitle = title
                };
            }
            catch
            {
                // Process may have exited between window enumeration and lookup.
            }

            return true;
        }, IntPtr.Zero);

        return items.Values
            .OrderBy(item => item.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.WindowTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
