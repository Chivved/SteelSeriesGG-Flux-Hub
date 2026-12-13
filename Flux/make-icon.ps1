# Draws the Flux logo (a flux capacitor) and writes Assets\Flux.ico (16-256 px) and Assets\Flux.png (256 px).
# The same shape is drawn in Theme.xaml ("LogoImage") for the in-app logo; keep them in step.
#
#   powershell -ExecutionPolicy Bypass -File .\make-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class FluxIcon
{
    static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static void Fill(Graphics g, GraphicsPath p, Color c)
    {
        using (p) using (var b = new SolidBrush(c)) g.FillPath(b, p);
    }

    // The flux capacitor's "Y": three tubes meeting in the middle.
    static readonly PointF Hub = new PointF(32, 35);
    static readonly PointF[] Ends = { new PointF(18, 20), new PointF(46, 20), new PointF(32, 50) };

    static void Tubes(Graphics g, float width, Color c)
    {
        using (var pen = new Pen(c, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            foreach (var e in Ends) g.DrawLine(pen, Hub, e);
    }

    static void Dot(Graphics g, PointF p, float r, Color c)
    {
        using (var b = new SolidBrush(c)) g.FillEllipse(b, p.X - r, p.Y - r, r * 2, r * 2);
    }

    public static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float s = size / 64f;
            g.ScaleTransform(s, s);
            bool small = size <= 24;

            using (var bg = Rounded(0, 0, 64, 64, 14))
            using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(64, 64),
                       Color.FromArgb(0x9B, 0x7B, 0xFF), Color.FromArgb(0x55, 0x2E, 0xCF)))
                g.FillPath(br, bg);

            // the capacitor's dark housing
            Fill(g, Rounded(8, 8, 48, 48, 10), Color.FromArgb(0x1A, 0x12, 0x30));

            // glow, tube, hot core; a bulb at each end and a spark where they meet
            if (!small) Tubes(g, 13, Color.FromArgb(70, 0xB8, 0xA4, 0xFF));
            Tubes(g, small ? 8 : 7, Color.FromArgb(0xC9, 0xBC, 0xFF));
            if (!small) Tubes(g, 2.6f, Color.White);
            foreach (var e in Ends) Dot(g, e, small ? 5.5f : 5, Color.White);
            Dot(g, Hub, small ? 5.5f : 4.5f, Color.White);
        }
        return bmp;
    }

    static byte[] Dib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);
        bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        for (int y = h - 1; y >= 0; y--)
            for (int x = 0; x < w; x++)
            {
                Color c = bmp.GetPixel(x, y);
                bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
            }
        bw.Write(new byte[((w + 31) / 32) * 4 * h]); // AND mask (unused with 32-bit alpha)
        return ms.ToArray();
    }

    public static void Write(string icoPath, string pngPath)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var bmp = Render(sizes[i]))
            {
                if (sizes[i] == 256)
                {
                    var ms = new MemoryStream();
                    bmp.Save(ms, ImageFormat.Png);
                    images[i] = ms.ToArray();
                    bmp.Save(pngPath, ImageFormat.Png);
                }
                else images[i] = Dib(bmp);
            }

        using (var fs = File.Create(icoPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((short)1); bw.Write((short)32);
                bw.Write(images[i].Length); bw.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) bw.Write(img);
        }
    }
}
'@

$assets = Join-Path $PSScriptRoot 'Assets'
New-Item -ItemType Directory -Force $assets | Out-Null
[FluxIcon]::Write((Join-Path $assets 'Flux.ico'), (Join-Path $assets 'Flux.png'))
Write-Host "Wrote $assets\Flux.ico and Flux.png"
