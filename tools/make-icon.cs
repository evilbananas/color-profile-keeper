// Generates app.ico (the tray and program icon) and a preview PNG.
// Run from the repo root:  dotnet run --file tools/make-icon.cs
// Optional argument: a path for the preview PNG (default: icon-preview.png in the current folder).
#:package System.Drawing.Common@10.0.0
#:property TargetFramework=net10.0-windows

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
string icoPath = "app.ico";
string previewPath = args.Length > 0 ? args[0] : "icon-preview.png";

var frames = sizes.Select(Draw).ToList();
WriteIco(icoPath, frames);
WritePreview(previewPath, frames);
Console.WriteLine($"Wrote {Path.GetFullPath(icoPath)} and {Path.GetFullPath(previewPath)}");

// Gray monitor with red, green and blue bars on the screen, and a thin dark line between the frame and the
// screen so every bar has the same dark edge around it. Drawn on a 16-unit grid: at 16 px each unit is one
// pixel, so the frame, the dark line and the bars all land on whole pixels. Larger sizes scale it up.
static Bitmap Draw(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.Half;
    float u = size / 16f;

    var gray = Color.FromArgb(150, 160, 176);
    var bezel = Color.FromArgb(30, 34, 40);
    using var grayBrush = new SolidBrush(gray);
    using var bezelBrush = new SolidBrush(bezel);

    // Frame 16 x 11 units, then a 1-unit dark line inside it, then the 12 x 7 screen.
    using (var frame = RoundedRect(new RectangleF(0, 1 * u, 16 * u, 11 * u), 1.5f * u)) g.FillPath(grayBrush, frame);
    g.SmoothingMode = SmoothingMode.None;
    g.FillRectangle(bezelBrush, 1 * u, 2 * u, 14 * u, 9 * u);

    Color[] bars = [Color.FromArgb(229, 72, 63), Color.FromArgb(60, 191, 90), Color.FromArgb(58, 124, 240)];
    for (int i = 0; i < 3; i++)
    {
        using var b = new SolidBrush(bars[i]);
        g.FillRectangle(b, (2 + 4 * i) * u, 3 * u, 4 * u, 7 * u);
    }
    g.SmoothingMode = SmoothingMode.AntiAlias;

    // Stand: 4-unit neck (even, so it stays centered and sharp at 16 px) and a 10 x 2 base.
    g.FillRectangle(grayBrush, 6 * u, 12 * u, 4 * u, 2 * u);
    using (var foot = RoundedRect(new RectangleF(3 * u, 14 * u, 10 * u, 2 * u), 1 * u)) g.FillPath(grayBrush, foot);
    return bmp;
}
static GraphicsPath RoundedRect(RectangleF r, float radius)
{
    float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
    var path = new GraphicsPath();
    path.AddArc(r.Left, r.Top, d, d, 180, 90);
    path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
    path.CloseFigure();
    return path;
}

// ICO with 32-bit DIB frames up to 64 px (what System.Drawing.Icon and old shell paths read best)
// and a PNG frame for 256 px (what Explorer uses for large views).
static void WriteIco(string path, List<Bitmap> frames)
{
    var images = frames.Select(f => f.Width >= 256 ? Png(f) : Dib(f)).ToList();
    using var w = new BinaryWriter(File.Create(path));
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)frames.Count);
    int offset = 6 + 16 * frames.Count;
    for (int i = 0; i < frames.Count; i++)
    {
        int sz = frames[i].Width;
        w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((ushort)1); w.Write((ushort)32);
        w.Write(images[i].Length); w.Write(offset);
        offset += images[i].Length;
    }
    foreach (var img in images) w.Write(img);
}

static byte[] Png(Bitmap b)
{
    using var ms = new MemoryStream();
    b.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

static byte[] Dib(Bitmap b)
{
    int n = b.Width;
    int maskStride = ((n + 31) / 32) * 4;
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    // BITMAPINFOHEADER; height is doubled to cover the AND mask.
    w.Write(40); w.Write(n); w.Write(n * 2); w.Write((ushort)1); w.Write((ushort)32);
    w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    for (int y = n - 1; y >= 0; y--)
        for (int x = 0; x < n; x++)
        {
            var c = b.GetPixel(x, y);
            w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
        }
    // AND mask: 1 = transparent. Alpha already carries this, but older readers want it.
    for (int y = n - 1; y >= 0; y--)
    {
        var row = new byte[maskStride];
        for (int x = 0; x < n; x++)
            if (b.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
        w.Write(row);
    }
    return ms.ToArray();
}

// Each size at 1:1 and enlarged 6x with nearest-neighbour, on a dark and a light taskbar color.
static void WritePreview(string path, List<Bitmap> frames)
{
    var small = frames.Where(f => f.Width <= 48).ToList();
    const int zoom = 6, pad = 16;
    int rowH = 48 * zoom + pad * 2;
    int width = pad + small.Sum(f => Math.Max(f.Width * zoom, 60) + pad);
    using var sheet = new Bitmap(width, rowH * 2);
    using var g = Graphics.FromImage(sheet);
    g.InterpolationMode = InterpolationMode.NearestNeighbor;
    g.PixelOffsetMode = PixelOffsetMode.Half;
    Color[] bgs = [Color.FromArgb(32, 32, 32), Color.FromArgb(238, 240, 243)];
    for (int r = 0; r < 2; r++)
    {
        using (var bg = new SolidBrush(bgs[r])) g.FillRectangle(bg, 0, r * rowH, width, rowH);
        int x = pad;
        foreach (var f in small)
        {
            int y = r * rowH + pad;
            g.DrawImage(f, x, y, f.Width, f.Height);                                  // actual size
            g.DrawImage(f, new Rectangle(x, y + f.Height + 8, f.Width * zoom, f.Height * zoom)); // zoomed
            x += Math.Max(f.Width * zoom, 60) + pad;
        }
    }
    sheet.Save(path, ImageFormat.Png);
}
