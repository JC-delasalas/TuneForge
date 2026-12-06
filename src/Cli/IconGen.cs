using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace TuneForge.Cli
{
    /// <summary>Draws the app icon and writes a multi-size .ico (build-time tool: tfcli makeicon path).</summary>
    static class IconGen
    {
        public static void Write(string icoPath)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            List<byte[]> images = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap bmp = Draw(s))
                    images.Add(s >= 256 ? Png(bmp) : Dib(bmp));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(icoPath)));
            using (FileStream fs = File.Create(icoPath))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length);
                    w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] img in images) w.Write(img);
            }
        }

        static Bitmap Draw(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float pad = size * 0.04f, w = size - 2 * pad, r = w * 0.24f;
                using (GraphicsPath body = Rounded(pad, pad, w, w, r))
                using (LinearGradientBrush fill = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size), Color.FromArgb(0x3B, 0x82, 0xF6), Color.FromArgb(0x22, 0xC1, 0xDC)))
                    g.FillPath(fill, body);
                // Lightning bolt.
                PointF[] bolt = {
                    P(size, 0.57f, 0.15f), P(size, 0.27f, 0.56f), P(size, 0.47f, 0.56f),
                    P(size, 0.42f, 0.86f), P(size, 0.74f, 0.43f), P(size, 0.53f, 0.43f) };
                using (SolidBrush white = new SolidBrush(Color.White)) g.FillPolygon(white, bolt);
            }
            return bmp;
        }

        static PointF P(int size, float x, float y) { return new PointF(size * x, size * y); }

        static GraphicsPath Rounded(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static byte[] Png(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }

        /// <summary>Classic icon image: BITMAPINFOHEADER, bottom-up BGRA pixels, then a 1-bit AND mask.</summary>
        static byte[] Dib(Bitmap bmp)
        {
            int s = bmp.Width;
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] pixels = new byte[s * s * 4];
            try
            {
                for (int y = 0; y < s; y++)
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)(s - 1 - y) * data.Stride), pixels, y * s * 4, s * 4);
            }
            finally { bmp.UnlockBits(data); }
            int maskStride = ((s + 31) / 32) * 4;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(pixels.Length + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                w.Write(pixels);
                w.Write(new byte[maskStride * s]);
                return ms.ToArray();
            }
        }
    }
}
