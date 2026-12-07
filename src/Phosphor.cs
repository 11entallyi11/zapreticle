using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Xml;
using Media = System.Windows.Media;

namespace ZapretTrayManager
{
    internal static class Phosphor
    {
        static readonly Dictionary<string, GraphicsPath> paths = new Dictionary<string, GraphicsPath>();

        internal static void Draw(Graphics graphics, string name, int x, int y, int size, Color color, float glow = 0)
        {
            GraphicsPath path;
            if (!paths.TryGetValue(name, out path))
            {
                path = new GraphicsPath(FillMode.Winding);
                var svg = new XmlDocument { XmlResolver = null };
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Phosphor." + name + ".svg"))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    svg.Load(reader);
                foreach (XmlElement shape in svg.GetElementsByTagName("path"))
                {
                    var geometry = Media.Geometry.Parse(shape.GetAttribute("d")).GetFlattenedPathGeometry();
                    foreach (var figure in geometry.Figures)
                    {
                        var points = new List<PointF> { ToPoint(figure.StartPoint) };
                        foreach (var segment in figure.Segments)
                        {
                            var line = segment as Media.LineSegment;
                            if (line != null) points.Add(ToPoint(line.Point));
                            else foreach (var point in ((Media.PolyLineSegment)segment).Points) points.Add(ToPoint(point));
                        }
                        if (points.Count >= 3) path.AddPolygon(points.ToArray());
                    }
                }
                paths.Add(name, path);
            }
            var state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TranslateTransform(x, y);
                graphics.ScaleTransform(size / 256f, size / 256f);
                if (glow > 0)
                {
                    using (var outer = new Pen(Color.FromArgb((int)(25 * glow), color), 42) { LineJoin = LineJoin.Round })
                    using (var inner = new Pen(Color.FromArgb((int)(62 * glow), color), 22) { LineJoin = LineJoin.Round })
                    {
                        graphics.DrawPath(outer, path);
                        graphics.DrawPath(inner, path);
                    }
                }
                using (var brush = new SolidBrush(color)) graphics.FillPath(brush, path);
            }
            finally { graphics.Restore(state); }
        }

        static PointF ToPoint(System.Windows.Point point) { return new PointF((float)point.X, (float)point.Y); }
    }
}
