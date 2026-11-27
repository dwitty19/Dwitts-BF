using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RbxMultiGui;

// Per-client resource tuning: CPU priority and window placement.
public static class ProcessTuner
{

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    const int SwRestore = 9;

    public static void SetLowPriority(Process p, bool low) =>
        p.PriorityClass = low ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;

    // Zero until the client has created its window.
    public static IntPtr WindowOf(Process p)
    {
        try
        {
            p.Refresh();
            IntPtr h = p.MainWindowHandle;
            return h != IntPtr.Zero && IsWindowVisible(h) ? h : IntPtr.Zero;
        }
        catch (InvalidOperationException) { return IntPtr.Zero; }
    }

    public static (int Width, int Height) ScreenSize() => (GetSystemMetrics(0), GetSystemMetrics(1));

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    // Actual size, which can be larger than what was asked for: Roblox enforces a minimum window size.
    public static (int Width, int Height) SizeOf(IntPtr hwnd) =>
        GetWindowRect(hwnd, out var r) ? (r.Right - r.Left, r.Bottom - r.Top) : (0, 0);

    public static void Place(IntPtr hwnd, int x, int y, int w, int h)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        if (!SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SwpNoZOrder | SwpNoActivate))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
