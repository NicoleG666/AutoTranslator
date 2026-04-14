using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
static void WriteIco(string outputPath, IReadOnlyList<(int Size, byte[] PngBytes)> images)
{
    using var fs = File.Create(outputPath);
    var count = images.Count;
    fs.Write(new byte[] { 0, 0, 1, 0, (byte)count, 0 });
    var offset = 6 + count * 16;
    foreach (var (size, png) in images)
    {
        var w = size >= 256 ? (byte)0 : (byte)size;
        fs.WriteByte(w);
        fs.WriteByte(w);
        fs.WriteByte(0);
        fs.WriteByte(0);
        fs.WriteByte(1);
        fs.WriteByte(0);
        fs.WriteByte(32);
        fs.WriteByte(0);
        WriteLe32(fs, png.Length);
        WriteLe32(fs, offset);
        offset += png.Length;
    }

    foreach (var (_, png) in images)
        fs.Write(png);
}

static void WriteLe32(Stream s, int v)
{
    s.WriteByte((byte)(v & 0xff));
    s.WriteByte((byte)((v >> 8) & 0xff));
    s.WriteByte((byte)((v >> 16) & 0xff));
    s.WriteByte((byte)((v >> 24) & 0xff));
}

static Bitmap CropSquareCenter(Bitmap src)
{
    var side = Math.Min(src.Width, src.Height);
    var x = (src.Width - side) / 2;
    var y = (src.Height - side) / 2;
    var rect = new Rectangle(x, y, side, side);
    return src.Clone(rect, src.PixelFormat);
}

static Bitmap ToRoundedSquare(Bitmap square, int outSize, float cornerRadiusRatio)
{
    var bmp = new Bitmap(outSize, outSize, PixelFormat.Format32bppArgb);
    var radius = Math.Max(2f, outSize * cornerRadiusRatio);
    using (var g = Graphics.FromImage(bmp))
    {
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var path = RoundedRectPath(0, 0, outSize, outSize, radius);
        g.SetClip(path);
        g.DrawImage(square, 0, 0, outSize, outSize);
    }

    return bmp;
}

static GraphicsPath RoundedRectPath(float x, float y, float w, float h, float r)
{
    var d = r * 2;
    var path = new GraphicsPath();
    path.AddArc(x, y, d, d, 180, 90);
    path.AddArc(x + w - d, y, d, d, 270, 90);
    path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
    path.AddArc(x, y + h - d, d, d, 90, 90);
    path.CloseFigure();
    return path;
}

static byte[] EncodePng(Image img)
{
    using var ms = new MemoryStream();
    img.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var assets = Path.Combine(repoRoot, "AutoTranslator", "Assets");
var srcPath = Path.Combine(assets, "logo.jpg");
var outPath = Path.Combine(assets, "app.ico");

if (!File.Exists(srcPath))
{
    Console.Error.WriteLine("Missing: " + srcPath);
    Environment.Exit(1);
}

using var original = new Bitmap(srcPath);
using var square = CropSquareCenter(original);

var sizes = new[] { 256, 48, 32, 16 };
var cornerRatio = 0.22f;
var list = new List<(int, byte[])>();

foreach (var s in sizes)
{
    using var rounded = ToRoundedSquare(square, s, cornerRatio);
    list.Add((s, EncodePng(rounded)));
}

WriteIco(outPath, list);
Console.WriteLine("Wrote " + outPath + " (" + list.Count + " sizes)");
