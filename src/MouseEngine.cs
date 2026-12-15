using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace FlipMouse
{
    [Flags]
    internal enum Options { None = 0, Swap = 1, Scroll = 2, Keys = 4 }
    internal enum Command : uint { Toggle = 0x8040, Pause, Swap, Scroll, Keys, Stop, Speed }

    internal sealed class Snapshot
    {
        public bool Active, Recovering;
        public Options Options;
        public string Shortcut, Warning, Detail;
    }

    internal sealed partial class MouseEngine : IDisposable
    {
        private const int ToggleId = 1, KeyId = 2;
        private readonly Thread worker;
        private readonly Action<Snapshot> notify;
        private readonly Native.MouseProc callback;
        private readonly IOutput output;
        private readonly ButtonSwap buttons;
        private readonly Action moved;
        private int speed;
        private readonly bool[] keyHeld = new bool[2];
        private readonly ManualResetEventSlim ready = new ManualResetEventSlim();
        private uint threadId;
        private string shortcut, warning;
        private Options options;
        private Mapper mapper;
        private IntPtr hook;
        private UIntPtr timer;
        private bool keysRegistered, enabled, inCallback, disposed;
        private const int MonitorPeriod = 150;
        private UIntPtr monitor;
        private Native.Point lastPosition;
        private bool hasPosition, receivedMove, missedButton, lastRecovering;
        private int missingCallbacks, quietSamples, retryDelay, movementFailures, noticeTicks;
        private int releaseRetries;
        private string pausedBy;

        public MouseEngine(Options settings, Action<Snapshot> notify, IOutput output,
                           ButtonSwap buttons = null, Action moved = null, int speed = 100)
        {
            this.options = settings;
            this.buttons = buttons;
            this.moved = moved;
            this.speed = speed;
            this.notify = notify;
            this.output = output;
            callback = OnMouse;
            worker = new Thread(Run) { IsBackground = true, Name = "FlipMouse input",
                Priority = ThreadPriority.AboveNormal };
        }

        public void Start()
        {
            worker.Start();
            ready.Wait();
        }

        public void Post(Command command)
        {
            Native.PostThreadMessage(threadId, (uint)command, UIntPtr.Zero, IntPtr.Zero);
        }

        public void ChangeSpeed(int value)
        {
            Native.PostThreadMessage(threadId, (uint)Command.Speed, UIntPtr.Zero, new IntPtr(value));
        }

        private void SyncButtons()
        {
            if (buttons == null) return;
            buttons.Apply(enabled && hook != IntPtr.Zero && (options & Options.Swap) != 0);
            UpdateMonitor();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (worker.IsAlive)
            {
                Post(Command.Stop);
                worker.Join(2000);
            }
            ready.Dispose();
        }

        private bool Recovering
        {
            get { return enabled && (hook == IntPtr.Zero || movementFailures >= 3 || missingCallbacks >= 2); }
        }

        private void Publish()
        {
            lastRecovering = Recovering;
            string detail = !enabled ? pausedBy : (noticeTicks > 0 ? "按键或滚轮受限，方向仍已校正" : null);
            if (buttons != null && buttons.Waiting) detail = "松开鼠标后切换左右键";
            notify(new Snapshot { Active = enabled && !lastRecovering, Recovering = lastRecovering,
                                  Options = options, Shortcut = shortcut, Detail = detail,
                                  Warning = warning ?? (buttons != null ? buttons.Warning : null) });
        }

        private bool RegisterToggle()
        {
            if (shortcut != null) return true;
            if (Native.RegisterHotKey(IntPtr.Zero, ToggleId, Native.NoRepeat | 3, 0x20))
                shortcut = "Ctrl + Alt + 空格";
            else if (Native.RegisterHotKey(IntPtr.Zero, ToggleId, Native.NoRepeat | 3, 0x79))
                shortcut = "Ctrl + Alt + F10";
            else if (Native.RegisterHotKey(IntPtr.Zero, ToggleId, Native.NoRepeat | 6, 0x7A))
                shortcut = "Ctrl + Shift + F11";
            return shortcut != null;
        }

        private void Enable()
        {
            warning = null;
            pausedBy = null;
            if (!RegisterToggle())
            {
                warning = "切换快捷键均被占用。请释放 Ctrl + Alt + 空格后重新开启。";
                return;
            }
            if (mapper == null) mapper = new Mapper(output);
            ApplyOptions();
            enabled = true;
            movementFailures = missingCallbacks = quietSamples = noticeTicks = retryDelay = 0;
            missedButton = receivedMove = false;
            hasPosition = Native.GetCursorPos(out lastPosition);
            if (hook == IntPtr.Zero) InstallHook();
            SyncButtons();
            UpdateMonitor();
            UpdateKeys();
        }

        private void InstallHook()
        {
            hook = Native.Install(14, callback, Native.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                warning = "鼠标校正暂时不可用，正在重试。Windows 错误 " + Marshal.GetLastWin32Error() + "。";
                retryDelay = 10;
            }
        }

        private bool RemoveHook()
        {
            if (hook == IntPtr.Zero) return true;
            if (!Native.UnhookWindowsHookEx(hook))
            {
                int error = Marshal.GetLastWin32Error();
                // A timed-out hook may have already been discarded by the OS.
                if (error != 1404 && error != 6) return false;
            }
            hook = IntPtr.Zero;
            return true;
        }

        private void ApplyOptions()
        {
            if (mapper == null) return;
            mapper.Speed = speed;
            mapper.Scroll = (options & Options.Scroll) != 0;
        }

        private void UpdateKeys()
        {
            bool wantKeys = enabled && hook != IntPtr.Zero && (options & Options.Keys) != 0;
            if (wantKeys == keysRegistered) return;
            if (wantKeys)
            {
                bool left = Native.RegisterHotKey(IntPtr.Zero, KeyId, Native.NoRepeat, Native.F8);
                if (left && Native.RegisterHotKey(IntPtr.Zero, KeyId + 1, Native.NoRepeat, Native.F9))
                {
                    keysRegistered = true;
                    return;
                }
                if (left) Native.UnregisterHotKey(IntPtr.Zero, KeyId);
                options &= ~Options.Keys;
                warning = "F8 或 F9 已被占用，键盘代点未开启。";
                return;
            }

            for (int i = 0; i < 2; ++i)
            {
                Native.UnregisterHotKey(IntPtr.Zero, KeyId + i);
                ReleaseKey(i);
            }
            StopTimer();
            keysRegistered = false;
        }

        private void Disable()
        {
            enabled = false;
            releaseRetries = 2;
            RemoveHook();
            UpdateKeys();
            if (mapper != null && !mapper.ReleaseAll())
                warning = "正在重试释放按键，请切换回普通窗口。";
            SyncButtons();
            UpdateMonitor();
        }

        private void PressKey(int index)
        {
            if (!keysRegistered || !enabled) return;
            // MOD_NOREPEAT: another hotkey message is a new press, even if the
            // previous key-up occurred between timer ticks.
            ReleaseKey(index);
            if (!mapper.Key(index, true)) { missedButton = true; return; }
            keyHeld[index] = true;
            if (timer == UIntPtr.Zero)
                timer = Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, 10, IntPtr.Zero);
            if (timer == UIntPtr.Zero) ReleaseKey(index);
        }

        private void ReleaseKey(int index)
        {
            if (!keyHeld[index]) return;
            keyHeld[index] = false;
            if (!mapper.Key(index, false)) missedButton = true;
        }

        private void StopTimer()
        {
            if (timer != UIntPtr.Zero) Native.KillTimer(IntPtr.Zero, timer);
            timer = UIntPtr.Zero;
        }

        private void CheckKeys()
        {
            // Only query F8/F9 while a registered hotkey is held. No keyboard hook.
            for (int i = 0; i < 2; ++i)
                if (keyHeld[i] && Native.GetAsyncKeyState(Native.F8 + i) >= 0) ReleaseKey(i);
            if (!keyHeld[0] && !keyHeld[1]) StopTimer();
        }

        private void UpdateMonitor()
        {
            bool needed = enabled || (mapper != null && mapper.HasPendingReleases) ||
                          (buttons != null && buttons.Waiting);
            if (needed && monitor == UIntPtr.Zero)
                monitor = Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, MonitorPeriod, IntPtr.Zero);
            else if (!needed && monitor != UIntPtr.Zero)
            {
                Native.KillTimer(IntPtr.Zero, monitor);
                monitor = UIntPtr.Zero;
            }
        }

        // Windows may silently drop a low-level hook. Look for a pattern of
        // changed positions without movement callbacks, never for inactivity.
        // A single app-initiated cursor warp is not evidence of a lost hook.
        private void ObservePosition(bool readable, Native.Point position)
        {
            if (!enabled) return;
            if (retryDelay > 0) --retryDelay;
            if (!readable || !hasPosition || receivedMove)
                missingCallbacks = quietSamples = 0;
            else if (position.x != lastPosition.x || position.y != lastPosition.y)
            {
                ++missingCallbacks;
                quietSamples = 0;
            }
            else if (++quietSamples >= 6) missingCallbacks = 0;
            receivedMove = false;
            lastPosition = position;
            hasPosition = readable;

            if (retryDelay > 0 || (hook != IntPtr.Zero && missingCallbacks < 2)) return;
            // Keep existing drag ownership and keyboard registration across repair.
            // Never stack two hooks or reactivate an explicitly paused session.
            retryDelay = 20;
            if (!RemoveHook()) return;
            missingCallbacks = quietSamples = 0;
            warning = null;
            InstallHook();
            UpdateKeys();
            SyncButtons();
        }

        private void CheckHealth()
        {
            if (buttons != null && buttons.Waiting)
            {
                string oldWarning = buttons.Warning;
                SyncButtons();
                if (!buttons.Waiting || oldWarning != buttons.Warning) Publish();
            }
            if (mapper != null && mapper.HasPendingReleases)
            {
                bool released = mapper.RetryReleases();
                if (!enabled && (released || --releaseRetries <= 0))
                {
                    // After unhooking we cannot see new physical presses. Never send
                    // stale releases into a later unrelated drag.
                    if (!released) mapper = null;
                    warning = released ? null : "请在普通窗口内按下并松开鼠标左右键。";
                    Publish();
                }
            }
            if (!enabled) { UpdateMonitor(); return; }
            bool wasNotifying = noticeTicks > 0;
            if (missedButton) noticeTicks = 24;
            else if (noticeTicks > 0) --noticeTicks;
            missedButton = false;
            Native.Point p;
            bool readable = Native.GetCursorPos(out p);
            string previousWarning = warning;
            ObservePosition(readable, p);
            if (lastRecovering != Recovering || wasNotifying != (noticeTicks > 0) ||
                previousWarning != warning) Publish();
        }

        private bool HandleInput(int message, ref Native.MouseEvent e)
        {
            if (message == Native.Move)
            {
                Native.Point current;
                bool done = Native.GetCursorPos(out current) &&
                            mapper.Move(current.x, current.y, e.pt.x, e.pt.y);
                movementFailures = done ? 0 : Math.Min(movementFailures + 1, 3);
                if (done && moved != null && (current.x != e.pt.x || current.y != e.pt.y)) moved();
                return done;
            }
            bool handled = mapper.Mouse(message, e.data);
            if (mapper.Failed) missedButton = true;
            return handled;
        }

        internal static bool IsPhysical(uint flags, UIntPtr extra)
        {
            uint tag = unchecked((uint)extra.ToUInt64());
            // Pass through automation, our own output, and promoted pen/touch input.
            return (flags & 3) == 0 && tag != Native.OutputTag && (tag & 0xFFFFFF00) != 0xFF515700;
        }

        private IntPtr OnMouse(int code, IntPtr msg, ref Native.MouseEvent e)
        {
            if (code != 0) return Native.CallNextHookEx(IntPtr.Zero, code, msg, ref e);
            int message = unchecked((int)msg.ToInt64());
            // Buttons, double-clicks and drag releases always go straight to Windows.
            // Only motion and wheel packets are eligible for transformation.
            if (message != Native.Move && message != 0x20A && message != 0x20E)
                return Native.CallNextHookEx(IntPtr.Zero, code, msg, ref e);
            if (message == Native.Move) receivedMove = true;
#if INTEGRATION_TEST
            // Test builds handle only synthetic probes. Never intercept a user's mouse.
            bool handle = e.extra == new UIntPtr(0x54455354);
#else
            bool handle = IsPhysical(e.flags, e.extra);
#endif
            if (hook != IntPtr.Zero && enabled && !inCallback && handle)
            {
                inCallback = true;
                try
                {
                    if (HandleInput(message, ref e)) return new IntPtr(1);
                }
                catch (Exception)
                {
                    // A rejected event falls through. Keep processing later events.
                    if (message == Native.Move) movementFailures = 3;
                    else missedButton = true;
                }
                finally { inCallback = false; }
            }
            return Native.CallNextHookEx(IntPtr.Zero, code, msg, ref e);
        }

        private void Run()
        {
            try
            {
                Native.Msg msg;
                Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, 0);
                threadId = Native.GetCurrentThreadId();
                ready.Set();
                Enable();
                Publish();

                while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == Native.Timer)
                    {
                        if (msg.wParam == timer && timer != UIntPtr.Zero) CheckKeys();
                        else if (msg.wParam == monitor && monitor != UIntPtr.Zero) CheckHealth();
                        continue;
                    }
                    bool byShortcut = msg.message == Native.Hotkey;
                    if (byShortcut)
                    {
                        uint id = msg.wParam.ToUInt32();
                        if (id == KeyId || id == KeyId + 1) { PressKey((int)id - KeyId); continue; }
                        if (id != ToggleId) continue;
                        msg.message = (uint)Command.Toggle;
                    }
                    Command action = (Command)msg.message;
                    if (action == Command.Stop) break;
                    if (action == Command.Speed)
                    {
                        speed = Math.Max(75, Math.Min(175, msg.lParam.ToInt32()));
                        ApplyOptions();
                        continue;
                    }
                    if (action == Command.Pause || action == Command.Toggle)
                    {
                        warning = null;
                        if (enabled)
                        {
                            pausedBy = byShortcut ? "已用快捷键暂停，按键朝前" :
                                action == Command.Pause ? "已按 Esc 暂停，按键朝前" : "已手动暂停，鼠标按键朝前";
                            Disable();
                        }
                        else if (action == Command.Toggle) Enable();
                    }
                    else if (action == Command.Swap || action == Command.Scroll || action == Command.Keys)
                    {
                        warning = null;
                        options ^= action == Command.Swap ? Options.Swap :
                                   action == Command.Scroll ? Options.Scroll : Options.Keys;
                        ApplyOptions();
                        UpdateKeys();
                        if (action == Command.Swap) SyncButtons();
                    }
                    else continue;
                    Publish();
                }
            }
            catch (Exception ex)
            {
                enabled = false;
                warning = "鼠标校正已停止，请重启软件。" + ex.Message;
                Publish();
            }
            finally
            {
                Disable();
                if (monitor != UIntPtr.Zero) Native.KillTimer(IntPtr.Zero, monitor);
                if (shortcut != null) Native.UnregisterHotKey(IntPtr.Zero, ToggleId);
                if (!ready.IsSet) ready.Set();
            }
        }
    }
}
