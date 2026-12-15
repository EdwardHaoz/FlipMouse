using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Launch the shipped binary on a fresh, non-interactive desktop. Never switch
// desktops. Close only the process that was started for the test.
internal static class DesktopSmoke
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int size;
        public string reserved, desktop, title;
        public int x, y, cx, cy, charsX, charsY, fill, flags;
        public short show, count;
        public IntPtr unused, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child { public IntPtr process, thread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int x, y, right, bottom; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern bool CreateProcess(string file, StringBuilder args, IntPtr proAttr, IntPtr thAttr,
        bool inherit, int flags, IntPtr environment, string cwd, ref StartupInfo startup, out Child child);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle, uint code);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    static string name = "FlipMouseTest" + Guid.NewGuid().ToString("N");
    static string file;
    static Child Launch()
    {
        var info = new StartupInfo { size = Marshal.SizeOf(typeof(StartupInfo)), desktop = name };
        Child c;
        if (!CreateProcess(file, new StringBuilder("\"" + file + "\" --window-test"), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero,
            Path.GetDirectoryName(file), ref info, out c)) throw new Exception("launch " + Marshal.GetLastWin32Error());
        CloseHandle(c.thread);
        return c;
    }
    static void Wait(Func<bool> ok, string message)
    {
        for (int i = 0; i < 160; i++)
        {
            if (ok()) return;
            Thread.Sleep(30);
        }
        throw new Exception(message);
    }
    static void CheckExit(Child c)
    {
        uint status;
        if (WaitForSingleObject(c.process, 4000) != 0 ||
            !GetExitCodeProcess(c.process, out status) || status != 0)
            throw new Exception("unexpected exit or timeout");
    }
    static void Cleanup(Child c)
    {
        if (WaitForSingleObject(c.process, 50) != 0) TerminateProcess(c.process, 1);
        CloseHandle(c.process);
    }
    static bool Available()
    {
        if (!RegisterHotKey(IntPtr.Zero, 61, 0x4003, 0x20)) return false;
        UnregisterHotKey(IntPtr.Zero, 61);
        return true;
    }

    static void Run()
    {
        bool wasAvailable = Available();
        Child first = Launch();
        try
        {
            IntPtr hwnd = IntPtr.Zero;
            Wait(delegate {
                hwnd = FindWindow(null, "倒握鼠标");
                int pid;
                return hwnd != IntPtr.Zero && GetWindowThreadProcessId(hwnd, out pid) != 0 &&
                    pid == first.pid && IsWindowVisible(hwnd);
            }, "no visible window on the private desktop");
            Thread.Sleep(350);
            Rect r;
            if (!GetWindowRect(hwnd, out r) || r.right-r.x < 418 || r.bottom-r.y < 450)
                throw new Exception("invalid window dimensions");
            Console.WriteLine("Actual window on isolated desktop: {0} x {1} px", r.right-r.x, r.bottom-r.y);
            if (wasAvailable && Available()) throw new Exception("global shortcut not registered");
            PostMessage(hwnd, 0x112, new IntPtr(0xF020), IntPtr.Zero);
            Wait(() => !IsWindowVisible(hwnd), "minimize failed");
            Child second = Launch();
            try { CheckExit(second); }
            finally { Cleanup(second); }
            Wait(() => IsWindowVisible(hwnd), "duplicate launch did not restore first window");
            PostMessage(hwnd, 0x10, IntPtr.Zero, IntPtr.Zero);
            CheckExit(first);
            if (wasAvailable && !Available()) throw new Exception("shortcut not released after exit");
            Console.WriteLine("PASS: startup, minimize, single-instance restore, shutdown, shortcut available before/after = " + wasAvailable);
        }
        finally { Cleanup(first); }
    }
    public static int Main(string[] args)
    {
        file = Path.GetFullPath(args[0]);
        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)).Length != 0)
        {
            Console.Error.WriteLine("Already running, skipping.");
            return 2;
        }
        IntPtr original = GetThreadDesktop(GetCurrentThreadId());
        IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        try
        {
            if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop))
                throw new Exception("private desktop unavailable");
            Run();
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally
        {
            SetThreadDesktop(original);
            if (desktop != IntPtr.Zero) CloseDesktop(desktop);
        }
    }
}
