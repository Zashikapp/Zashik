using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zashik.Core;

public readonly record struct RamInfo(double TotalGb, double UsedGb, double FreeGb, uint LoadPercent);

public static class CpuMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    private static ulong _prevIdle;
    private static ulong _prevKernel;
    private static ulong _prevUser;
    private static bool _primed;

    public static void Prime()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _prevIdle = idle.ToUInt64();
            _prevKernel = kernel.ToUInt64();
            _prevUser = user.ToUInt64();
            _primed = true;
        }
    }

    public static int GetCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        ulong curIdle = idle.ToUInt64();
        ulong curKernel = kernel.ToUInt64();
        ulong curUser = user.ToUInt64();

        if (!_primed)
        {
            _prevIdle = curIdle;
            _prevKernel = curKernel;
            _prevUser = curUser;
            _primed = true;
            return 0;
        }

        ulong idleDelta = curIdle >= _prevIdle ? curIdle - _prevIdle : 0;
        ulong kernelDelta = curKernel >= _prevKernel ? curKernel - _prevKernel : 0;
        ulong userDelta = curUser >= _prevUser ? curUser - _prevUser : 0;

        _prevIdle = curIdle;
        _prevKernel = curKernel;
        _prevUser = curUser;

        ulong total = kernelDelta + userDelta;
        if (total == 0) return 0;

        ulong busy = total > idleDelta ? total - idleDelta : 0;
        double pct = (double)busy / total * 100.0;
        return (int)Math.Round(Math.Clamp(pct, 0.0, 100.0));
    }
}

public static class MemoryHelper
{
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int SystemMemoryListInformation = 80;
    private const int MemoryPurgeStandbyList = 4;
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState,
        uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int SystemInformationClass, ref int SystemInformation, int SystemInformationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    public static RamInfo GetRamInfo()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
            return new RamInfo(0, 0, 0, 0);

        const double gb = 1024.0 * 1024.0 * 1024.0;
        double total = mem.ullTotalPhys / gb;
        double free = mem.ullAvailPhys / gb;
        double used = total - free;

        return new RamInfo(total, used, free, mem.dwMemoryLoad);
    }

    public static void TrimSelfMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
    }

    public static bool TrimProcessByPid(int pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try { return EmptyWorkingSet(hProc); }
        catch { return false; }
        finally { CloseHandle(hProc); }
    }

    public static (int Trimmed, int Skipped) TrimBackgroundWorkingSets()
    {
        int trimmed = 0;
        int skipped = 0;
        int myPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == myPid || proc.SessionId == 0) continue;
                if (EmptyWorkingSet(proc.Handle)) trimmed++;
                else skipped++;
            }
            catch { skipped++; }
            finally { proc.Dispose(); }
        }
        return (trimmed, skipped);
    }

    public static bool SetEcoQos(int pid, bool enable)
    {
        IntPtr hProc = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
            };
            return SetProcessInformation(
                hProc, ProcessPowerThrottling, ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { return false; }
        finally { CloseHandle(hProc); }
    }

    private static bool EnablePrivilege(string privilegeName)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            using var current = Process.GetCurrentProcess();
            if (!OpenProcessToken(current.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                return false;

            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            bool ok = AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            return ok && Marshal.GetLastWin32Error() == 0;
        }
        catch { return false; }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    public static (bool Ok, string Message) PurgeStandbyList()
    {
        if (!EnablePrivilege("SeProfileSingleProcessPrivilege"))
            return (false, "Standby purge skipped (Run as Admin required for privilege).");

        int cmd = MemoryPurgeStandbyList;
        int status = NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int));
        if (status == 0)
            return (true, "Standby List purged (NTSTATUS 0x0 — ready cache cleared).");

        return (false, $"Standby purge skipped (NTSTATUS 0x{status:X8}).");
    }

    public static bool SuspendProcessByPid(int pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try { return NtSuspendProcess(hProc) == 0; }
        catch { return false; }
        finally { CloseHandle(hProc); }
    }

    public static bool ResumeProcessByPid(int pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try { return NtResumeProcess(hProc) == 0; }
        catch { return false; }
        finally { CloseHandle(hProc); }
    }
}
