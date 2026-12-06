using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb; public string? reserved, desktop, title;
        public int x, y, width, height, charsX, charsY, fill, flags;
        public short show, reserved2; public IntPtr reservedPtr, stdin, stdout, stderr;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr process, thread; public int pid, tid; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string? app, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,uint length,out uint needed);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
    public static string DesktopName(uint threadId)
    {
        var value=new StringBuilder(256);
        if(!GetUserObjectInformation(GetThreadDesktop(threadId),2,value,512,out _))throw new Win32Exception();
        return value.ToString();
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] public static extern bool CreateHardLink(string newPath,string existingPath,IntPtr security);
    [DllImport("user32.dll", EntryPoint="SendMessageW")] public static extern IntPtr SendControlMessage(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr hwnd);

    // Never calls SwitchDesktop, SendInput, SetCursorPos, SetForegroundWindow or SetFocus.
    public static int IsolatedWorker(string[] args)
    {
        var name = "MeetingAssistantQA-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), desktop = "winsta0\\" + name };
            var command = new StringBuilder('"' + Environment.ProcessPath! + "\" --worker " + string.Join(" ", args.Select(a => '"' + a + '"')));
            if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, Environment.CurrentDirectory, ref si, out var pi)) throw new Win32Exception();
            try
            {
                if (WaitForSingleObject(pi.process, 3_600_000) != 0) throw new TimeoutException("Private desktop worker exceeded one hour; inspect worker log.");
                GetExitCodeProcess(pi.process, out var code);
                return (int)code;
            }
            finally { CloseHandle(pi.thread); CloseHandle(pi.process); }
        }
        finally { CloseDesktop(desktop); }
    }
}
