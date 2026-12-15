using System;
using System.Runtime.InteropServices;

namespace FlipMouse
{
    internal sealed class Native : IOutput
    {
        internal const uint OutputTag = 0x464D3138;
        internal const uint Hotkey = 0x0312, Timer = 0x113, NoRepeat = 0x4000;
        internal const int F8 = 0x77, F9 = 0x78;
        internal const int Move = 0x200;
        internal static readonly int InputSize = Marshal.SizeOf(typeof(Input));

        [StructLayout(LayoutKind.Sequential)]
        internal struct Point { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseEvent
        {
            public Point pt;
            public uint data, flags, time;
            public UIntPtr extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Msg
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public Point pt;
            public uint reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseInput
        {
            public int dx, dy;
            public uint mouseData, flags, time;
            public UIntPtr extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Input
        {
            public uint type;
            public MouseInput mouse;
        }

        internal delegate IntPtr MouseProc(int code, IntPtr msg, ref MouseEvent e);

        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        internal static extern IntPtr Install(int id, MouseProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr msg, ref MouseEvent e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr GetModuleHandle(string module);
        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        internal static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        internal static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint SendInput(uint count, ref Input input, int size);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PostThreadMessage(uint thread, uint msg, UIntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        internal static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr callback);
        [DllImport("user32.dll")]
        internal static extern bool KillTimer(IntPtr hwnd, UIntPtr id);
        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);

        public bool Swapped { get { return GetSystemMetrics(23) != 0; } }
        public bool SetPosition(int x, int y) { return SetCursorPos(x, y); }

        public bool Send(uint flags, int data)
        {
            Input input = new Input();
            input.mouse.flags = flags;
            input.mouse.mouseData = unchecked((uint)data);
            input.mouse.extra = new UIntPtr(OutputTag);
            return SendInput(1, ref input, InputSize) == 1;
        }
    }
}
