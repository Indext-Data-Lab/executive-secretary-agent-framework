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

        private const uint MOUSEEVENTF_LEFTDOWN = 0x02;
        private const uint MOUSEEVENTF_LEFTUP = 0x04;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;

        public void ClickAt(int x, int y)
        {
            MoveMouseSmoothly(x, y);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            Thread.Sleep(new Random().Next(50, 150));
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        }

        public void TypeText(string text)
        {
            foreach(char c in text)
            {
                SendKeys.SendWait(c.ToString());
                Thread.Sleep(new Random().Next(30, 80));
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
            var currentPos = Cursor.Position;
            int steps = 20;

            for(int i =0;i <= steps;i++)
            {
                int nextX = currentPos.X + (targetX - currentPos.X) * i / steps;
                int nextY = currentPos.Y + (targetY - currentPos.Y) * i / steps;

                Cursor.Position = new System.Drawing.Point(nextX, nextY);
                Thread.Sleep(10);
            }
        }
    }
}
