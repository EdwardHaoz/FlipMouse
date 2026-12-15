namespace FlipMouse
{
    internal interface IOutput
    {
        bool SetPosition(int x, int y);
        bool Send(uint flags, int data);
        bool Swapped { get; }
    }

    // The input thread owns all state. No I/O, allocations or UI on the movement path.
    internal sealed class Mapper
    {
        private readonly IOutput output;
        private int speed = 100, remainderX, remainderY;
        private const int Left = 1, Right = 2;
        // Each keyboard shortcut remembers its physical output button until key-up.
        private readonly int[] held = new int[2];
        private int pendingReleases;

        public bool Scroll = true;
        public bool Failed { get; private set; }
        public bool HasPendingReleases { get { return pendingReleases != 0; } }

        public int Speed
        {
            get { return speed; }
            set
            {
                int percent = value < 75 ? 75 : (value > 175 ? 175 : value);
                if (percent == speed) return;
                speed = percent;
                remainderX = remainderY = 0;
            }
        }

        public Mapper(IOutput output) { this.output = output; }

        private bool Check(bool ok)
        {
            if (!ok) Failed = true;
            return ok;
        }

        private int Scale(int delta, ref int remainder)
        {
            // Carry signed hundredths of a pixel so fine motion is reversible.
            long total = (long)delta * speed + remainder;
            int pixels = (int)(total / 100);
            remainder = (int)(total - pixels * 100L);
            return pixels;
        }

        public bool Move(int currentX, int currentY, int nextX, int nextY)
        {
            Failed = false;
            // Mirror the proposed pixel delta without applying Windows acceleration twice.
            int dx = currentX - nextX, dy = currentY - nextY;
            if (speed != 100)
            {
                dx = Scale(dx, ref remainderX);
                dy = Scale(dy, ref remainderY);
            }
            // Even a subpixel movement must suppress the original mouse event.
            if (dx == 0 && dy == 0) return true;
            if (output.SetPosition(currentX + dx, currentY + dy)) return true;
            remainderX = remainderY = 0;
            return Check(false);
        }

        public bool Mouse(int message, uint mouseData)
        {
            Failed = false;
            // Windows handles every physical button, including the system primary-button swap.
            if (!Scroll || (message != 0x20A && message != 0x20E)) return false;
            int delta = unchecked((short)(mouseData >> 16));
            return Check(output.Send(message == 0x20A ? 0x800u : 0x1000u, -delta));
        }

        public bool Key(int index, bool down)
        {
            Failed = false;
            int button = held[index];
            if (!down)
            {
                if (button == 0) return false;
                held[index] = 0;
                return held[1 - index] == button || Check(SendUp(button));
            }

            if (button != 0) return true;
            bool right = (index == 1) ^ output.Swapped;
            button = right ? Right : Left;
            // A system swap during a drag can put both shortcuts on the same button.
            if (held[1 - index] != button)
            {
                if ((pendingReleases & button) != 0) SendUp(button);
                if (!Check(output.Send(right ? 8u : 2u, 0))) return false;
                // A delayed retry must never release this new keyboard drag.
                pendingReleases &= ~button;
            }
            held[index] = button;
            return true;
        }

        private bool SendUp(int button)
        {
            bool ok = output.Send(button == Right ? 16u : 4u, 0);
            if (ok) pendingReleases &= ~button;
            else pendingReleases |= button;
            return ok;
        }

        public bool RetryReleases()
        {
            Failed = false;
            if ((pendingReleases & Left) != 0) Check(SendUp(Left));
            if ((pendingReleases & Right) != 0) Check(SendUp(Right));
            return !Failed;
        }

        public bool ReleaseAll()
        {
            remainderX = remainderY = 0;
            pendingReleases |= held[0] | held[1];
            held[0] = held[1] = 0;
            return RetryReleases();
        }
    }
}
