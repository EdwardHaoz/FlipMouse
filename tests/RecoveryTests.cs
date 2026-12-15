using System;
using System.Threading;

namespace FlipMouse
{
    // Exercise the real Win32 hook lifecycle on the calling thread. Integration
    // builds ignore user events, and this test never injects or moves anything.
    internal sealed partial class MouseEngine
    {
        sealed class SimulatedOutput : IOutput
        {
            public bool Reject;
            public string Calls = "";
            public bool Swapped { get { return false; } }
            public bool Send(uint flags, int data)
            {
                if (Reject) return false;
                Calls += flags + ",";
                return true;
            }
            public bool SetPosition(int x, int y) { return !Reject; }
        }

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }

        static int Main()
        {
            try
            {
                var sink = new SimulatedOutput();
                Snapshot state = null;
                using (var subject = new MouseEngine(Options.Swap | Options.Scroll, s => state = s, sink))
                {
                    try
                    {
                        subject.Enable();
                        subject.Publish();
                        Check(state.Active, "startup " + state.Warning);
                        subject.TestFailureHandling(sink);
                        subject.CheckHealth();
                        subject.Publish();
                        Check(state.Active && !state.Recovering, "transient failure disabled inversion");
                        subject.TestDroppedHook(sink);
                        subject.Disable();
                        subject.Publish();
                        Check(!state.Active && !state.Recovering, "manual pause");
                        for (int i = 0; i < 60; i++)
                            subject.ObservePosition(true, new Native.Point { x = i, y = 42 });
                        Check(!subject.enabled && subject.hook == IntPtr.Zero &&
                              subject.monitor == UIntPtr.Zero, "reactivated after deliberate pause");
                    }
                    finally
                    {
                        subject.Disable();
                        if (subject.shortcut != null) Native.UnregisterHotKey(IntPtr.Zero, ToggleId);
                    }
                }
                Console.WriteLine("PASS: input failures, recovery, silent hook removal, drag preservation and deliberate pause.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        void TestFailureHandling(SimulatedOutput sink)
        {
            Native.Point p;
            Check(Native.GetCursorPos(out p), "read cursor");
            var e = new Native.MouseEvent { pt = new Native.Point { x = p.x + 1024, y = p.y + 512 }, data = 120u << 16 };
            IntPtr initial = hook;
            sink.Reject = true;
            Check(!HandleInput(0x201, ref e), "blocked click should pass");
            Check(!HandleInput(0x20A, ref e), "blocked wheel should pass");
            Check(!HandleInput(Native.Move, ref e), "blocked cursor should pass");
            Check(enabled && !Recovering, "one failure changed mode");
            for (int i = 0; i < 10; ++i) HandleInput(Native.Move, ref e);
            Check(enabled && Recovering, "continuous position failure not reflected");
            sink.Reject = false;
            Check(HandleInput(Native.Move, ref e), "retry failed");
            Check(enabled && !Recovering && initial == hook, "next move did not restore");
            Check(!HandleInput(0x204, ref e) && !HandleInput(0x205, ref e), "physical right button pass-through");
            Check(!HandleInput(0x201, ref e) && !HandleInput(0x202, ref e), "physical left button pass-through");
            Check(mapper.Key(0, true), "keyboard drag down");
            sink.Reject = true;
            Check(!mapper.Key(0, false) && mapper.HasPendingReleases, "lost button release");
            CheckHealth();
            Check(enabled && mapper.HasPendingReleases, "failed retry turned off inversion");
            sink.Reject = false;
            CheckHealth();
            Check(!mapper.HasPendingReleases && sink.Calls == "2,4,", "release recovery");
        }

        void TestDroppedHook(SimulatedOutput sink)
        {
            Native.Point p = new Native.Point { x = 50, y = 70 };
            ObservePosition(false, p);
            ObservePosition(true, p);
            for (int i = 0; i < 35; ++i) ObservePosition(true, p);
            p.x++;
            ObservePosition(true, p);
            for (int i = 0; i < 10; ++i) ObservePosition(true, p);
            Check(retryDelay == 0, "idle or one cursor warp caused hook churn");
            for (int i = 0; i < 50; ++i)
            {
                receivedMove = true;
                p.y++;
                ObservePosition(true, p);
            }
            Check(retryDelay == 0, "healthy hook replaced");
            Check(mapper.Key(0, true), "begin drag");
            Mapper original = mapper;
            Check(Native.UnhookWindowsHookEx(hook), "could not simulate hook loss");
            p.x++; ObservePosition(true, p);
            p.y++; ObservePosition(true, p);
            Check(hook != IntPtr.Zero && enabled && retryDelay > 0 && !Recovering, "repair not triggered");
            Check(original == mapper && sink.Calls == "2,4,2,", "repair ended drag");
            Check(mapper.Key(0, false) && sink.Calls == "2,4,2,4,", "release after repair");
            Check(Native.UnhookWindowsHookEx(hook), "replacement was not a real hook");
            hook = IntPtr.Zero;
            retryDelay = 1;
            ObservePosition(true, p);
            Check(hook != IntPtr.Zero && enabled, "automatic retry failed");
        }
    }
}
