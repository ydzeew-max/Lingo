using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Lingo.Services
{
    public static class ImageHelper
    {
        public static Bitmap? LoadBitmapSafely(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var original = new Bitmap(fs);
                return CloneBitmapDetached(original);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load bitmap safely: {ex.Message}");
                return null;
            }
        }

        public static Bitmap CloneBitmapDetached(Bitmap source)
        {
            var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(copy))
            {
                g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            }
            return copy;
        }
    }
}
