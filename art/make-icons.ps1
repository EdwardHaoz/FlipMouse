# Rebuild the app and tray icons. Requires Windows PowerShell 5.1 and System.Drawing.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath
    if ($LASTEXITCODE) { throw 'Icon build failed.' }
    return
}

if (-not ('FlipMouseArt' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class FlipMouseArt
{
    // All paths are in a 16-unit square. Render large to preserve fine curves.
    static void Rounded(Graphics g, Brush fill, float x, float y, float w, float h, float r)
    {
        float d = 2 * r;
        using (GraphicsPath path = new GraphicsPath()) {
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x+w-d, y, d, d, 270, 90);
            path.AddArc(x+w-d, y+h-d, d, d, 0, 90);
            path.AddArc(x, y+h-d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(fill, path);
        }
    }

    static void Draw(Graphics g, int size, bool paused)
    {
        bool tiny = size <= 20;
        Color color = paused ? Color.FromArgb(85, 96, 111) : Color.FromArgb(8, 124, 113);
        using (Brush ink = new SolidBrush(color))
        using (GraphicsPath body = new GraphicsPath()) {
            Rounded(g, ink, 0, 0, 16, 16, 3.9f);
            // Wide palm at the top, narrower click panels at the bottom.
            body.AddBezier(8, 2, 4.8f, 2, 3.5f, 4.05f, 3.5f, 6.6f);
            body.AddBezier(3.5f, 6.6f, 3.5f, 8.1f, 3.95f, 9.8f, 4.15f, 11.2f);
            body.AddBezier(4.15f, 11.2f, 4.45f, 13.25f, 5.6f, 14, 8, 14);
            body.AddBezier(8, 14, 10.4f, 14, 11.55f, 13.25f, 11.85f, 11.2f);
            body.AddBezier(11.85f, 11.2f, 12.05f, 9.8f, 12.5f, 8.1f, 12.5f, 6.6f);
            body.AddBezier(12.5f, 6.6f, 12.5f, 4.05f, 11.2f, 2, 8, 2);
            body.CloseFigure();
            g.FillPath(Brushes.White, body);
            if (paused) {
                Rounded(g, ink, 5, 5, 2, 6, .5f);
                Rounded(g, ink, 9, 5, 2, 6, .5f);
                return;
            }
            float gap = tiny ? 1.15f : .72f;
            g.FillRectangle(ink, 3, 8, 10, tiny ? 1 : .72f);
            g.FillRectangle(ink, 8-gap/2, 9, gap, 6);
            Rounded(g, Brushes.White, 6.35f, 6.4f, 3.3f, 5.2f, 1.65f);
            Rounded(g, ink, 7, 7, 2, 4, 1);
        }
    }

    static Bitmap Render(int size, bool paused)
    {
        int n = size * (size <= 64 ? 16 : 4);
        using (Bitmap source = new Bitmap(n, n, PixelFormat.Format32bppPArgb)) {
            using (Graphics g = Graphics.FromImage(source)) {
                g.ScaleTransform(n / 16f, n / 16f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                Draw(g, size, paused);
            }
            Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, n, n, GraphicsUnit.Pixel);
            }
            return result;
        }
    }

    static byte[] Frame(int size, bool paused)
    {
        using (Bitmap image = Render(size, paused))
        using (MemoryStream bytes = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(bytes)) {
            if (size >= 64) {
                image.Save(bytes, ImageFormat.Png);
            } else {
                // Small shell icons use 32-bit DIB plus a DWORD-aligned AND mask.
                int stride = ((size + 31) / 32) * 4;
                byte[] mask = new byte[stride * size];
                w.Write(40); w.Write(size); w.Write(size * 2);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write(0); w.Write(size * size * 4); w.Write(new byte[16]);
                for (int row = 0; row < size; row++)
                    for (int x = 0; x < size; x++) {
                        Color c = image.GetPixel(x, size-1-row);
                        w.Write(c.ToArgb());
                        if (c.A == 0) mask[row*stride+x/8] |= (byte)(128 >> (x%8));
                    }
                w.Write(mask);
            }
            return bytes.ToArray();
        }
    }

    public static void Save(string filename, bool paused)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
        byte[][] frames = Array.ConvertAll(sizes, s => Frame(s, paused));
        using (BinaryWriter w = new BinaryWriter(File.Create(filename))) {
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) {
                byte dimension = (byte)(sizes[i] % 256);
                w.Write(dimension); w.Write(dimension); w.Write((ushort)0);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] frame in frames) w.Write(frame);
        }
    }
}
'@
}
[FlipMouseArt]::Save((Join-Path $PSScriptRoot 'active.ico'), $false)
[FlipMouseArt]::Save((Join-Path $PSScriptRoot 'paused.ico'), $true)
