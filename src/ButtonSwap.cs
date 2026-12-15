using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FlipMouse
{
    internal interface IButtons
    {
        bool Swapped { get; }
        bool Held { get; }
        bool Set(bool value);
        bool Arm(bool original);
        void Disarm();
    }

    // All normal changes happen on the input worker, outside the hook.
    // Never exchange button roles in the middle of a physical press.
    internal sealed class ButtonSwap
    {
        readonly IButtons system;
        bool owned, original;
        public bool Waiting { get; private set; }
        public string Warning { get; private set; }
        public ButtonSwap(IButtons system) { this.system = system; }

        public void Apply(bool wanted)
        {
            Waiting = false;
            Warning = null;
            if (owned == wanted) return;
            if (system.Held) { Waiting = true; return; }
            if (wanted)
            {
                original = system.Swapped;
                if (!system.Arm(original))
                {
                    Warning = "无法启动按键恢复保护，左右键保持原样。";
                    return;
                }
                if (system.Held) { system.Disarm(); Waiting = true; return; }
                system.Set(!original);
                owned = system.Swapped != original;
                if (!owned)
                {
                    system.Disarm();
                    Warning = "Windows 未能互换左右键，当前沿用原设置。";
                }
            }
            else
            {
                if (system.Swapped != original) system.Set(original);
                if (system.Swapped != original)
                {
                    Waiting = true;
                    Warning = "正在重试恢复 Windows 左右键设置。";
                    return;
                }
                system.Disarm();
                owned = false;
            }
        }
    }

    // The same executable runs a small independent restoration process. It
    // holds no hooks, receives no input events and exits with the UI process.
    internal sealed class SystemButtons : IButtons, IDisposable
    {
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        static extern bool SetParameter(uint code, uint value, IntPtr unused, uint flags);

        const string Prefix = @"Local\FlipMouse.Restore.";
        readonly EventWaitHandle[] restore = new EventWaitHandle[2];
        EventWaitHandle ready, finish;
        Process guard;

        public static bool Current { get { return Native.GetSystemMetrics(23) != 0; } }
        public static bool Pressed
        {
            get { return Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0; }
        }
        public bool Swapped { get { return Current; } }
        public bool Held { get { return Pressed; } }
        public bool Set(bool value) { return Temporary(value); }
        internal static bool Temporary(bool value)
        {
            // SPI_SETMOUSEBUTTONSWAP. Flags zero: don't write the profile.
            return SetParameter(0x21, value ? 1u : 0u, IntPtr.Zero, 0);
        }

        public SystemButtons()
        {
            string token = Guid.NewGuid().ToString("N");
            string prefix = Prefix + token;
            try
            {
                ready = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".ready");
                finish = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".finish");
                for (int i = 0; i < 2; i++)
                    restore[i] = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + "." + i);
                using (var parent = Process.GetCurrentProcess())
                    guard = Process.Start(new ProcessStartInfo(Assembly.GetEntryAssembly().Location,
                        "--restore-on-exit " + parent.Id + " " + token) {
                        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                    });
                if (!ready.WaitOne(2500)) finish.Set();
            }
            catch (Exception) { if (finish != null) finish.Set(); }
        }

        public bool Arm(bool original)
        {
            if (guard == null || guard.HasExited || !ready.WaitOne(0) || finish.WaitOne(0)) return false;
            restore[original ? 1 : 0].Set();
            return true;
        }

        public void Disarm()
        {
            foreach (var flag in restore) if (flag != null) flag.Reset();
        }

        public void Dispose()
        {
            if (finish != null) finish.Set();
            if (guard != null)
            {
                guard.WaitForExit(1800);
                // A guard that died during the session cannot restore the mapping.
                if (guard.HasExited) RestoreIfArmed(restore[0], restore[1]);
                guard.Dispose();
            }
            foreach (var flag in restore) if (flag != null) flag.Dispose();
            if (ready != null) ready.Dispose();
            if (finish != null) finish.Dispose();
        }

        static void RestoreIfArmed(EventWaitHandle normal, EventWaitHandle swapped)
        {
            bool original = swapped.WaitOne(0);
            if (!original && !normal.WaitOne(0)) return;
            for (int i = 0; i < 60 && Pressed; ++i) Thread.Sleep(15);
            for (int i = 0; i < 4 && Current != original; ++i)
            {
                Temporary(original);
                if (Current != original) Thread.Sleep(50);
            }
            if (Current == original) (original ? swapped : normal).Reset();
        }

        internal static int Guard(string[] args)
        {
            int pid;
            Guid id;
            if (args.Length != 3 || !Int32.TryParse(args[1], out pid) ||
                !Guid.TryParseExact(args[2], "N", out id)) return 2;
            string prefix = Prefix + id.ToString("N");
            try
            {
                using (var parent = Process.GetProcessById(pid))
                using (var gone = new ManualResetEvent(false))
                using (var ready = EventWaitHandle.OpenExisting(prefix + ".ready"))
                using (var finish = EventWaitHandle.OpenExisting(prefix + ".finish"))
                using (var normal = EventWaitHandle.OpenExisting(prefix + ".0"))
                using (var swapped = EventWaitHandle.OpenExisting(prefix + ".1"))
                using (var lease = new Mutex(false, Prefix + "Owner"))
                {
                    if (!String.Equals(parent.MainModule.FileName, Assembly.GetEntryAssembly().Location,
                        StringComparison.OrdinalIgnoreCase)) return 3;
                    gone.SafeWaitHandle = new SafeWaitHandle(parent.Handle, false);
                    try { if (!lease.WaitOne(1800)) return 4; }
                    catch (AbandonedMutexException) { }
                    try
                    {
                        ready.Set();
                        WaitHandle.WaitAny(new WaitHandle[] { finish, gone });
                        RestoreIfArmed(normal, swapped);
                    }
                    finally { lease.ReleaseMutex(); }
                }
                return 0;
            }
            catch (Exception) { return 1; }
        }
    }
}
