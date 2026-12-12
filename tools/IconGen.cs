using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Draws the Sound Board mark (three stacked bars: the lit top one wins, the ones below step back)
// and writes the app .ico plus the browser extension PNGs. Run by build.ps1.
internal static class IconGen
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: IconGen <out.ico> <png-dir>");
            return 2;
        }
        string ico = Path.GetFullPath(args[0]);
        string pngDir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(Path.GetDirectoryName(ico));
        Directory.CreateDirectory(pngDir);

        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var frames = new List<byte[]>();
        foreach (var s in sizes)
            using (var bmp = Render(s))
                frames.Add(s >= 128 ? Png(bmp) : Dib(bmp));
        WriteIco(ico, sizes, frames);

        foreach (var s in new[] { 16, 32, 48, 128 })
            using (var bmp = Render(s))
                File.WriteAllBytes(Path.Combine(pngDir, "icon" + s + ".png"), Png(bmp));

        Console.WriteLine("icons written");
        return 0;
    }

    private static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float s = size;

            using (var bg = RoundRect(new RectangleF(0.5f, 0.5f, s - 1f, s - 1f), s * 0.24f))
            {
                using (var brush = new LinearGradientBrush(new PointF(0, 0), new PointF(0, s), Color.FromArgb(255, 48, 47, 54), Color.FromArgb(255, 17, 17, 20)))
                    g.FillPath(brush, bg);
                using (var pen = new Pen(Color.FromArgb(size <= 24 ? 40 : 56, 255, 255, 255), Math.Max(1f, s / 64f)))
                    g.DrawPath(pen, bg);
            }

            float barH = Math.Max(2f, s * 0.115f);
            float gap = Math.Max(1.6f, s * 0.085f);
            float left = s * 0.22f;
            float top = (s - (barH * 3 + gap * 2)) / 2f;
            float[] widths = { 0.56f, 0.40f, 0.26f };
            Color[] colors =
            {
                Color.FromArgb(255, 255, 181, 71),
                Color.FromArgb(205, 255, 255, 255),
                Color.FromArgb(100, 255, 255, 255),
            };
            for (int i = 0; i < 3; i++)
            {
                float y = top + i * (barH + gap);
                if (size <= 24) y = (float)Math.Round(y);
                var rect = new RectangleF(left, y, s * widths[i], barH);
                if (i == 0 && size >= 48)
                {
                    // a soft glow under the lit bar
                    var glow = RectangleF.Inflate(rect, s * 0.05f, s * 0.05f);
                    using (var gp = RoundRect(glow, glow.Height / 2f))
                    using (var gb = new SolidBrush(Color.FromArgb(46, 255, 181, 71)))
                        g.FillPath(gb, gp);
                }
                using (var p = RoundRect(rect, barH / 2f))
                using (var b = new SolidBrush(colors[i]))
                    g.FillPath(b, p);
            }
        }
        return bmp;
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static byte[] Png(Bitmap bmp)
    {
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    // Classic 32-bit DIB frame (BGRA rows bottom-up + AND mask); the most compatible form for small sizes.
    private static byte[] Dib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
            for (int y = h - 1; y >= 0; y--)
                for (int x = 0; x < w; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
                }
            int stride = ((w + 31) / 32) * 4;
            for (int y = h - 1; y >= 0; y--)
            {
                var row = new byte[stride];
                for (int x = 0; x < w; x++)
                    if (bmp.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                bw.Write(row);
            }
            return ms.ToArray();
        }
    }

    private static void WriteIco(string path, int[] sizes, List<byte[]> frames)
    {
        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                w.Write((byte)(sz >= 256 ? 0 : sz));
                w.Write((byte)(sz >= 256 ? 0 : sz));
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write((ushort)1);
                w.Write((ushort)32);
                w.Write(frames[i].Length);
                w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }
    }
}
