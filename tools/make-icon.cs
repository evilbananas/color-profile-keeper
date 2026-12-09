// Generates src/app.ico (the tray and program icon) and a preview PNG.
// Run from the repo root:  dotnet run --file tools/make-icon.cs
// Optional argument: a path for the preview PNG (default: icon-preview.png in the current folder).
#:package System.Drawing.Common@10.0.0
#:property TargetFramework=net10.0-windows

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// The tray and small icons ask for 16/20/24/28/32 at 100-200% scale, the taskbar for 24/30/36/42/48.
int[] sizes = [16, 20, 24, 28, 30, 32, 36, 40, 42, 48, 64, 256];
string icoPath = "src/app.ico";
string previewPath = args.Length > 0 ? args[0] : "icon-preview.png";

var frames = sizes.Select(Draw).ToList();
WriteIco(icoPath, frames);
WritePreview(previewPath, frames);
Console.WriteLine($"Wrote {Path.GetFullPath(icoPath)} and {Path.GetFullPath(previewPath)}");

// Gray monitor with a red-to-violet spectrum on the screen, and a thin dark line between the frame and the
// screen so the colors have the same dark edge all around. The design is on a 16-unit grid (at 16 px one unit is
// one pixel), but sizes that aren't a multiple of 16 can't just scale it: the rounding makes the edges uneven
// on the two sides. So each size gets its own whole-pixel layout from Fit.
static Bitmap Draw(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.PixelOffsetMode = PixelOffsetMode.Half;
    var l = Fit(size);
    float u = size / 16f;

    var gray = Color.FromArgb(150, 160, 176);
    var bezel = Color.FromArgb(30, 34, 40);
    using var grayBrush = new SolidBrush(gray);
    using var bezelBrush = new SolidBrush(bezel);

    int frameW = size - 2 * l.Margin, frameH = 2 * l.Frame + 2 * l.Line + l.BarH;
    FillRounded(bmp, new RectangleF(l.Margin, l.Top, frameW, frameH), 1.5f * u, gray);
    g.SmoothingMode = SmoothingMode.None;
    g.FillRectangle(bezelBrush, l.Margin + l.Frame, l.Top + l.Frame, frameW - 2 * l.Frame, frameH - 2 * l.Frame);

    // One color per pixel column, running from red to violet. Each column takes the color at its center,
    // so the first and last columns sit just inside the ends and the sweep is the same from either side.
    int screenX = l.Margin + l.Frame + l.Line, screenW = 3 * l.BarW;
    for (int x = 0; x < screenW; x++)
    {
        using var b = new SolidBrush(Spectrum((x + 0.5) / screenW));
        g.FillRectangle(b, screenX + x, l.Top + l.Frame + l.Line, 1, l.BarH);
    }

    int neckY = l.Top + frameH;
    g.FillRectangle(grayBrush, (size - l.NeckW) / 2, neckY, l.NeckW, l.NeckH);
    g.Flush();
    FillRounded(bmp, new RectangleF((size - l.FootW) / 2, neckY + l.NeckH, l.FootW, l.FootH), l.FootH / 2f, gray);
    return bmp;
}

// The spectrum's color at t (0 = left edge, 1 = right edge), blended between hand-picked stops: red, orange,
// yellow-green, green, blue and violet. Softer than an even hue sweep, which turns into a wide, glaring
// green-and-cyan band in the middle.
static Color Spectrum(double t)
{
    (double At, Color C)[] stops =
    [
        (0.0, Color.FromArgb(0xff, 0x3b, 0x3b)), (0.2, Color.FromArgb(0xff, 0xb4, 0x3b)),
        (0.4, Color.FromArgb(0xd8, 0xf0, 0x3b)), (0.6, Color.FromArgb(0x3b, 0xd9, 0x7a)),
        (0.8, Color.FromArgb(0x3b, 0x8c, 0xff)), (1.0, Color.FromArgb(0xb4, 0x4b, 0xff)),
    ];
    int i = 1;
    while (i < stops.Length - 1 && t > stops[i].At) i++;
    var (a, b) = (stops[i - 1], stops[i]);
    double f = (t - a.At) / (b.At - a.At);
    int Mix(int x, int y) => (int)Math.Round(x + (y - x) * f);
    return Color.FromArgb(Mix(a.C.R, b.C.R), Mix(a.C.G, b.C.G), Mix(a.C.B, b.C.B));
}

