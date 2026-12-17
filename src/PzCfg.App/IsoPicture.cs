using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>Draws an <see cref="IsoScene"/> into a PNG with WPF, on its own STA thread.</summary>
public static class IsoPicture
{
    private static readonly Dictionary<(string File, long Offset, int X, int Y, int Key), BitmapSource> Sprites = [];
    private static long _spritePixels;
    private const long MaxSpritePixels = 40_000_000;
    private static readonly object Gate = new();

    /// <param name="crop">Cut the picture to what is drawn (a building without its surroundings).</param>
    public static byte[] Render(IsoScene scene, string? title = null, bool crop = false)
    {
        byte[]? png = null;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { png = Draw(scene, title, crop); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return png!;
    }

    private static byte[] Draw(IsoScene scene, string? title, bool crop)
    {
        var bitmaps = Prepare(scene);
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24, 26, 30)), null, new Rect(0, 0, scene.Width, scene.Height));
            foreach (var d in scene.Draws)
                if (bitmaps.TryGetValue(d.Sprite, out var b))
                    dc.DrawImage(b, new Rect(d.X, d.Y, d.W, d.H));
            var font = Math.Max(16, 30 * scene.Scale * 2);
            var labels = new List<(string Text, double X, double Y, Brush Fill, VerticalAlignment V)>();
            foreach (var s in Enumerable.Reverse(scene.Shapes))
            {
                var color = Parse(s.Color);
                var brush = new SolidColorBrush(color);
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(s.Outline[0].X, s.Outline[0].Y), s.Point, true);
                    g.PolyLineTo(s.Outline.Skip(1).Select(p => new Point(p.X, p.Y)).ToList(), true, true);
                }
                if (s.Point)
                {
                    var c = new Point(s.Outline.Average(p => p.X), s.Outline.Average(p => p.Y));
                    var r = Math.Max(7, 24 * scene.Scale);
                    dc.DrawEllipse(brush, new Pen(Brushes.Black, 2.5), c, r, r);
                    dc.DrawEllipse(null, new Pen(Brushes.White, 1.2), c, r - 1.5, r - 1.5);
                }
                else
                    dc.DrawGeometry(null, new Pen(brush, Math.Max(1.5, 3 * scene.Scale * 2)), geo);
                if (!string.IsNullOrEmpty(s.Label)) labels.Insert(0, (s.Label, s.LabelX, s.Point ? s.LabelY - Math.Max(7, 24 * scene.Scale) : s.LabelY, brush, s.Point ? VerticalAlignment.Bottom : VerticalAlignment.Center));
            }
            var taken = new List<Rect>();
            foreach (var (text, lx, ly, fill, v) in labels) Text(dc, text, lx, ly, font, fill, v, taken: taken);
            if (!string.IsNullOrEmpty(title)) Text(dc, title, 10, 8, 18, Brushes.White, VerticalAlignment.Top, left: true);
        }
        var rtb = new RenderTargetBitmap(scene.Width, scene.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        BitmapSource result = rtb;
        if (crop && scene.Draws.Count > 0)
        {
            var x0 = (int)Math.Clamp(Math.Floor(scene.Draws.Min(d => d.X)) - 4, 0, scene.Width - 1);
            var y0 = (int)Math.Clamp(Math.Floor(scene.Draws.Min(d => d.Y)) - 4, 0, scene.Height - 1);
            var x1 = (int)Math.Clamp(Math.Ceiling(scene.Draws.Max(d => d.X + d.W)) + 4, x0 + 1, scene.Width);
            var y1 = (int)Math.Clamp(Math.Ceiling(scene.Draws.Max(d => d.Y + d.H)) + 4, y0 + 1, scene.Height);
            result = new CroppedBitmap(rtb, new Int32Rect(x0, y0, x1 - x0, y1 - y0));
        }
        enc.Frames.Add(BitmapFrame.Create(result));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static void Text(DrawingContext dc, string text, double x, double y, double size, Brush fill, VerticalAlignment v, bool left = false, List<Rect>? taken = null)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, fill, 1.0);
        var ox = left ? x : x - ft.Width / 2;
        var oy = v switch { VerticalAlignment.Top => y, VerticalAlignment.Bottom => y - ft.Height, _ => y - ft.Height / 2 };
        if (taken is not null)
        {
            var box = new Rect(ox - 2, oy, ft.Width + 4, ft.Height);
            if (taken.Any(r => r.IntersectsWith(box))) return;
            taken.Add(box);
        }
        var geo = ft.BuildGeometry(new Point(ox, oy));
        dc.DrawGeometry(null, new Pen(Brushes.Black, Math.Max(2.5, size / 5)) { LineJoin = PenLineJoin.Round }, geo);
        dc.DrawGeometry(fill, null, geo);
    }

    private static Color Parse(string css)
    {
        try { return (Color)ColorConverter.ConvertFromString(css); }
        catch (FormatException) { return Colors.Gold; }
    }

    /// <summary>Every sprite of the scene cut from its page and scaled to the picture, each page decoded once.</summary>
    private static Dictionary<PackSprite, BitmapSource> Prepare(IsoScene scene)
    {
        var result = new Dictionary<PackSprite, BitmapSource>();
        var need = new Dictionary<PackPage, List<PackSprite>>();
        var first = new Dictionary<PackSprite, IsoDraw>();
        foreach (var d in scene.Draws)
        {
            var sp = d.Sprite;
            if (result.ContainsKey(sp)) continue;
            var key = Key(sp, d);
            lock (Gate)
                if (Sprites.TryGetValue(key, out var cached)) { result[sp] = cached; continue; }
            if (!first.TryAdd(sp, d)) continue;
            if (!need.TryGetValue(sp.Page, out var list)) need[sp.Page] = list = [];
            list.Add(sp);
        }
        foreach (var (page, list) in need)
        {
            BitmapSource img;
            try
            {
                using var ms = new MemoryStream(TexturePacks.PageBytes(page));
                var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                img = dec.Frames[0];
                if (img.Format != PixelFormats.Pbgra32) img = new FormatConvertedBitmap(img, PixelFormats.Pbgra32, null, 0);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException) { continue; }
            foreach (var sp in list)
            {
                var d = first[sp];
                var rect = new Int32Rect(sp.X, sp.Y, sp.W, sp.H);
                if (sp.W <= 0 || sp.H <= 0 || sp.X + sp.W > img.PixelWidth || sp.Y + sp.H > img.PixelHeight) continue;
                BitmapSource b = new CroppedBitmap(img, rect);
                double kx = d.W / sp.W, ky = d.H / sp.H;
                if (kx < 0.999 || ky < 0.999) b = new TransformedBitmap(b, new ScaleTransform(kx, ky));
                var copy = new WriteableBitmap(b);
                copy.Freeze();
                result[sp] = copy;
                lock (Gate)
                {
                    if (_spritePixels > MaxSpritePixels) { Sprites.Clear(); _spritePixels = 0; }
                    Sprites[Key(sp, d)] = copy;
                    _spritePixels += copy.PixelWidth * copy.PixelHeight;
                }
            }
        }
        return result;
    }

    private static (string, long, int, int, int) Key(PackSprite sp, IsoDraw d) =>
        (sp.Page.File, sp.Page.Offset, sp.X, sp.Y, (int)Math.Round(d.W / Math.Max(1, sp.W) * 1000));
}

