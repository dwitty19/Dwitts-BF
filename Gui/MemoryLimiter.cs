using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RbxMultiGui;

// Caps how much physical RAM one process may keep resident (its working set).
// Pages above the cap are pushed to the standby list / pagefile, so a lower cap trades RAM for disk traffic.
public static class MemoryLimiter
{
    // Flag values from the SetProcessWorkingSetSizeEx documentation.
    const uint HardMinDisable = 0x2;
    const uint HardMaxEnable = 0x4;
    const uint HardMaxDisable = 0x8;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessWorkingSetSizeEx(IntPtr process, UIntPtr min, UIntPtr max, uint flags);

    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool EmptyWorkingSet(IntPtr process);

    public const int MinMb = 512;
    public const int MaxMb = 6144;

    // maxMb <= 0 removes the hard cap.
    public static void SetLimit(Process p, int maxMb)
    {
        bool ok;
        if (maxMb <= 0)
        {
            // Back to the default soft range with both hard limits off.
            ok = SetProcessWorkingSetSizeEx(p.Handle, (UIntPtr)(50UL * 4096), (UIntPtr)(345UL * 4096), HardMinDisable | HardMaxDisable);
        }
        else
        {
            ulong max = (ulong)Math.Clamp(maxMb, MinMb, MaxMb) * 1024UL * 1024UL;
            ok = SetProcessWorkingSetSizeEx(p.Handle, (UIntPtr)(16UL * 1024 * 1024), (UIntPtr)max, HardMinDisable | HardMaxEnable);
        }
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // Clears the process's resident pages right now (they fault back in as the client needs them).
    public static void Trim(Process p)
    {
        if (!EmptyWorkingSet(p.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
