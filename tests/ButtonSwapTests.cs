namespace FlipMouse
{
    // Only exercise the ownership policy. No calls to user32 or the guard process.
    internal static class ButtonSwapTests
    {
        static int checks;

        sealed class Fake : IButtons
        {
            public bool Swapped { get; set; }
            public bool Held { get; set; }
            public bool Busy, HoldOnArm, Armed, Original, IgnoreSet, ReportFailure;
            public string Calls = "";

            public bool Arm(bool original)
            {
                Calls += original ? "arm1 " : "arm0 ";
                if (Busy) return false;
                if (Armed || original != Swapped) throw new System.Exception("invalid acquisition");
                Original = original;
                Armed = true;
                if (HoldOnArm) Held = true;
                return true;
            }

            public bool Set(bool value)
            {
                if (!Armed || Held) throw new System.Exception("unsafe change");
                Calls += value ? "set1 " : "set0 ";
                if (!IgnoreSet) Swapped = value;
                return !ReportFailure;
            }

            public void Disarm()
            {
                if (!Armed || Original != Swapped) throw new System.Exception("unsafe release");
                Armed = false;
                Calls += "off ";
            }

            public void Expect(string sequence)
            {
                Check(Calls.Trim() == sequence, "expected [" + sequence + "] got [" + Calls.Trim() + "]");
                Calls = "";
            }
        }

        static void Check(bool ok, string description)
        {
            ++checks;
            if (!ok) throw new System.Exception(description);
        }

        static void State(ButtonSwap swap, bool waiting, bool warning)
        {
            Check(swap.Waiting == waiting, "unexpected waiting state");
            Check(!string.IsNullOrEmpty(swap.Warning) == warning, "unexpected warning state");
        }

        static void RoundTrip(bool original)
        {
            var sys = new Fake { Swapped = original };
            var swap = new ButtonSwap(sys);
            swap.Apply(false);
            sys.Expect("");
            swap.Apply(true);
            swap.Apply(true);
            State(swap, false, false);
            Check(sys.Armed && sys.Swapped != original, "enable must invert once");
            sys.Expect(original ? "arm1 set0" : "arm0 set1");
            swap.Apply(false);
            swap.Apply(false);
            State(swap, false, false);
            Check(!sys.Armed && sys.Swapped == original, "original setting not restored");
            sys.Expect(original ? "set1 off" : "set0 off");

            // A new session should respect a changed user preference.
            sys.Swapped = !original;
            swap.Apply(true);
            sys.Expect(original ? "arm0 set1" : "arm1 set0");
            sys.Swapped = !original; // already restored by another application
            swap.Apply(false);
            sys.Expect("off");
            Check(!sys.Armed && sys.Swapped != original, "external restore overwritten");
        }

        static void Drag()
        {
            var sys = new Fake { Held = true };
            var swap = new ButtonSwap(sys);
            swap.Apply(true);
            State(swap, true, false);
            swap.Apply(false); // request cancelled before mouse-up
            State(swap, false, false);
            sys.Expect("");
            sys.Held = false;
            sys.HoldOnArm = true; // a fresh press during guard activation
            swap.Apply(true);
            State(swap, true, false);
            sys.Expect("arm0 off");
            Check(!sys.Swapped && !sys.Armed, "guard must not outlive cancelled acquisition");
            sys.HoldOnArm = sys.Held = false;
            swap.Apply(true);
            State(swap, false, false);
            sys.Expect("arm0 set1");
            sys.Held = true;
            swap.Apply(false);
            swap.Apply(false);
            State(swap, true, false);
            Check(sys.Armed && sys.Swapped, "drag lost ownership");
            sys.Expect("");
            sys.Held = false;
            swap.Apply(false);
            State(swap, false, false);
            sys.Expect("set0 off");
        }

        static void Failure()
        {
            var sys = new Fake { Busy = true };
            var swap = new ButtonSwap(sys);
            swap.Apply(true);
            State(swap, false, true);
            Check(!sys.Armed && !sys.Swapped, "change without protection");
            sys.Expect("arm0");
            sys.Busy = false;
            sys.IgnoreSet = true; // reported success, unchanged on readback
            swap.Apply(true);
            State(swap, false, true);
            sys.Expect("arm0 set1 off");
            Check(!sys.Armed && !sys.Swapped, "failed activation retained ownership");
            sys.IgnoreSet = false;
            sys.ReportFailure = true; // readback confirms the change
            swap.Apply(true);
            State(swap, false, false);
            sys.Expect("arm0 set1");
            sys.IgnoreSet = true;
            swap.Apply(false);
            State(swap, true, true);
            sys.Expect("set0");
            Check(sys.Armed && sys.Swapped, "failed restore lost protection");
            sys.Held = true;
            swap.Apply(false);
            State(swap, true, false);
            sys.Expect("");
            sys.Held = sys.IgnoreSet = sys.ReportFailure = false;
            swap.Apply(false);
            State(swap, false, false);
            sys.Expect("set0 off");
            Check(!sys.Armed && !sys.Swapped, "restore retry failed");
        }

        static int Main()
        {
            try
            {
                RoundTrip(false);
                RoundTrip(true);
                Drag();
                Failure();
                System.Console.WriteLine("PASS: {0} button-swap checks with fake controls.", checks);
                return 0;
            }
            catch (System.Exception ex)
            {
                System.Console.Error.WriteLine("FAIL: " + ex.Message);
                return 1;
            }
        }
    }
}
