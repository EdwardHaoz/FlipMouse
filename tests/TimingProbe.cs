#if INTEGRATION_TEST
using System;
using System.Diagnostics;
using System.Threading;

namespace FlipMouse
{
    // Submit a tagged movement to the Windows input queue. Run the same map,
    // but keep the cursor in place at the very last step. No mouse buttons.
    internal sealed class TimingProbe : IOutput
    {
        long completed;
        public bool Swapped { get { return false; } }
        public bool Send(uint flags, int data) { return false; }
        public bool SetPosition(int x, int y)
        {
            Native.Point current;
            bool ok = Native.GetCursorPos(out current) && Native.SetCursorPos(current.x, current.y);
            Interlocked.Exchange(ref completed, Stopwatch.GetTimestamp());
            return ok;
        }
        public static int Main() { return new TimingProbe().Run(); }
        int Run()
        {
            var active = new ManualResetEvent(false);
            using (var engine = new MouseEngine(Options.None, s => { if (s.Active) active.Set(); }, this))
            {
                engine.Start();
                if (!active.WaitOne(2000)) throw new Exception("hook unavailable");
                var data = new double[300];
                Native.Input input = new Native.Input();
                input.mouse.flags = 1;
                input.mouse.extra = new UIntPtr(0x54455354);
                for (int i = -20; i < data.Length; ++i)
                {
                    if (Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0) return 2;
                    input.mouse.dx = i % 2 == 0 ? 4 : -4;
                    input.mouse.dy = -input.mouse.dx;
                    Interlocked.Exchange(ref completed, 0);
                    long time = Stopwatch.GetTimestamp();
                    if (Native.SendInput(1, ref input, Native.InputSize) != 1) throw new Exception("probe error");
                    long end = Interlocked.Read(ref completed);
                    if (end == 0) throw new Exception("no callback");
                    if (i >= 0) data[i] = 1000.0 * (end - time) / Stopwatch.Frequency;
                }
                Array.Sort(data);
                Console.WriteLine("Windows tagged queue to correction (300 samples, ms) p50 {0:f4}, p95 {1:f4}, max {2:f4}",data[149],data[284],data[299]);
            }
            return 0;
        }
    }
}
#endif
