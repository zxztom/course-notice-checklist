using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class DrawIcon
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    private static GraphicsPath RoundPlate()
    {
        var path = new GraphicsPath();
        path.AddArc(9, 9, 112, 112, 180, 90);
        path.AddArc(135, 9, 112, 112, 270, 90);
        path.AddArc(135, 135, 112, 112, 0, 90);
        path.AddArc(9, 135, 112, 112, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath Paper()
    {
        var path = new GraphicsPath();
        path.AddLine(73, 52, 148, 52);
        path.AddLine(148, 52, 188, 91);
        path.AddLine(188, 91, 188, 186);
        path.AddBezier(188, 186, 188, 193, 182, 199, 175, 199);
        path.AddLine(175, 199, 73, 199);
        path.AddBezier(73, 199, 65, 199, 59, 193, 59, 186);
        path.AddLine(59, 186, 59, 65);
        path.AddBezier(59, 65, 59, 58, 65, 52, 73, 52);
        path.CloseFigure();
        return path;
    }

    private static Bitmap Render()
    {
        var canvas = new Bitmap(1024, 1024, PixelFormat.Format32bppArgb);
        using (var graphic = Graphics.FromImage(canvas))
        using (var plate = RoundPlate())
        using (var paper = Paper())
        using (var gradient = new LinearGradientBrush(new Point(36, 12), new Point(216, 253),
                   Color.FromArgb(35, 107, 81), Color.FromArgb(19, 59, 49)))
        using (var cream = new SolidBrush(Color.FromArgb(255, 252, 233)))
        using (var mint = new SolidBrush(Color.FromArgb(216, 239, 165)))
        using (var shade = new SolidBrush(Color.FromArgb(64, 9, 43, 30)))
        using (var check = new Pen(Color.FromArgb(24, 85, 66), 14.5f))
        {
            graphic.SmoothingMode = SmoothingMode.AntiAlias;
            graphic.ScaleTransform(4, 4);
            graphic.FillPath(gradient, plate);
            var saved = graphic.Save();
            graphic.TranslateTransform(4, 9);
            graphic.FillPath(shade, paper);
            graphic.Restore(saved);
            graphic.FillPath(cream, paper);
            graphic.FillPolygon(mint, new[] { new Point(148, 52), new Point(188, 91), new Point(148, 91) });
            check.StartCap = check.EndCap = LineCap.Round;
            check.LineJoin = LineJoin.Round;
            graphic.DrawLines(check, new[] { new Point(89, 134), new Point(112, 155), new Point(158, 109) });
        }
        return canvas;
    }

    private static byte[] Png(Bitmap source, int size)
    {
        using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var graphic = Graphics.FromImage(image))
        using (var stream = new MemoryStream())
        {
            graphic.CompositingMode = CompositingMode.SourceCopy;
            graphic.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphic.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphic.DrawImage(source, 0, 0, size, size);
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    public static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Provide the ICO and PNG output paths.");
        using (var source = Render())
        using (var ico = new BinaryWriter(File.Create(args[0])))
        {
            var images = new List<byte[]>();
            foreach (int size in Sizes) images.Add(Png(source, size));
            File.WriteAllBytes(args[1], images[images.Count - 1]);
            ico.Write((ushort)0);
            ico.Write((ushort)1);
            ico.Write((ushort)Sizes.Length);
            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                ico.Write((byte)(Sizes[i] == 256 ? 0 : Sizes[i]));
                ico.Write((byte)(Sizes[i] == 256 ? 0 : Sizes[i]));
                ico.Write((byte)0);
                ico.Write((byte)0);
                ico.Write((ushort)1);
                ico.Write((ushort)32);
                ico.Write(images[i].Length);
                ico.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) ico.Write(image);
        }
    }
}