// Fills a rounded rectangle with its own antialiasing: each pixel's alpha is the share of a 16 x 16 grid of
// sample points inside the shape. GDI+'s antialiasing comes out uneven between the left and right corners, which
// made the red side of the screen look lower; sampling like this gives mirror-image corners.
static void FillRounded(Bitmap bmp, RectangleF r, float radius, Color color)
{
    const int n = 16;
    radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
    for (int y = (int)r.Top; y < (int)Math.Ceiling(r.Bottom); y++)
    for (int x = (int)r.Left; x < (int)Math.Ceiling(r.Right); x++)
    {
        int inside = 0;
        for (int sy = 0; sy < n; sy++)
        for (int sx = 0; sx < n; sx++)
        {
            float px = x + (sx + 0.5f) / n, py = y + (sy + 0.5f) / n;
            if (px < r.Left || px > r.Right || py < r.Top || py > r.Bottom) continue;
            float dx = Math.Max(Math.Max(r.Left + radius - px, px - (r.Right - radius)), 0);
            float dy = Math.Max(Math.Max(r.Top + radius - py, py - (r.Bottom - radius)), 0);
            if (dx * dx + dy * dy <= radius * radius) inside++;
        }
        if (inside == 0) continue;
        // Source-over onto whatever is already there.
        float a = inside / (float)(n * n);
        var dst = bmp.GetPixel(x, y);
        float da = dst.A / 255f, oa = a + da * (1 - a);
        int Mix(int s, int d) => (int)Math.Round((s * a + d * da * (1 - a)) / oa);
        bmp.SetPixel(x, y, Color.FromArgb((int)Math.Round(oa * 255), Mix(color.R, dst.R), Mix(color.G, dst.G), Mix(color.B, dst.B)));
    }
}

// The whole-pixel layout closest to the 16-unit design, with every part centered: equal bars, and the same
// frame and dark line widths on the left and right and on the top and bottom. Centering needs the bars' total
// width to have the same parity as the size, so at sizes like 20 the bars come out a pixel narrower than an
// exact scale-up would give, rather than lopsided.
static Layout Fit(int size)
{
    double u = size / 16.0;
    Layout? best = null;
    double bestErr = double.MaxValue;
    static double Sq(double x) => x * x;
    // Nothing worth having is more than a few pixels off its scaled-up value.
    int lo(double ideal, int min) => Math.Max(min, (int)ideal - 3);
    int hi(double ideal) => (int)Math.Ceiling(ideal) + 3;
    for (int margin = 0; margin <= 3; margin++)
    for (int frame = lo(u, 1); frame <= hi(u); frame++)
    for (int line = lo(u, 1); line <= hi(u); line++)
    {
        int bars3 = size - 2 * (margin + frame + line);
        if (bars3 < 3 || bars3 % 3 != 0) continue;
        int barW = bars3 / 3;
        for (int top = lo(u, 0); top <= hi(u); top++)
        for (int neckH = lo(2 * u, 1); neckH <= hi(2 * u); neckH++)
        for (int footH = lo(2 * u, 2); footH <= hi(2 * u); footH++)
        {
            int barH = size - top - 2 * frame - 2 * line - neckH - footH;
            if (barH < 1) continue;
            // Bars a bit too narrow cost more than a bit too wide, so a tie goes to the bigger screen.
            double barWeight = barW < 4 * u ? 4.5 : 3;
            double err = 4 * Sq(margin) + Sq(frame - u) + Sq(line - u) + barWeight * Sq(barW - 4 * u)
                + Sq(top - u) + Sq(barH - 7 * u) + Sq(neckH - 2 * u) + Sq(footH - 2 * u);
            if (err < bestErr) { bestErr = err; best = new(margin, frame, line, barW, top, barH, neckH, footH, 0, 0); }
        }
    }
    // Neck and foot widths only need the same parity as the size to sit centered.
    static int Even(double x, int size) { int n = (int)Math.Round(x); return (size - n) % 2 == 0 ? n : n + (x > n ? 1 : -1); }
    return best! with { NeckW = Even(4 * u, size), FootW = Even(10 * u, size) };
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
    int rowH = 48 + 8 + 48 * zoom + pad * 2;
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

record Layout(int Margin, int Frame, int Line, int BarW, int Top, int BarH, int NeckH, int FootH, int NeckW, int FootW);
