using System;
using System.Collections.Generic;

namespace FlipMouse
{
    // No hooks or native calls. Each test records only the requested output.
    internal static class MappingTests
    {
        const int LDown = 0x201, LUp = 0x202, RDown = 0x204, RUp = 0x205;
        const int Wheel = 0x20A, HWheel = 0x20E;
        const uint LeftDown = 0x02, LeftUp = 0x04, RightDown = 0x08, RightUp = 0x10;
        const uint Vertical = 0x0800, Horizontal = 0x1000;
        static int checks;

        sealed class Recorder : IOutput
        {
            public bool Swapped { get; set; }
            public bool Succeed = true;
            public uint FailFlags;
            public int X, Y;
            public readonly List<string> Calls = new List<string>();

            public bool SetPosition(int x, int y)
            {
                if (Succeed) { X = x; Y = y; }
                Calls.Add(Position(x, y));
                return Succeed;
            }

            public bool Send(uint flags, int data)
            {
                Calls.Add(Event(flags, data));
                return Succeed && (flags & FailFlags) == 0;
            }

            public void Expect(params string[] expected)
            {
                string actual = String.Join(", ", Calls);
                string want = String.Join(", ", expected);
                Check(actual == want, "expected [" + want + "], got [" + actual + "]");
                Calls.Clear();
            }

            public void ExpectUnordered(params string[] expected)
            {
                Calls.Sort(StringComparer.Ordinal);
                Array.Sort(expected, StringComparer.Ordinal);
                Expect(expected);
            }
        }

        static void Check(bool ok, string detail)
        {
            ++checks;
            if (!ok) throw new Exception(detail);
        }

        static string Position(int x, int y) { return "move(" + x + "," + y + ")"; }
        static string Event(uint flags, int data = 0) { return "send(" + flags + "," + data + ")"; }
        static uint Delta(int delta) { return unchecked((uint)delta << 16); }

        static void Movement()
        {
            var output = new Recorder();
            var m = new Mapper(output);
            Check(m.Speed == 100, "default speed");
            Check(m.Move(100, 200, 108, 197), "diagonal move");
            Check(m.Move(0, 0, -8, -3), "leave top-left corner");
            Check(m.Move(1919, 1079, 1920, 1081), "leave bottom-right corner");
            Check(m.Move(-800, -90, -801, -88), "negative monitor coordinates");
            Check(m.Move(-2, 100, -6, 100), "cross origin on two monitors");
            Check(m.Move(32, 64, 32, 64), "zero movement");
            output.Expect(Position(92, 203), Position(8, 3), Position(1918, 1077),
                          Position(-799, -92), Position(2, 100));
            Check(!m.Failed, "successful moves marked failed");
        }

        static void Scrolling()
        {
            var output = new Recorder();
            var m = new Mapper(output);
            Check(m.Scroll, "wheel correction default");
            Check(m.Mouse(Wheel, Delta(120)), "wheel notch");
            Check(m.Mouse(Wheel, Delta(-15)), "negative partial notch");
            Check(m.Mouse(HWheel, Delta(1)), "horizontal fine wheel");
            Check(m.Mouse(HWheel, Delta(-240)), "horizontal multiple notches");
            m.Scroll = false;
            Check(!m.Mouse(Wheel, Delta(120)), "disabled wheel correction");
            Check(!m.Mouse(HWheel, Delta(-120)), "disabled horizontal wheel correction");
            output.Expect(Event(Vertical, -120), Event(Vertical, 15),
                          Event(Horizontal, -1), Event(Horizontal, 240));
            Check(!m.Failed, "disabled wheel marked failed");
        }

        static void FractionalMovement()
        {
            foreach (int speed in new[] { 75, 100, 125, 150, 175 })
            foreach (int sign in new[] { 1, -1 })
            {
                var o = new Recorder();
                var m = new Mapper(o) { Speed = speed };
                // Odd step counts leave fractional pixels on both axes. Move Y less
                // often to catch an accidental shared remainder between the axes.
                for (int i = 1; i <= 13; i++)
                {
                    int dy = (i % 2) * sign;
                    Check(m.Move(o.X, o.Y, o.X + sign, o.Y - dy) && !m.Failed,
                          "consume small move at " + speed);
                    Check(o.X == -sign * i * speed / 100 && o.Y == sign * ((i + 1) / 2) * speed / 100,
                          "cumulative motion at " + speed + " step " + i);
                }
                for (int i = 13; i >= 1; i--)
                {
                    int dy = (i % 2) * sign;
                    Check(m.Move(o.X, o.Y, o.X - sign, o.Y + dy), "reverse motion at " + speed);
                }
                Check(o.X == 0 && o.Y == 0, "round trip must not drift at " + speed);
            }
        }

