using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DColor = System.Drawing.Color;
using DBrush = System.Drawing.SolidBrush;
using DPen = System.Drawing.Pen;
using DIcon = System.Drawing.Icon;

namespace Zashik.Core;

public static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static (DColor Primary, DColor Bright) GetModeColors(string mode) => mode switch
    {
        "Balanced" => (DColor.FromArgb(255, 37, 99, 235), DColor.FromArgb(255, 96, 165, 250)),
        "Extreme"  => (DColor.FromArgb(255, 220, 38, 38), DColor.FromArgb(255, 248, 113, 113)),
        "Custom"   => (DColor.FromArgb(255, 79, 70, 229), DColor.FromArgb(255, 129, 140, 248)),
        _          => (DColor.FromArgb(255, 22, 163, 74), DColor.FromArgb(255, 74, 222, 128))
    };

    private static Bitmap RenderBadgeBitmap(int size, string mode)
    {
        var (primary, bright) = GetModeColors(mode);
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(DColor.Transparent);

        float pad = Math.Max(1f, size * 0.04f);
        float w = size - (pad * 2f);
        float radius = Math.Max(2f, size * 0.22f);

        using var path = CreateRoundedRect(new RectangleF(pad, pad, w, w), radius);
        using var bg = new DBrush(DColor.FromArgb(255, 15, 23, 42));
        g.FillPath(bg, path);

        using var borderPen = new DPen(primary, Math.Max(1.2f, size * 0.06f));
        g.DrawPath(borderPen, path);

        PointF[] zPts =
        [
            new(0.24f * size, 0.23f * size),
            new(0.76f * size, 0.23f * size),
            new(0.76f * size, 0.36f * size),
            new(0.44f * size, 0.61f * size),
            new(0.76f * size, 0.61f * size),
            new(0.76f * size, 0.74f * size),
            new(0.24f * size, 0.74f * size),
            new(0.24f * size, 0.61f * size),
            new(0.56f * size, 0.36f * size),
            new(0.24f * size, 0.36f * size)
        ];

        using var zBrush = new DBrush(bright);
        g.FillPolygon(zBrush, zPts);

        using var barBrush = new DBrush(primary);
        g.FillRectangle(barBrush, 0.24f * size, 0.81f * size, 0.52f * size, Math.Max(1.5f, size * 0.065f));

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static DIcon CreateTrayIcon(string mode)
    {
        using var bmp = RenderBadgeBitmap(32, mode);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = DIcon.FromHandle(hIcon);
            return (DIcon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public static ImageSource CreateWindowIcon(string mode)
    {
        using var bmp = RenderBadgeBitmap(64, mode);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;

        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
