using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Indext.Stealth.Launcher
{
    public class InputSimulator
    {
        [DllImport("user32.dll")]
        static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, int dwExtraInfo);

        [DllImport("user32.dll")]
        static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private const uint MOUSEEVENTF_LEFTDOWN = 0x02;
        private const uint MOUSEEVENTF_LEFTUP = 0x04;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;

        private static readonly Random _rnd = new Random();

        public void MoveTo(int x, int y)
        {
            MoveMouseSmoothly(x, y);
        }

        public void ClickAt(int x, int y)
        {
            MoveMouseSmoothly(x, y);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            Thread.Sleep(_rnd.Next(50, 150));
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        }

        public void TypeText(string text)
        {
            foreach (char c in text)
            {
                SendKeys.SendWait(c.ToString());
                if (c == ' ')
                    Thread.Sleep(_rnd.Next(80, 180));
                else
                    Thread.Sleep(_rnd.Next(30, 80));
            }
        }

        public void ClearAt(int x, int y)
        {
            ClickAt(x, y);
            Thread.Sleep(_rnd.Next(80, 160));
            try
            {
                SendKeys.SendWait("^a");
                Thread.Sleep(_rnd.Next(40, 100));
                SendKeys.SendWait("{BACKSPACE}");
            }
            catch
            {
            }
        }

        public void PressKey(string key)
        {
            try
            {
                string keyToSend = "{" + key.ToUpper() + "}";
                SendKeys.SendWait(keyToSend);
            }
            catch { }
        }

        public void Scroll(int amount)
        {
            mouse_event(MOUSEEVENTF_WHEEL, 0, 0, (uint)amount, 0);
        }

        private void MoveMouseSmoothly(int targetX, int targetY)
        {
            if (!GetCursorPos(out POINT startPt)) return;
            double startX = startPt.X, startY = startPt.Y;
            double dx = targetX - startX, dy = targetY - startY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1) { SetCursorPos(targetX, targetY); return; }

            double perpX = -dy / dist, perpY = dx / dist;
            double offset = Math.Min(dist * 0.3, 80) * (0.3 + _rnd.NextDouble() * 0.7);
            if (_rnd.Next(2) == 0) offset = -offset;
            int c1x = (int)(startX + dx * 0.25 + perpX * offset + _rnd.Next(-15, 16));
            int c1y = (int)(startY + dy * 0.25 + perpY * offset + _rnd.Next(-15, 16));
            int c2x = (int)(startX + dx * 0.75 + perpX * (offset * 0.5) + _rnd.Next(-15, 16));
            int c2y = (int)(startY + dy * 0.75 + perpY * (offset * 0.5) + _rnd.Next(-15, 16));

            int steps = 15 + _rnd.Next(0, 11);
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                double u = 1 - t;
                double x = u * u * u * startX + 3 * u * u * t * c1x + 3 * u * t * t * c2x + t * t * t * targetX;
                double y = u * u * u * startY + 3 * u * u * t * c1y + 3 * u * t * t * c2y + t * t * t * targetY;
                SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
                Thread.Sleep(8 + _rnd.Next(0, 9));
            }
            SetCursorPos(targetX, targetY);
        }
    }
}
