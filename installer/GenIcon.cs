using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

class GenIcon
{
    static Bitmap Frame(int s)
    {
        Bitmap bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            int pad = Math.Max(1, (int)(s * 0.06));
            Rectangle rect = new Rectangle(pad, pad, s - 2 * pad, s - 2 * pad);
            int d = Math.Max(2, (int)(s * 0.22) * 2);
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(215, 100, 20)))
                    g.FillPath(bg, path);
            }

            Color bone = Color.FromArgb(244, 234, 215);
            float pw = Math.Max(1.0f, s * 0.075f);
            using (Pen pen = new Pen(bone, pw))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                float lx = s * 0.30f, rx = s * 0.70f, yT = s * 0.40f, yB = s * 0.60f, ah = s * 0.11f;
                g.DrawLine(pen, lx, yT, rx, yT);
                g.DrawLine(pen, rx - ah, yT - ah, rx, yT);
                g.DrawLine(pen, rx - ah, yT + ah, rx, yT);
                g.DrawLine(pen, rx, yB, lx, yB);
                g.DrawLine(pen, lx + ah, yB - ah, lx, yB);
                g.DrawLine(pen, lx + ah, yB + ah, lx, yB);
            }
        }
        return bmp;
    }

    static byte[] Dib(Bitmap bmp)
    {
        int s = bmp.Width;
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = data.Stride;
        byte[] buf = new byte[stride * s];
        Marshal.Copy(data.Scan0, buf, 0, buf.Length);
        bmp.UnlockBits(data);

        MemoryStream ms = new MemoryStream();
        BinaryWriter bw = new BinaryWriter(ms);
        bw.Write((uint)40);      // biSize
        bw.Write((int)s);        // biWidth
        bw.Write((int)(s * 2));  // biHeight (XOR+AND)
        bw.Write((ushort)1);     // planes
        bw.Write((ushort)32);    // bpp
        bw.Write((uint)0);       // BI_RGB
        bw.Write((uint)0);       // sizeImage
        bw.Write((int)0); bw.Write((int)0); bw.Write((uint)0); bw.Write((uint)0);
        for (int y = s - 1; y >= 0; y--)
            bw.Write(buf, y * stride, s * 4);
        int maskStride = ((s + 31) / 32) * 4;
        bw.Write(new byte[maskStride * s]);
        bw.Flush();
        return ms.ToArray();
    }

    static void Main()
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        List<byte[]> dibs = new List<byte[]>();
        foreach (int s in sizes) { using (Bitmap b = Frame(s)) dibs.Add(Dib(b)); }

        using (FileStream fs = new FileStream("AudioSwitcher.ico", FileMode.Create))
        {
            BinaryWriter bw = new BinaryWriter(fs);
            bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i]; byte[] dib = dibs[i];
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((ushort)1); bw.Write((ushort)32);
                bw.Write((uint)dib.Length);
                bw.Write((uint)offset);
                offset += dib.Length;
            }
            foreach (byte[] dib in dibs) bw.Write(dib);
            bw.Flush();
        }

        // verify GDI can load & render the 256 frame
        using (Icon ico = new Icon("AudioSwitcher.ico", 256, 256))
        using (Bitmap b = ico.ToBitmap())
            b.Save(Path.Combine(Path.GetTempPath(), "audioswitcher-ico-preview.png"), ImageFormat.Png);

        FileInfo fi = new FileInfo("AudioSwitcher.ico");
        Console.WriteLine("ICO written & verified: " + fi.Length + " bytes");
    }
}
