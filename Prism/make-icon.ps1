# Draws Spectra's icon (a block of keycaps lit in a rainbow sweep) and writes icon.png (256 px).
# The build copies icon.png next to the exe, where Flux shows it on the app's card.
#
#   powershell -ExecutionPolicy Bypass -File .\make-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

public static class SpectraIcon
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

    static Color Hue(double h, double s, double v, int a = 255)
    {
        h = (h % 1 + 1) % 1 * 6;
        int i = (int)h; double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        double r, g, b;
        switch (i) { case 0: r = v; g = t; b = p; break; case 1: r = q; g = v; b = p; break; case 2: r = p; g = v; b = t; break;
                     case 3: r = p; g = q; b = v; break; case 4: r = t; g = p; b = v; break; default: r = v; g = p; b = q; break; }
        return Color.FromArgb(a, (int)(r * 255), (int)(g * 255), (int)(b * 255));
    }

    public static void Write(string path)
    {
        const int size = 256;
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (var bg = Rounded(0, 0, size, size, 52))
                using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(0, size), Color.FromArgb(0x22, 0x21, 0x2A), Color.FromArgb(0x0F, 0x0F, 0x13)))
                    g.FillPath(br, bg);

                const int cols = 4, rows = 3;
                const float key = 40, gap = 10;
                float x0 = (size - (cols * key + (cols - 1) * gap)) / 2, y0 = (size - (rows * key + (rows - 1) * gap)) / 2;

                for (int pass = 0; pass < 2; pass++)
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                        {
                            float x = x0 + c * (key + gap), y = y0 + r * (key + gap);
                            double h = 0.0 + (c + r * 0.7) / (cols - 1 + (rows - 1) * 0.7) * 0.8; // red -> violet, diagonally
                            if (pass == 0)
                            {
                                // soft glow spilling out from under the key
                                for (int k = 3; k >= 1; k--)
                                    using (var p = Rounded(x - k * 4, y - k * 4 + 3, key + k * 8, key + k * 8, 10 + k * 4))
                                    using (var b = new SolidBrush(Hue(h, 0.9, 1, 16)))
                                        g.FillPath(b, p);
                                continue;
                            }
                            using (var p = Rounded(x, y, key, key, 9))
                            using (var b = new LinearGradientBrush(new PointF(x, y), new PointF(x, y + key), Hue(h, 0.55, 1), Hue(h, 0.95, 0.85)))
                                g.FillPath(b, p);
                            using (var p = Rounded(x + 7, y + 6, key - 14, key - 17, 6)) // the keycap's dished top
                            using (var b = new SolidBrush(Color.FromArgb(60, 255, 255, 255)))
                                g.FillPath(b, p);
                        }
            }
            bmp.Save(path, ImageFormat.Png);
        }
    }
}
'@

$out = Join-Path $PSScriptRoot 'icon.png'
[SpectraIcon]::Write($out)
Write-Host "Wrote $out"
