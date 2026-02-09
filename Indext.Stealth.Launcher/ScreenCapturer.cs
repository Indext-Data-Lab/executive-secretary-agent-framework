using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Indext.Stealth.Launcher
{
    public class ScreenCapturer
    {
        public string CaptureScreen()
        {
            Rectangle bounds = Screen.PrimaryScreen!.Bounds;

            using (Bitmap bitmap = new Bitmap(bounds.Width, bounds.Height))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                    g.CopyFromScreen(Point.Empty, Point.Empty, bounds.Size);

                string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Screenshots");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                var files = new DirectoryInfo(folder).GetFiles().OrderByDescending(f => f.CreationTime).Skip(5);
                foreach (var file in files) file.Delete();

                string fileName = $"screen_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                string filePath = Path.Combine(folder, fileName);
                bitmap.Save(filePath, ImageFormat.Png);
                return filePath;
            }
        }
    }
}
