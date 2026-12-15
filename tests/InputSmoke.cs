#if INTEGRATION_TEST
using System;
using System.Threading;

namespace FlipMouse
{
    // Optional live probe. The test hook only handles our tag and ignores physical
    // events. Send one tiny move, check the actual result, then restore it.
    internal sealed class InputSmoke : IOutput
    {
        private readonly AutoResetEvent moved = new AutoResetEvent(false);
        private readonly AutoResetEvent state = new AutoResetEvent(false);
        private readonly AutoResetEvent released = new AutoResetEvent(false);
        private Snapshot snapshot;
        private int tx, ty;
        private uint thread;
        private string actions = "";
        public bool Swapped { get { return false; } }
        // Collect mouse-button requests without injecting clicks into the desktop.
        public bool Send(uint flags, int data)
        {
            actions += flags + ",";
            if (flags == 4 || flags == 16) released.Set();
            return true;
        }
        public bool SetPosition(int x, int y)
        {
            tx = x;
            ty = y;
            bool ok = Native.SetCursorPos(x, y);
            moved.Set();
            return ok;
        }
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        private void WaitForState(bool on)
        {
            Check(state.WaitOne(2000), "worker timeout");
            Check(snapshot.Active == on && snapshot.Warning == null, "wrong state: " + snapshot.Warning);
        }

        public static int Main()
        {
            try { new InputSmoke().Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private void Run()
        {
            Check(Native.InputSize == (IntPtr.Size == 8 ? 40 : 28), "INPUT layout");
            Check(MouseEngine.IsPhysical(0, UIntPtr.Zero), "hardware");
            Check(!MouseEngine.IsPhysical(1, UIntPtr.Zero), "injected");
            Check(!MouseEngine.IsPhysical(0, new UIntPtr(Native.OutputTag)), "our event");
            Check(!MouseEngine.IsPhysical(0, new UIntPtr(0xff515780)), "touch");

            using (var engine = new MouseEngine(Options.Swap | Options.Scroll,
                value => { thread = Native.GetCurrentThreadId(); snapshot = value; state.Set(); }, this))
            {
                engine.Start();
                WaitForState(true);
                Console.WriteLine("Hook installed, registered " + snapshot.Shortcut);
                Check(Native.PostThreadMessage(thread, Native.Hotkey, new UIntPtr(1), IntPtr.Zero), "toggle");
                WaitForState(false);
                engine.Post(Command.Toggle);
                WaitForState(true);
                Native.Point p, q;
                Check(Native.GetCursorPos(out p), "GetCursorPos");
                if (Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0 ||
                    Native.GetAsyncKeyState(4) < 0) throw new Exception("mouse busy");
                int minX = Native.GetSystemMetrics(76), minY = Native.GetSystemMetrics(77);
                int width = Native.GetSystemMetrics(78), height = Native.GetSystemMetrics(79);
                if (p.x <= minX + 5 || p.x >= minX + width - 6 ||
                    p.y <= minY + 5 || p.y >= minY + height - 6)
                    throw new Exception("too close to screen edge");
                Native.Input probe = new Native.Input();
                probe.mouse.flags = 0xC001;
                probe.mouse.extra = new UIntPtr(0x54455354);
                probe.mouse.dx = (int)(((p.x - minX + 4.5) * 65536.0) / width);
                probe.mouse.dy = (int)(((p.y - minY - 2.5) * 65536.0) / height);
                try
                {
                    Check(Native.SendInput(1, ref probe, Native.InputSize) == 1, "SendInput");
                    Check(moved.WaitOne(1000), "no tagged move received");
                    Check(Native.GetCursorPos(out q), "read result");
                    Console.WriteLine("Proposed (+4,-3), hook target ({0},{1}), actual ({2},{3})",
                                      tx - p.x, ty - p.y, q.x - p.x, q.y - p.y);
                    Check(tx == p.x - 4 && ty == p.y + 3 && q.x == tx && q.y == ty, "mirrored position");
                }
                finally
                {
                    if (Native.GetCursorPos(out q) && ((q.x == tx && q.y == ty) ||
                        (q.x == p.x + 4 && q.y == p.y - 3)))
                        Check(Native.SetCursorPos(p.x, p.y), "restore pointer");
                }
                engine.Post(Command.Keys);
                WaitForState(true);
                Check((snapshot.Options & Options.Keys) != 0, "F8 and F9 unavailable");
                for (uint id = 2; id <= 3; ++id)
                {
                    Check(Native.PostThreadMessage(thread, Native.Hotkey, new UIntPtr(id), IntPtr.Zero), "shortcut");
                    Check(released.WaitOne(1000), "timer release");
                }
                Check(actions == "2,4,8,16,", "unexpected simulated clicks: " + actions);
                engine.Post(Command.Pause);
                WaitForState(false);
                for (uint key = Native.F8; key <= Native.F9; ++key)
                {
                    Check(Native.RegisterHotKey(IntPtr.Zero, 10, Native.NoRepeat, key), "hotkey not released");
                    Native.UnregisterHotKey(IntPtr.Zero, 10);
                }
            }
            Console.WriteLine("PASS: tagged Windows movement, WM_HOTKEY, simulated F8/F9 clicks, timer release, pause/resume and shutdown.");
        }
    }
}
#endif
