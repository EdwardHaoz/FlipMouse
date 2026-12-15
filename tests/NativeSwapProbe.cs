using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace FlipMouse
{
    // Opt-in native test. Briefly exchange roles only when input is idle. No clicks.
    static class NativeSwapProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint size, time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput last);

        static void WaitForIdle()
        {
            LastInput data = new LastInput { size = 8 };
            for (int i = 0; i < 100; i++)
            {
                if (GetLastInputInfo(ref data) && unchecked((uint)Environment.TickCount - data.time) > 650 &&
                    !SystemButtons.Pressed) return;
                Thread.Sleep(50);
            }
            throw new Exception("Input busy. Test deferred.");
        }

        static string Saved()
        {
            return (string)Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Mouse", "SwapMouseButtons", "");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--restore-on-exit") return SystemButtons.Guard(args);
            bool initial = SystemButtons.Current;
            string persistent = Saved();
            try
            {
                if (Process.GetProcessesByName("倒握鼠标").Length != 0)
                    throw new Exception("Application running.");
                using (var control = new SystemButtons())
                {
                    var session = new ButtonSwap(control);
                    WaitForIdle();
                    session.Apply(true);
                    if (initial == SystemButtons.Current || session.Warning != null)
                        throw new Exception("No swap: " + session.Warning);
                    if (args.Length == 1 && args[0] == "--test-abrupt")
                        Environment.Exit(0); // deliberately bypass disposal; the guard must restore
                    session.Apply(false);
                    if (initial != SystemButtons.Current) throw new Exception("Normal restore failed");
                }
                if (persistent != Saved()) throw new Exception("Profile changed");
                Console.WriteLine("PASS: real Windows swap and normal restore; user profile unchanged.");
                using (var child = Process.Start(new ProcessStartInfo(Assembly.GetEntryAssembly().Location,
                    "--test-abrupt") { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true }))
                {
                    if (!child.WaitForExit(12000) || child.ExitCode != 0) throw new Exception("abrupt-exit test unavailable");
                }
                for (int i = 0; i < 100 && SystemButtons.Current != initial; i++) Thread.Sleep(20);
                if (SystemButtons.Current != initial || persistent != Saved()) throw new Exception("guard failed");
                Console.WriteLine("PASS: restore helper returned Windows to original button order after unexpected exit.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally
            {
                if (SystemButtons.Current != initial) SystemButtons.Temporary(initial);
            }
        }
    }
}
