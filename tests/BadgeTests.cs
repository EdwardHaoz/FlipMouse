using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FlipMouse
{
    internal static class BadgeTests
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int x, y, right, bottom; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect r);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr id);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon,
            int width, int height, int frame, IntPtr brush, int flags);

        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

        static void DrawSample(string output)
        {
            // Windows' arrow and the same bitmap used by the live layer.
            using (var sample = new Bitmap(480, 104, PixelFormat.Format32bppRgb))
            using (var g = Graphics.FromImage(sample))
            using (var title = new Font("Microsoft YaHei UI", 21f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Color.FromArgb(16, 59, 63)))
            using (var dot = CursorBadge.DrawBadge(18))
            {
                g.Clear(Color.FromArgb(242, 248, 247));
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawLine(Pens.LightGray, 240, 22, 240, 82);
                IntPtr arrow = LoadCursor(IntPtr.Zero, new IntPtr(32512));
                for (int i = 0; i < 2; ++i)
                {
                    Point anchor = new Point(61 + i * 240, 36);
                    IntPtr dc = g.GetHdc();
                    try
                    {
                        Check(DrawIconEx(dc, anchor.X, anchor.Y, arrow, 48, 48, 0, IntPtr.Zero, 3), "draw arrow");
                    }
                    finally { g.ReleaseHdc(dc); }
                    if (i == 1)
                        g.DrawImageUnscaled(dot, CursorBadge.Position(anchor, new Rectangle(0,0,480,104), 18));
                    g.DrawString(i == 0 ? "正握" : "倒握", title, ink, 120 + i * 240, 36);
                }
                sample.Save(output, ImageFormat.Png);
            }
        }

        static void Geometry()
        {
            foreach (int size in new[] {12, 15, 18, 24, 36})
            {
                using (var bitmap = CursorBadge.DrawBadge(size))
                {
                    Check(bitmap.GetPixel(0,0).A == 0, "transparent corner");
                    Check(bitmap.GetPixel(size/2,size/2).ToArgb() == Color.FromArgb(0,217,163).ToArgb(), "center color");
                }
                foreach (var monitor in new[] { new Rectangle(-1920,-680,1920,1080), new Rectangle(0,0,3840,2160) })
                foreach (int x in new[] {monitor.Left, monitor.Right-1, monitor.Left+160})
                foreach (int y in new[] {monitor.Top, monitor.Bottom-1, monitor.Top+100})
                {
                    Point p = new Point(x, y);
                    var marker = new Rectangle(CursorBadge.Position(p, monitor, size), new Size(size,size));
                    Check(!marker.Contains(p) && monitor.Contains(marker), "edge placement");
                }
            }
        }

        // The gate uses a simulated clock here, independent of desktop and timer load.
        static void Motion()
        {
            var gate = new CursorBadge.MotionGate();
            long start = Stopwatch.Frequency * 3;
            long quiet = CursorBadge.MotionGate.QuietTicks;
            Check(CursorBadge.MotionGate.Delay == 60, "unexpected quiet period");
            Check(!gate.Record(start), "woke before activation");
            gate.Configure(true, 0);
            Check(gate.Remaining(start) == 0, "initially idle");
            Check(gate.Record(start), "first motion must wake");
            for (int i = 1; i <= 10000; ++i)
                Check(!gate.Record(start + quiet * i / 10000), "multiple wakes for one burst");
            long last = start + quiet;
            Check(gate.Remaining(last) >= 60, "quiet period must restart after last movement");
            Check(gate.Remaining(last + quiet - 1) > 0, "shown before quiet period");
            Check(gate.Remaining(last + quiet) == 0, "stayed hidden after settling");
            Check(gate.Record(last + quiet + 1), "second burst must wake");
            gate.Configure(true, 1);
            Check(!gate.Record(start) && gate.Remaining(start) == 0, "tracking mode must follow immediately");
            gate.Configure(true, 2);
            Check(!gate.Record(start), "woke when off");
            gate.Configure(true, 0);
            Check(gate.Record(start), "did not resume");
            gate.Configure(false, 0);
            Check(!gate.Record(start) && gate.Remaining(start) == 0, "pending wake after pause");
        }

        static void WaitForBadge(IntPtr handle, bool visible, string message)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (IsWindowVisible(handle) == visible) return;
                Thread.Sleep(2);
            } while (clock.ElapsedMilliseconds < 1000);
            throw new Exception(message);
        }

        // No synthetic input. Only notify the overlay of movement and query hit testing.
        static void Live()
        {
            IntPtr handle;
            IntPtr foreground = GetForegroundWindow();
            using (var badge = new CursorBadge())
            {
                handle = badge.WindowHandle;
                Check(badge.Available && handle != IntPtr.Zero && !IsWindowVisible(handle), "initialization");
                badge.SetActive(true);
                Application.DoEvents();
                Check(badge.Available && IsWindowVisible(handle), "live badge not visible (check system cursor)");
                Check((GetWindowLong(handle,-20) & 0x080800A8) == 0x080800A8, "layer styles");
                Rect r;
                Check(GetWindowRect(handle, out r), "bounds");
                int size = r.right - r.x;
                Check(size >= 12 && size == r.bottom - r.y, "DPI scaling");
                Check(WindowFromPoint(new Point(r.x+size/2, r.y+size/2)) != handle, "intercepted a hit");
                Check(GetForegroundWindow() == foreground, "focus changed");

                var worker = new Thread(new ThreadStart(badge.OnMovement)) { IsBackground = true };
                worker.Start();
                Check(worker.Join(1000), "movement notification blocked on UI");
                WaitForBadge(handle, false, "motion did not hide badge");
                var wait = Stopwatch.StartNew();
                badge.OnMovement();
                badge.SetActive(true); // Repeated engine snapshots must not force the dot back on.
                Check(!IsWindowVisible(handle), "prematurely visible during movement");
                WaitForBadge(handle, true, "badge did not return after movement");
                Check(wait.ElapsedMilliseconds >= 59, "shown before settling");

                badge.SetMode(1);
                badge.OnMovement();
                Application.DoEvents();
                Check(IsWindowVisible(handle), "tracking mode hidden");
                badge.SetMode(0);
                badge.OnMovement();
                badge.SetMode(2);
                Application.DoEvents();
                Check(!IsWindowVisible(handle), "queued wake bypassed off mode");
                badge.SetActive(false);
                badge.SetActive(true);
                Check(!IsWindowVisible(handle), "off mode reset on activation");
                badge.SetMode(0);
                Check(IsWindowVisible(handle), "failed to restore stationary mode");
                badge.SetActive(false);
                Check(!IsWindowVisible(handle), "still visible after pause");
                badge.SetActive(true);
                Check(IsWindowVisible(handle), "not visible after resume");
                Check(GetForegroundWindow() == foreground, "mode transition changed focus");
                badge.OnMovement();
                badge.Dispose();
                badge.OnMovement();
                Application.DoEvents();
                Console.WriteLine("Live badge: {0}px, click-through, focus, modes, settling, pause and resume OK.", size);
            }
            Check(!IsWindow(handle), "overlay survived disposal");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Geometry();
                Motion();
                if (args.Length > 0) DrawSample(args[0]);
                if (args.Length > 1 && args[1] == "--live") Live();
                Console.WriteLine("PASS: badge color, edge placement, hotspot clearance and motion coalescing.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