        static void SpeedChanges()
        {
            var output = new Recorder();
            var m = new Mapper(output) { Speed = 75 };
            Check(m.Move(0, 0, 1, -1), "subpixel event suppressed");
            output.Expect();
            m.Speed = 75;
            Check(m.Move(0, 0, 1, -1), "same speed keeps signed fractions");
            output.Expect(Position(-1, 1));
            m.Speed = 150;
            Check(m.Move(0, 0, 1, -1), "new speed clears both fractions");
            output.Expect(Position(-1, 1));
            m.Speed = 100;
            m.Speed = 150;
            Check(m.Move(0, 0, 1, -1), "reset even without a move at intermediate speed");
            output.Expect(Position(-1, 1));
            Check(m.ReleaseAll() && m.Move(0, 0, 1, -1), "pause clears fractions");
            output.Expect(Position(-1, 1));
            m.Speed = -1;
            Check(m.Speed == 75 && m.Move(-10, 10, -6, 2), "lower speed limit");
            m.Speed = 999;
            Check(m.Speed == 175 && m.Move(-10, 10, -6, 2), "upper speed limit");
            output.Expect(Position(-13, 16), Position(-17, 24));
        }

        static void NativeButtons()
        {
            var output = new Recorder { Succeed = false };
            var m = new Mapper(output);
            foreach (bool swapped in new[] { false, true })
            foreach (bool scroll in new[] { true, false })
            {
                output.Swapped = swapped;
                m.Scroll = scroll;
                foreach (int message in new[] { LDown, LDown, RDown, LUp, RUp, 0x203, 0x206, 0x207,
                                                0x208, 0x209, 0x20B, 0x20C, 0x20D, 0x200, 0x1234 })
                    Check(!m.Mouse(message, 1u << 16) && !m.Failed, "always pass through " + message);
                Check(!m.Mouse(LDown, 0) && m.ReleaseAll() && !m.HasPendingReleases, "no physical holds");
                output.Expect();
            }
            output.Succeed = true;
            Check(m.Key(0, true), "keyboard drag while system buttons swapped");
            Check(!m.Mouse(RDown, 0) && !m.Mouse(RUp, 0), "no physical interception during keyboard drag");
            Check(m.Key(0, false), "keyboard still owns its release");
            output.Expect(Event(RightDown), Event(RightUp));
        }

        static void Keyboard()
        {
            var output = new Recorder();
            var m = new Mapper(output);
            Check(m.Key(0, true) && m.Key(0, false), "F8 left click");
            Check(m.Key(1, true) && m.Key(1, false), "F9 right click");
            output.Expect(Event(LeftDown), Event(LeftUp), Event(RightDown), Event(RightUp));

            output.Swapped = true;
            Check(m.Key(0, true) && m.Key(0, true), "F8 press and repeat after swap");
            Check(m.Move(-7, 10, -5, 7) && m.Key(0, false), "F8 drag after swap");
            Check(m.Key(1, true) && m.Key(1, false), "F9 after swap");
            output.Expect(Event(RightDown), Position(-9, 13), Event(RightUp), Event(LeftDown), Event(LeftUp));

            Check(m.Key(0, true), "start before system swap change");
            output.Swapped = false;
            Check(m.Key(0, false), "release original physical button");
            output.Expect(Event(RightDown), Event(RightUp));
            Check(m.Key(0, true), "first key pressed");
            output.Swapped = true;
            Check(m.Key(1, true) && m.Key(0, false), "both keys now hold same physical button");
            output.Expect(Event(LeftDown));
            Check(m.ReleaseAll() && m.ReleaseAll() && !m.Failed, "idempotent cleanup");
            output.Expect(Event(LeftUp));
        }

