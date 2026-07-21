using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

var root = FindWorkspaceRoot();
var assetsDir = Path.Combine(root, "DailyTaskStudio", "Assets");
Directory.CreateDirectory(assetsDir);

var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
var pngImages = sizes.Select(size => (Size: size, Bytes: RenderPng(size))).ToList();

var iconPath = Path.Combine(assetsDir, "AppIcon.ico");
WriteIco(iconPath, pngImages);
File.WriteAllBytes(Path.Combine(assetsDir, "AppIconPreview.png"), pngImages.Last().Bytes);

Console.WriteLine(iconPath);

static byte[] RenderPng(int size)
{
    using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var graphics = Graphics.FromImage(bitmap);
    graphics.SmoothingMode = SmoothingMode.AntiAlias;
    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
    graphics.Clear(Color.Transparent);

    var s = size / 256f;
    RectangleF R(float x, float y, float width, float height) => new(x * s, y * s, width * s, height * s);
    float V(float value) => value * s;

    using (var bg = RoundedRectangle(R(12, 12, 232, 232), V(48)))
    using (var brush = new LinearGradientBrush(R(12, 12, 232, 232), Color.FromArgb(255, 29, 78, 74), Color.FromArgb(255, 68, 160, 141), 45f))
    {
        graphics.FillPath(brush, bg);
    }

    using (var glow = RoundedRectangle(R(28, 24, 168, 72), V(36)))
    using (var brush = new LinearGradientBrush(R(28, 24, 168, 72), Color.FromArgb(90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
    {
        graphics.FillPath(brush, glow);
    }

    using (var shadow = RoundedRectangle(R(58, 53, 134, 158), V(24)))
    using (var shadowBrush = new SolidBrush(Color.FromArgb(62, 16, 39, 38)))
    {
        graphics.FillPath(shadowBrush, shadow);
    }

    using (var paper = RoundedRectangle(R(54, 48, 134, 158), V(24)))
    using (var paperBrush = new LinearGradientBrush(R(54, 48, 134, 158), Color.FromArgb(255, 255, 253, 241), Color.FromArgb(255, 237, 245, 237), 90f))
    {
        graphics.FillPath(paperBrush, paper);
    }

    using (var topBand = RoundedRectangle(R(70, 66, 102, 20), V(10)))
    using (var bandBrush = new SolidBrush(Color.FromArgb(255, 216, 157, 93)))
    {
        graphics.FillPath(bandBrush, topBand);
    }

    using (var linePen = new Pen(Color.FromArgb(255, 181, 204, 195), Math.Max(1.4f, V(5))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
    {
        graphics.DrawLine(linePen, V(80), V(108), V(158), V(108));
        graphics.DrawLine(linePen, V(80), V(132), V(146), V(132));
    }

    using (var checkPen = new Pen(Color.FromArgb(255, 34, 132, 111), Math.Max(2.4f, V(13))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
    {
        graphics.DrawLines(checkPen, new[]
        {
            new PointF(V(78), V(160)),
            new PointF(V(105), V(184)),
            new PointF(V(160), V(126))
        });
    }

    using (var tomatoShadow = new SolidBrush(Color.FromArgb(65, 28, 45, 43)))
    {
        graphics.FillEllipse(tomatoShadow, R(132, 150, 80, 80));
    }

    using (var tomato = new LinearGradientBrush(R(126, 144, 80, 80), Color.FromArgb(255, 230, 93, 74), Color.FromArgb(255, 193, 67, 75), 90f))
    {
        graphics.FillEllipse(tomato, R(126, 144, 80, 80));
    }

    using (var innerPen = new Pen(Color.FromArgb(210, 255, 238, 218), Math.Max(1.1f, V(6))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
    {
        graphics.DrawArc(innerPen, R(140, 158, 52, 52), -88, 275);
    }

    using (var handPen = new Pen(Color.FromArgb(230, 255, 245, 224), Math.Max(1.2f, V(7))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
    {
        graphics.DrawLine(handPen, V(166), V(184), V(166), V(164));
        graphics.DrawLine(handPen, V(166), V(184), V(181), V(194));
    }

    using (var leafBrush = new SolidBrush(Color.FromArgb(255, 113, 174, 92)))
    {
        graphics.FillPolygon(leafBrush, new[]
        {
            new PointF(V(164), V(143)),
            new PointF(V(149), V(126)),
            new PointF(V(171), V(133)),
            new PointF(V(188), V(122)),
            new PointF(V(181), V(146))
        });
    }

    using var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    return stream.ToArray();
}

static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
{
    var path = new GraphicsPath();
    var diameter = radius * 2;
    path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
    path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
    path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
    path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
    path.CloseFigure();
    return path;
}

static void WriteIco(string path, IReadOnlyList<(int Size, byte[] Bytes)> images)
{
    using var stream = File.Create(path);
    using var writer = new BinaryWriter(stream);

    writer.Write((ushort)0);
    writer.Write((ushort)1);
    writer.Write((ushort)images.Count);

    var offset = 6 + images.Count * 16;
    foreach (var image in images)
    {
        writer.Write((byte)(image.Size == 256 ? 0 : image.Size));
        writer.Write((byte)(image.Size == 256 ? 0 : image.Size));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(image.Bytes.Length);
        writer.Write(offset);
        offset += image.Bytes.Length;
    }

    foreach (var image in images)
    {
        writer.Write(image.Bytes);
    }
}

static string FindWorkspaceRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "DailyTaskStudio")))
        {
            return dir.FullName;
        }

        dir = dir.Parent;
    }

    throw new InvalidOperationException("无法定位项目根目录。");
}
