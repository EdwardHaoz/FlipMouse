using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FlipMouse
{
    // Opt-in only: target a dedicated nonactivating test surface. Never allow
    // test packets through the safety hook unless they point to that surface.
    internal sealed class ClickProbe : NativeWindow
    {
        const uint Tag = 0x54455354;
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetMessageExtraInfo();
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll",EntryPoint="SendInput")] static extern uint SendPair(uint count, Native.Input[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)] struct Idle { public uint size, time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Idle data);
        readonly List<int> events = new List<int>();
        Native.MouseProc guard;
        IntPtr hook;
        Point anchor;
        bool interrupted;
        int passed;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            if (m.Msg == 0x7b) { m.Result = IntPtr.Zero; return; }
            if (m.Msg >= 0x201 && m.Msg <= 0x206)
            {
                if (GetMessageExtraInfo() == new IntPtr(Tag))
                    events.Add(m.Msg == 0x203 ? 0x201 : (m.Msg == 0x206 ? 0x204 : m.Msg));
                else interrupted = true;
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
        IntPtr Filter(int code, IntPtr msg, ref Native.MouseEvent packet)
        {
            if (code == 0)
            {
                if (packet.extra == new UIntPtr(Tag))
                {
                    Point dest = new Point(packet.pt.x, packet.pt.y);
                    if (dest != anchor || WindowFromPoint(dest) != Handle || interrupted)
                        return new IntPtr(1);
                    passed++;
                }
                else if ((packet.flags & 1) == 0) interrupted = true;
            }
            return Native.CallNextHookEx(IntPtr.Zero, code, msg, ref packet);
        }

        static void Verify(bool ok, string message) { if (!ok) throw new Exception(message); }
        void TestPair(bool right, bool swapped)
        {
            var pair = new Native.Input[2];
            for (int i = 0; i < 2; ++i)
            {
                pair[i].mouse.flags = (right ? 8u : 2u) << i;
                pair[i].mouse.extra = new UIntPtr(Tag);
            }
            Verify(!interrupted && Cursor.Position == anchor && WindowFromPoint(anchor) == Handle, "target changed");
            int start = events.Count;
            Verify(SendPair(2, pair, Native.InputSize) == 2, "input blocked");
            for (int n = 0; n < 10 && events.Count < start+2; n++)
            {
                Application.DoEvents();
                if (events.Count < start+2) Thread.Sleep(2);
            }
            int expected = (right ^ swapped) ? 0x204 : 0x201;
            Verify(events.Count == start+2 && events[start] == expected && events[start+1] == expected+1,
                "wrong sequence at " + start + ", received " + String.Join(",", events));
        }

        void Test()
        {
            bool before = SystemButtons.Current;
            var baseline = GetForegroundWindow();
            using (var control = new SystemButtons())
            {
                var swap = new ButtonSwap(control);
                Idle idle = new Idle { size=8 };
                for (int i = 0; i < 100; i++)
                {
                    if (GetLastInputInfo(ref idle) && unchecked((uint)Environment.TickCount-idle.time)>900 &&
                        !SystemButtons.Pressed) break;
                    if (i == 99) throw new Exception("input busy");
                    Thread.Sleep(50);
                }
                Verify(GetForegroundWindow() == baseline && !SystemButtons.Pressed, "not idle");
                anchor = Cursor.Position;
                try
                {
                    CreateHandle(new CreateParams { Style = unchecked((int)0x80000000), ExStyle = 0x08000088,
                        Width = 80, Height = 80, X = anchor.X-40, Y = anchor.Y-40 });
                    Verify(SetWindowPos(Handle,new IntPtr(-1),anchor.X-40,anchor.Y-40,80,80,0x50), "no target");
                    Application.DoEvents();
                    guard = Filter;
                    hook = Native.Install(14, guard, Native.GetModuleHandle(null), 0);
                    Verify(hook != IntPtr.Zero && WindowFromPoint(anchor) == Handle && !SystemButtons.Pressed, "no guard");
                    TestPair(false,before);
                    TestPair(true,before);
                    using (var ready = new AutoResetEvent(false))
                    using (var engine = new MouseEngine(Options.Swap | Options.Scroll, s => ready.Set(), new Native(), swap))
                    {
                        engine.Start();
                        Verify(ready.WaitOne(1000) && SystemButtons.Current != before, "not swapped " + swap.Warning);
                        for (int i = 0; i < 12; ++i) TestPair(i%2 == 0,!before);
                        engine.Post(Command.Pause);
                        Verify(ready.WaitOne(1000), "pause timeout");
                    }
                    Verify(before == SystemButtons.Current, "not restored");
                    TestPair(true,before);
                    TestPair(false,before);
                    Verify(passed == 32 && events.Count == 32 && GetForegroundWindow() == baseline,
                           "event count or focus mismatch");
                    Console.WriteLine("PASS: native test window received 32/32 expected down/up messages, including 12 alternating reversed clicks. Focus unchanged.");
                }
                finally
                {
                    swap.Apply(false);
                    if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
                    if (Handle != IntPtr.Zero) DestroyHandle();
                }
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--restore-on-exit") return SystemButtons.Guard(args);
            if (args.Length != 1 || args[0] != "--test-window" || Process.GetProcessesByName("倒握鼠标").Length != 0) return 2;
            try { new ClickProbe().Test(); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
