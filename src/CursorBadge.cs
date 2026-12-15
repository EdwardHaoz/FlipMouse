using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace FlipMouse
{
    // Owned by the UI thread. Nothing on the input thread waits for this window.
    internal sealed class CursorBadge : IDisposable
    {
        const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10;
        const uint Show = 0x40, Hide = 0x80;
        const int Wake = 0x8000 + 0x51;
        const int Stationary = 0, Tracking = 1, Off = 2;
        static readonly IntPtr Topmost = new IntPtr(-1);
        static readonly int CursorBytes = Marshal.SizeOf(typeof(CursorInfo));

        // One asynchronous wake per burst. During motion, the input thread only
        // updates the timestamp. A racing move must never be lost while rearming.
        internal sealed class MotionGate
        {
            const long Disabled = -2, Armed = -1;
            internal const int Delay = 60;
            internal static readonly long QuietTicks = (Stopwatch.Frequency * Delay + 999) / 1000;
            long last = Disabled;

            internal void Configure(bool active, int mode)
            {
                Interlocked.Exchange(ref last, active && mode == Stationary ? Armed : Disabled);
            }

            internal bool Record(long now)
            {
                long seen;
                do
                {
                    seen = Volatile.Read(ref last);
                    if (seen == Disabled) return false;
                }
                while (Interlocked.CompareExchange(ref last, now, seen) != seen);
                return seen == Armed;
            }

            internal int Remaining(long now)
            {
                long seen = Volatile.Read(ref last);
                if (seen < 0) return 0;
                long ticks = QuietTicks - Math.Max(0, now - seen);
                if (ticks > 0)
                    return (int)((ticks * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency);
                return Interlocked.CompareExchange(ref last, Armed, seen) == seen ? 0 : Delay;
            }
        }

        sealed class Overlay : NativeWindow
        {
            internal bool DisplayChanged = true;
            internal Action Movement;

            internal void Create()
            {
                // A layered + transparent window passes even opaque pixels through
                // to other applications. No owner, so minimizing the UI is safe.
                CreateHandle(new CreateParams {
                    Style = unchecked((int)0x80000000), // WS_POPUP, initially hidden
                    ExStyle = 0x80000 | 0x20 | 0x08000000 | 0x80 | 8, // layered, transparent, noactivate, tool, topmost
                    Width = 12, Height = 12
                });
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case Wake:
                        if (Movement != null) Movement();
                        m.Result = IntPtr.Zero;
                        return;
                    case 0x84: m.Result = new IntPtr(-1); return; // HTTRANSPARENT
                    case 0x21: m.Result = new IntPtr(3); return; // MA_NOACTIVATE, including hover activation
                    case 0x2E0: // WM_DPICHANGED: the next sample sets the size from the new DPI.
                        DisplayChanged = true;
                        m.Result = IntPtr.Zero;
                        return;
                    case 0x7E: DisplayChanged = true; break; // WM_DISPLAYCHANGE
                }
                base.WndProc(ref m);
            }
        }

        readonly Overlay window = new Overlay();
        readonly Timer timer = new Timer();
        readonly MotionGate motion = new MotionGate();
        readonly object lifetime = new object();
        IntPtr receiver;
        Rectangle monitor;
        Point previous;
        int diameter, mode;
        bool active, visible, disposed;

        public bool Available { get; private set; }
        internal IntPtr WindowHandle { get { return window.Handle; } }

        public CursorBadge()
        {
            try
            {
                window.Create();
                Upload(12);
                receiver = WindowHandle;
                window.Movement = Refresh;
                timer.Tick += Tick;
                Available = true;
            }
            catch (Exception) { Dispose(); }
        }

        public void SetActive(bool active)
        {
            if (!Available || this.active == active) return;
            this.active = active;
            motion.Configure(active, mode);
            Refresh();
        }

        public void SetMode(int mode)
        {
            if (mode < Stationary || mode > Off) mode = Stationary;
            if (!Available || this.mode == mode) return;
            this.mode = mode;
            motion.Configure(active, mode);
            Refresh();
        }

        // Called from the hook after a successful move. Never wait for the UI,
        // dereference a Forms object, or queue individual pointer positions here.
        internal void OnMovement()
        {
            if (!motion.Record(Stopwatch.GetTimestamp()) || !Monitor.TryEnter(lifetime)) return;
            try
            {
                if (receiver != IntPtr.Zero) PostMessage(receiver, Wake, IntPtr.Zero, IntPtr.Zero);
            }
            finally { Monitor.Exit(lifetime); }
        }

        void Tick(object sender, EventArgs e)
        {
            Refresh();
        }

        void Refresh()
        {
            if (!Available) return;
            try
            {
                if (!active || mode == Off)
                {
                    timer.Stop();
                    HideWindow();
                    return;
                }
                int remaining = motion.Remaining(Stopwatch.GetTimestamp());
                if (remaining > 0) HideWindow();
                else Follow();
                // While stationary, poll only for visibility changes and cursor
                // warps by other applications. Physical movement wakes us directly.
                int interval = mode == Tracking ? 15 : remaining > 0 ? Math.Max(10, remaining) : 250;
                if (timer.Interval != interval) timer.Interval = interval;
                if (!timer.Enabled) timer.Start();
            }
            catch (Exception) { Dispose(); }
        }

        void Follow()
        {
            var cursor = new CursorInfo { size = CursorBytes };
            if (!GetCursorInfo(ref cursor) || (cursor.flags & 3) != 1)
            {
                HideWindow(); // Cursor hidden, suppressed for touch, or on another desktop.
                return;
            }

            Point p = cursor.position;
            if (visible && !window.DisplayChanged && p == previous) return;
            if (window.DisplayChanged || !monitor.Contains(p))
            {
                monitor = Screen.FromPoint(p).Bounds;
                // GetDpiForWindow reads the monitor containing this HWND, not the cursor.
                MoveWindow(Position(p, monitor, diameter), NoZOrder);
                int dpi;
                try { dpi = (int)GetDpiForWindow(WindowHandle); }
                catch (EntryPointNotFoundException) { dpi = 96; }
                int pixels = dpi > 0 ? (12 * dpi + 48) / 96 : 12;
                if (pixels != diameter) Upload(pixels);
                window.DisplayChanged = false;
            }

            MoveWindow(Position(p, monitor, diameter), visible ? NoZOrder : Show);
            previous = p;
            visible = true;
        }

        void MoveWindow(Point p, uint flags)
        {
            if (!SetWindowPos(WindowHandle, Topmost, p.X, p.Y, 0, 0, NoSize | NoActivate | flags))
                throw new InvalidOperationException();
        }

        void HideWindow()
        {
            if (visible) MoveWindow(Point.Empty, Hide | NoMove | NoZOrder);
            visible = false;
        }

        internal static Point Position(Point pointer, Rectangle monitor, int size)
        {
            // Anchor by the center. Below the hotspot leave room for the arrow tail.
            int dy = (8 * size + 6) / 12;
            int y = pointer.Y - dy - size / 2;
            bool below = y < monitor.Top;
            if (below) y = pointer.Y + dy - size / 2;
            int dx = ((below ? 22 : 13) * size + 6) / 12;
            int x = pointer.X + dx - size / 2;
            if (x + size > monitor.Right) x = pointer.X - dx - size / 2;
            return new Point(Math.Max(monitor.Left, Math.Min(monitor.Right - size, x)),
                             Math.Max(monitor.Top, Math.Min(monitor.Bottom - size, y)));
        }

        internal static Bitmap DrawBadge(int size)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            try { Paint(bitmap); return bitmap; }
            catch { bitmap.Dispose(); throw; }
        }

        static void Paint(Bitmap bitmap)
        {
            float s = bitmap.Width / 12f;
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var edge = new SolidBrush(Color.FromArgb(230, 20, 41, 48)))
            using (var center = new SolidBrush(Color.FromArgb(0, 217, 163)))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.FillEllipse(edge, 0f, 0f, 12 * s, 12 * s);
                g.FillEllipse(Brushes.White, s, s, 10 * s, 10 * s);
                g.FillEllipse(center, 2 * s, 2 * s, 8 * s, 8 * s);
            }
        }

        // A top-down 32-bit DIB preserves the premultiplied alpha on the rim.
        // Windows caches the result. A normal move only changes window position.
        void Upload(int size)
        {
            var header = new BitmapHeader {
                length = Marshal.SizeOf(typeof(BitmapHeader)), width = size,
                height = -size, planes = 1, bits = 32
            };
            IntPtr dc = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero, pixels;
            try
            {
                dib = CreateDIBSection(IntPtr.Zero, ref header, 0, out pixels, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || pixels == IntPtr.Zero) throw new InvalidOperationException();
                using (var bitmap = new Bitmap(size, size, size * 4, PixelFormat.Format32bppPArgb, pixels))
                    Paint(bitmap);
                dc = CreateCompatibleDC(IntPtr.Zero);
                if (dc == IntPtr.Zero) throw new InvalidOperationException();
                old = SelectObject(dc, dib);
                if (old == IntPtr.Zero || old == new IntPtr(-1)) throw new InvalidOperationException();
                var area = new Size(size, size);
                var origin = Point.Empty;
                var blend = new Blend { alpha = 255, format = 1 }; // AC_SRC_ALPHA
                if (!UpdateLayeredWindow(WindowHandle, IntPtr.Zero, IntPtr.Zero, ref area, dc,
                                         ref origin, 0, ref blend, 2)) // ULW_ALPHA
                    throw new InvalidOperationException();
                diameter = size;
            }
            finally
            {
                if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
                if (dc != IntPtr.Zero) DeleteDC(dc);
                if (dib != IntPtr.Zero) DeleteObject(dib);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Available = false;
            motion.Configure(false, Off);
            // Serialize the final asynchronous post with handle destruction.
            lock (lifetime) receiver = IntPtr.Zero;
            window.Movement = null;
            timer.Tick -= Tick;
            timer.Dispose();
            if (WindowHandle != IntPtr.Zero) window.DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CursorInfo
        {
            public int size, flags;
            public IntPtr cursor;
            public Point position;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BitmapHeader
        {
            public int length, width, height;
            public ushort planes, bits;
            public uint compression, imageSize;
            public int xResolution, yResolution;
            public uint used, important;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Blend { public byte operation, flags, alpha, format; }

        [DllImport("user32.dll")]
        static extern bool GetCursorInfo(ref CursorInfo cursor);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr destDC, IntPtr position,
            ref Size dimensions, IntPtr sourceDC, ref Point source, uint key, ref Blend blend, uint flags);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader info, uint usage,
            out IntPtr pixels, IntPtr map, uint offset);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);
    }
}
