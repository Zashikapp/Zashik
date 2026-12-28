using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Zashik.Core;

public readonly record struct InspectedProcess(
    int Pid,
    string Name,
    int ParentPid,
    string ParentName,
    string WebViewHost
);

public static class ProcessInspector
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    private const int STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023);

    private static readonly Regex RxWebViewExe = new(@"--webview-exe-name=([^ ""\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxUserData = new(@"--user-data-dir=""?([^""]+?)(?:""|\s--|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle, int processInformationClass, IntPtr processInformation,
        int processInformationLength, out int returnLength);

    public static Dictionary<int, InspectedProcess> SnapshotAll()
    {
        var raw = new Dictionary<int, (string Name, int ParentPid)>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap != IntPtr.Zero && snap != new IntPtr(-1))
        {
            try
            {
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                if (Process32FirstW(snap, ref pe))
                {
                    do
                    {
                        string clean = StripExe(pe.szExeFile);
                        raw[(int)pe.th32ProcessID] = (clean, (int)pe.th32ParentProcessID);
                    } while (Process32NextW(snap, ref pe));
                }
            }
            finally { CloseHandle(snap); }
        }

        var result = new Dictionary<int, InspectedProcess>(raw.Count);
        foreach (var kv in raw)
        {
            int pid = kv.Key;
            string name = kv.Value.Name;
            int ppid = kv.Value.ParentPid;
            string parentName = raw.TryGetValue(ppid, out var pInfo) ? pInfo.Name : "";

            string wvHost = "";
            if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
            {
                wvHost = ResolveWebViewHost(pid, parentName);
            }

            result[pid] = new InspectedProcess(pid, name, ppid, parentName, wvHost);
        }

        return result;
    }

    private static string ResolveWebViewHost(int pid, string fallbackParent)
    {
        string? cmd = TryGetCommandLine(pid);
        if (!string.IsNullOrWhiteSpace(cmd))
        {
            var m = RxWebViewExe.Match(cmd);
            if (m.Success) return StripExe(m.Groups[1].Value);

            var u = RxUserData.Match(cmd);
            if (u.Success)
            {
                var parts = u.Groups[1].Value.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    string candidate = parts[^2];
                    if (!candidate.Equals("EBWebView", StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackParent) &&
            !fallbackParent.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
            return fallbackParent;

        return "";
    }

    public static string? TryGetCommandLine(int pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;

        IntPtr buf = IntPtr.Zero;
        try
        {
            int bufSize = 1024;
            buf = Marshal.AllocHGlobal(bufSize);
            int status = NtQueryInformationProcess(hProc, ProcessCommandLineInformation, buf, bufSize, out int needed);

            if ((status == STATUS_INFO_LENGTH_MISMATCH || status == STATUS_BUFFER_TOO_SMALL) && needed > bufSize && needed <= 65536)
            {
                Marshal.FreeHGlobal(buf);
                bufSize = needed;
                buf = Marshal.AllocHGlobal(bufSize);
                status = NtQueryInformationProcess(hProc, ProcessCommandLineInformation, buf, bufSize, out needed);
            }

            if (status != 0) return null;

            var us = Marshal.PtrToStructure<UNICODE_STRING>(buf);
            if (us.Buffer == IntPtr.Zero || us.Length == 0 || (us.Length & 1) != 0 || us.Length > bufSize)
                return null;

            return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
        }
        catch { return null; }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            CloseHandle(hProc);
        }
    }

    private static string StripExe(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }
}
