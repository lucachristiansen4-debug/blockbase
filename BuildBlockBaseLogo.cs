using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class BuildBlockBaseLogo
{
    private static readonly Color Dark = Color.FromArgb(18, 22, 27);
    private static readonly Color Green = Color.FromArgb(111, 213, 133);

    private static PointF[] Points(params float[] values)
    {
        PointF[] points = new PointF[values.Length / 2];
        for (int i = 0; i < points.Length; i++) points[i] = new PointF(values[i * 2], values[i * 2 + 1]);
        return points;
    }

    private static Bitmap DrawIcon(int size)
    {
        Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 512F, size / 512F);
            using (GraphicsPath rounded = new GraphicsPath())
            {
                rounded.AddArc(16, 16, 216, 216, 180, 90);
                rounded.AddArc(280, 16, 216, 216, 270, 90);
                rounded.AddArc(280, 280, 216, 216, 0, 90);
                rounded.AddArc(16, 280, 216, 216, 90, 90);
                rounded.CloseFigure();
                using (SolidBrush bg = new SolidBrush(Dark)) g.FillPath(bg, rounded);
            }
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(190, 11, 14, 17))) g.FillEllipse(shadow, 114, 386, 284, 44);
            using (Pen edge = new Pen(Dark, 14F))
            {
                edge.LineJoin = LineJoin.Round;
                PointF[] top = Points(256, 80, 397, 162, 256, 244, 115, 162);
                PointF[] left = Points(115, 162, 256, 244, 256, 404, 115, 322);
                PointF[] right = Points(397, 162, 256, 244, 256, 404, 397, 322);
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(154, 233, 169))) g.FillPolygon(brush, top);
                g.DrawPolygon(edge, top);
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(69, 159, 94))) g.FillPolygon(brush, left);
                g.DrawPolygon(edge, left);
                using (SolidBrush brush = new SolidBrush(Green)) g.FillPolygon(brush, right);
                g.DrawPolygon(edge, right);
            }
            using (Pen seam = new Pen(Dark, 14F))
            {
                seam.StartCap = LineCap.Round; seam.EndCap = LineCap.Round;
                g.DrawLine(seam, 256, 244, 256, 404);
            }
            using (Pen highlight = new Pen(Color.FromArgb(205, 200, 246, 207), 8F))
            {
                highlight.StartCap = LineCap.Round; highlight.EndCap = LineCap.Round; highlight.LineJoin = LineJoin.Round;
                g.DrawLines(highlight, Points(167, 167, 256, 219, 345, 167));
            }
        }
        return bitmap;
    }

    private static void SaveIconFile(string path)
    {
        using (Bitmap bitmap = DrawIcon(256))
        using (MemoryStream png = new MemoryStream())
        {
            bitmap.Save(png, ImageFormat.Png);
            byte[] bytes = png.ToArray();
            using (BinaryWriter writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
                writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((ushort)1); writer.Write((ushort)32); writer.Write((uint)bytes.Length); writer.Write((uint)22);
                writer.Write(bytes);
            }
        }
    }

    private static void SaveWordmark(string path)
    {
        using (Bitmap image = new Bitmap(1160, 320, PixelFormat.Format32bppArgb))
        using (Graphics g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using (Bitmap icon = DrawIcon(300)) g.DrawImage(icon, 0, 10, 300, 300);
            using (Font title = new Font("Segoe UI", 48F, FontStyle.Bold, GraphicsUnit.Point))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(243, 247, 244))) g.DrawString("BLOCKBASE", title, brush, 340, 61);
            using (Font subtitle = new Font("Segoe UI", 13F, FontStyle.Bold, GraphicsUnit.Point))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(154, 169, 160))) g.DrawString("MINECRAFT JAVA LAUNCHER", subtitle, brush, 345, 183);
            using (SolidBrush accent = new SolidBrush(Green)) g.FillRoundedRectangle(accent, 345, 235, 132, 6, 3);
            image.Save(path, ImageFormat.Png);
        }
    }

    private static void Main()
    {
        using (Bitmap icon = DrawIcon(512)) icon.Save("BlockBase-icon.png", ImageFormat.Png);
        SaveWordmark("BlockBase-logo.png");
        SaveIconFile("BlockBase.ico");
    }
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, float x, float y, float width, float height, float radius)
    {
        using (GraphicsPath path = new GraphicsPath())
        {
            float diameter = radius * 2;
            path.AddArc(x, y, diameter, diameter, 180, 90);
            path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
            path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
            path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            graphics.FillPath(brush, path);
        }
    }
}