/// <summary>Draws a top-down area (one pixel per square) scaled up, with marks, labels and a legend of building types.</summary>
public static class MapPicture
{
    public const int MaxPicture = 2048;

    /// <param name="legend">Building type id -> label, drawn in the corner when given.</param>
    public static byte[] Render(uint[] px, int x0, int y0, int width, int height, IReadOnlyList<MapMark> marks,
        string? title, IReadOnlyList<(string Label, uint Rgb)>? legend)
    {
        byte[]? png = null;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { png = Draw(px, x0, y0, width, height, marks, title, legend); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return png!;
    }

    public static double ScaleFor(int width, int height) => Math.Clamp(Math.Floor(MaxPicture / (double)Math.Max(width, height) * 4) / 4, 0.25, 8);

    private static byte[] Draw(uint[] px, int x0, int y0, int width, int height, IReadOnlyList<MapMark> marks,
        string? title, IReadOnlyList<(string Label, uint Rgb)>? legend)
    {
        var k = ScaleFor(width, height);
        int W = (int)Math.Ceiling(width * k), H = (int)Math.Ceiling(height * k);
        var bgr = new int[px.Length];
        for (var i = 0; i < px.Length; i++) bgr[i] = unchecked((int)(px[i] | 0xFF000000));
        var src = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgr, width * 4);
        src.Freeze();
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, k >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(src, new Rect(0, 0, W, H));
            var font = 15.0;
            var labels = new List<(string Text, double X, double Y, Brush Fill, bool Center)>();
            foreach (var m in Enumerable.Reverse(marks))
            {
                var color = Color(m.Color);
                var brush = new SolidColorBrush(color);
                double sx = (m.X - x0 + (m.W == 1 ? 0.5 : 0)) * k, sy = (m.Y - y0 + (m.H == 1 ? 0.5 : 0)) * k;
                if (m.W == 1 && m.H == 1)
                {
                    var r = Math.Max(5, k * 1.5);
                    dc.DrawEllipse(brush, new Pen(Brushes.Black, 2), new Point(sx, sy), r, r);
                    if (!string.IsNullOrEmpty(m.Label)) labels.Insert(0, (m.Label, sx + r + 4, sy, brush, false));
                }
                else
                {
                    var rect = new Rect(sx, sy, m.W * k, m.H * k);
                    dc.DrawRectangle(null, new Pen(brush, 2.5), rect);
                    if (!string.IsNullOrEmpty(m.Label)) labels.Insert(0, (m.Label, rect.X + rect.Width / 2, rect.Y + rect.Height / 2, brush, true));
                }
            }
            var taken = new List<Rect>();
            foreach (var (text, lx, ly, fill, center) in labels) Label(dc, text, lx, ly, font, fill, center, taken);
            if (!string.IsNullOrEmpty(title)) Label(dc, title, 10, 16, 19, Brushes.White, center: false);
            if (legend is { Count: > 0 })
            {
                const double row = 20, pad = 8;
                var lw = legend.Max(l => Text(l.Label, 13, Brushes.White).Width) + 30 + pad * 2;
                var top = H - legend.Count * row - pad * 2 - 6;
                dc.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 20, 22, 26)), null, new Rect(6, top, lw, legend.Count * row + pad * 2), 6, 6);
                for (var i = 0; i < legend.Count; i++)
                {
                    var (label, rgb) = legend[i];
                    var y = top + pad + i * row;
                    dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)), new Pen(Brushes.Black, 1), new Rect(6 + pad, y + 3, 16, 12));
                    dc.DrawText(Text(label, 13, Brushes.White), new Point(6 + pad + 24, y + 1));
                }
            }
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static FormattedText Text(string s, double size, Brush fill) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, fill, 1.0);

    private static void Label(DrawingContext dc, string s, double x, double y, double size, Brush fill, bool center, List<Rect>? taken = null)
    {
        var ft = Text(s, size, fill);
        if (taken is not null)
        {
            var box = new Rect(center ? x - ft.Width / 2 - 2 : x - 2, y - ft.Height / 2, ft.Width + 4, ft.Height);
            if (taken.Any(r => r.IntersectsWith(box))) return;
            taken.Add(box);
        }
        var geo = ft.BuildGeometry(new Point(center ? x - ft.Width / 2 : x, y - ft.Height / 2));
        dc.DrawGeometry(null, new Pen(Brushes.Black, 3.5) { LineJoin = PenLineJoin.Round }, geo);
        dc.DrawGeometry(fill, null, geo);
    }

    private static Color Color(string css)
    {
        try { return (Color)ColorConverter.ConvertFromString(css); }
        catch (FormatException) { return Colors.Gold; }
    }
}
