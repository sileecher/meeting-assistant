using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MeetingAssistant.Core.Audio;

public sealed record AppTargetInfo(
    int RootPid,
    string ProcessName,
    string DisplayTitle,
    bool IsBrowser,
    string? WarningMessage)
{
    public string Label => string.IsNullOrWhiteSpace(DisplayTitle)
        ? $"{ProcessName} (PID {RootPid})"
        : $"{ProcessName} — {DisplayTitle} (PID {RootPid})";
}

/// <summary>
/// Enumerates windowed user applications and resolves each process to the root parent PID
/// of the same executable tree so multi-process apps (Chrome/Edge/Teams/Discord) include
/// their separate audio utility child processes under Process Loopback.
/// </summary>
public sealed class AppProcessEnumerator
{
    public const int MinimumProcessLoopbackBuild = 20348;

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"
    };

    public static bool IsProcessLoopbackSupportedOnCurrentOs()
    {
        var ver = Environment.OSVersion.Version;
        return ver.Major > 10 || (ver.Major == 10 && ver.Build >= MinimumProcessLoopbackBuild);
    }

    public static int CurrentOsBuild => Environment.OSVersion.Version.Build;

    public IReadOnlyList<AppTargetInfo> GetCandidateApplications()
    {
        var parentMap = BuildProcessParentMap();
        var currentPid = Environment.ProcessId;
        var seenRootPids = new HashSet<int>();
        var results = new List<AppTargetInfo>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == currentPid || proc.MainWindowHandle == IntPtr.Zero)
                    continue;

                var title = proc.MainWindowTitle;
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var procName = proc.ProcessName;
                var rootPid = ResolveSameImageRootPid(proc.Id, procName, parentMap);
                if (!seenRootPids.Add(rootPid))
                    continue;

                var isBrowser = BrowserProcessNames.Contains(procName);
                var warning = isBrowser
                    ? "Tarayıcı seçildiğinde aynı profildeki diğer sekmelerin sesi de kayda girer; toplantıyı ayrı tarayıcı profilinde/örneğinde açmanız önerilir."
                    : null;

                results.Add(new AppTargetInfo(rootPid, procName, title, isBrowser, warning));
            }
            catch
            {
                // Ignore protected system processes or exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return results.OrderBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public int? FindRootPidByProcessName(string processName)
    {
        var parentMap = BuildProcessParentMap();
        var candidates = Process.GetProcessesByName(processName);
        try
        {
            var withWindow = candidates.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero)
                ?? candidates.FirstOrDefault();
            return withWindow is null ? null : ResolveSameImageRootPid(withWindow.Id, processName, parentMap);
        }
        finally
        {
            foreach (var p in candidates)
                p.Dispose();
        }
    }

    private static int ResolveSameImageRootPid(
        int pid,
        string processName,
        Dictionary<int, (int ParentPid, string ExeName)> parentMap)
    {
        var current = pid;
        var visited = new HashSet<int> { current };
        var expectedExe = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName
            : $"{processName}.exe";

        while (parentMap.TryGetValue(current, out var info))
        {
            if (info.ParentPid <= 0 || !visited.Add(info.ParentPid))
                break;

            if (parentMap.TryGetValue(info.ParentPid, out var parentInfo) &&
                string.Equals(parentInfo.ExeName, expectedExe, StringComparison.OrdinalIgnoreCase))
            {
                current = info.ParentPid;
            }
            else
            {
                break;
            }
        }

        return current;
    }

    private static Dictionary<int, (int ParentPid, string ExeName)> BuildProcessParentMap()
    {
        var map = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return map;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    map[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, entry.szExeFile);
                } while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return map;
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