        static void TransientFailures()
        {
            var output = new Recorder { Succeed = false, Swapped = true };
            var m = new Mapper(output) { Speed = 175 };
            Check(!m.Move(0, 0, 1, -1) && m.Failed, "positioning failure");
            Check(m.Move(3, 1, 3, 1) && !m.Failed, "zero movement clears old failure");
            Check(!m.Mouse(Wheel, Delta(30)) && m.Failed, "scroll failure");
            Check(!m.Mouse(LDown, 0) && !m.Failed, "physical button clears old failure");
            Check(!m.Key(0, true) && m.Failed, "key down failure");
            Check(!m.Key(0, false) && !m.Failed, "unmatched key up clears old failure");
            Check(!m.Key(1, true) && m.Failed, "second key down failure");
            Check(!m.HasPendingReleases && m.ReleaseAll() && !m.Failed, "no up owed for failed down");
            output.Succeed = true;
            Check(m.Move(0, 0, 1, -1) && !m.Failed, "movement resumes");
            Check(m.Key(1, true) && m.Key(1, false) && !m.Failed, "keyboard resumes");
            output.Expect(Position(-1, 1), Event(Vertical, -30), Event(RightDown), Event(LeftDown),
                          Position(-1, 1), Event(LeftDown), Event(LeftUp));
        }

        static void IsolatedRetries()
        {
            var output = new Recorder { Swapped = true };
            var m = new Mapper(output);
            Check(m.Key(0, true) && m.Key(1, true), "hold both shortcuts");
            output.FailFlags = LeftUp;
            Check(!m.Key(1, false) && m.Failed && m.HasPendingReleases, "F9 up failed under swap");
            Check(m.Move(3, 5, 5, 1) && !m.Failed && m.HasPendingReleases, "move while retry pending");
            Check(!m.RetryReleases() && m.Failed && m.HasPendingReleases, "failed retry stays pending");
            output.Expect(Event(RightDown), Event(LeftDown), Event(LeftUp), Position(1, 9), Event(LeftUp));
            output.FailFlags = 0;
            output.Swapped = false;
            Check(m.RetryReleases() && !m.Failed && !m.HasPendingReleases, "retry original physical up");
            Check(m.RetryReleases() && m.Key(0, true), "other drag still held");
            output.Expect(Event(LeftUp));
            Check(m.Key(0, false), "other drag released by its owner");
            output.Expect(Event(RightUp));

            Check(m.Key(0, true) && m.Key(1, true), "hold both keys");
            output.Succeed = false;
            Check(!m.ReleaseAll() && m.Failed && m.HasPendingReleases, "cleanup queues both releases");
            output.ExpectUnordered(Event(LeftDown), Event(RightDown), Event(LeftUp), Event(RightUp));
            output.Succeed = true;
            output.FailFlags = LeftUp;
            Check(!m.RetryReleases() && m.HasPendingReleases && m.Failed, "one retry still failed");
            output.ExpectUnordered(Event(LeftUp), Event(RightUp));
            output.FailFlags = 0;
            Check(m.ReleaseAll() && !m.Failed && !m.HasPendingReleases, "cleanup retries only remaining up");
            output.Expect(Event(LeftUp));
        }

        static void PressAfterFailedRelease()
        {
            var output = new Recorder { Swapped = true };
            var m = new Mapper(output);
            foreach (bool retryWorks in new[] { true, false })
            {
                Check(m.Key(0, true), "initial F8 press");
                output.FailFlags = RightUp;
                Check(!m.Key(0, false) && m.HasPendingReleases, "F8 up failed");
                if (retryWorks) output.FailFlags = 0;
                Check(m.Key(0, true) && !m.Failed && !m.HasPendingReleases, "fresh F8 press");
                output.FailFlags = 0;
                Check(m.RetryReleases(), "timer must not interrupt new drag");
                output.Expect(Event(RightDown), Event(RightUp), Event(RightUp), Event(RightDown));
                Check(m.Key(0, false), "release second press");
                output.Expect(Event(RightUp));
            }
        }

        internal static int Main()
        {
            try
            {
                Movement();
                FractionalMovement();
                SpeedChanges();
                Scrolling();
                NativeButtons();
                Keyboard();
                TransientFailures();
                IsolatedRetries();
                PressAfterFailedRelease();
                Console.WriteLine("PASS: {0} mapping checks, simulated output only.", checks);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL at check {0}: {1}", checks, ex);
                return 1;
            }
        }
    }
}
