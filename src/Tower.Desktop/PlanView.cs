using System.Windows;
using System.Windows.Media;
using Tower.Mapping;
using Point = System.Windows.Point;

namespace Tower.Desktop;

public sealed class PlanView : FrameworkElement
{
    private RoomPlan plan = new();
    private int? stage;
    public bool Overhead { get; private set; }
    public WalkRoute? Highlight { get; private set; }
    public void Trace(WalkRoute route)
    {
        Overhead = true;
        Highlight = route;
        InvalidateVisual();
    }
    public void Toggle()
    {
        Overhead = !Overhead;
        InvalidateVisual();
    }
    public void Show(RoomPlan next, int? confirmed = null)
    {
        if (next != plan) Overhead = next.Layout != null || next.Design != null;
        plan = next;
        Highlight = null;
        stage = confirmed;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (size.Width < 50 || size.Height < 50) return;
        static SolidColorBrush Ink(string hex) => new((Color)ColorConverter.ConvertFromString("#" + hex));
        var grid = new Pen(Ink("1C2A34"), 0.7);
        dc.PushClip(new RectangleGeometry(new Rect(size), 8, 8));
        for (double x = -size.Height * 2; x < size.Width + 2 * size.Height; x += 32)
            foreach (int i in new[] { -1, 1 })
                dc.DrawLine(grid, new(x, 0), new(x + i * size.Height * 2, size.Height));
        int w = plan.Width, d = plan.Depth, h = plan.Height;
        var rooms = plan.Design?.Place();
        int ox = rooms == null ? 0 : rooms.Min(r => r.Left) + w / 2;
        int oy = rooms == null ? 0 : rooms.Min(r => r.Bottom) + d / 2;
        double scale = Math.Min((size.Width - 42) / (w + d + 64), (size.Height - 26) / ((w + d + 64) * 0.5 + h + 32));
        Point P(double x, double y, double z) => new(size.Width / 2 + (x - ox - y + oy) * scale, size.Height / 2 + ((x - ox + y - oy) * 0.5 - z + h / 2) * scale);
        void Face(string color, params Point[] points)
        {
            var geo = new StreamGeometry();
            using (var c = geo.Open()) { c.BeginFigure(points[0], true, true); c.PolyLineTo(points.Skip(1).ToArray(), true, false); }
            dc.DrawGeometry(Ink(color), new Pen(Ink("101B23"), 0.8), geo);
        }
        void Box(int x, int y, int z, int a, int b, int t, string left, string right, string top)
        {
            Face(left, P(x, b, z), P(a, b, z), P(a, b, t), P(x, b, t));
            Face(right, P(a, y, z), P(a, b, z), P(a, b, t), P(a, y, t));
            Face(top, P(x, y, t), P(a, y, t), P(a, b, t), P(x, b, t));
        }
        int upto = stage ?? plan.Batches().Count - 1;
        var map = plan.At(upto);
        var origin = map.Entities.Single(e => e.ClassName == "info_player_start").Origin;
        var crate = map.Entities.Single(e => e.ClassName == "prop_physics").Origin;
        void Relief(Tower.Mapping.Brush brush, Func<int, int, int, Point> project)
        {
            var terrain = brush.Terrain!;
            int step = (brush.Max.X - brush.Min.X) / 8;
            Point Sample(int x, int y) => project(brush.Min.X + x * step, brush.Min.Y + y * step, terrain.Height(x, y));
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    int value = terrain.Height(x, y) + terrain.Height(x + 1, y + 1);
                    string color = value switch
                    {
                        < 12 => "365A4B",
                        < 32 => "49785D",
                        < 60 => "649468",
                        < 84 => "86AE72",
                        _ => "BCD385"
                    };
                    Face(color, Sample(x, y), Sample(x + 1, y), Sample(x + 1, y + 1), Sample(x, y + 1));
                }
        }
        if (Overhead)
        {
            double unit = Math.Min((size.Width - 30) / (w + 32), (size.Height - 30) / (d + 32));
            Point XY(int x, int y) => new(size.Width / 2 + (x - ox) * unit, size.Height / 2 + (rooms == null ? y : oy - y) * unit);
            var outline = new Pen(Ink("142029"), 0.7);
            foreach (var b in map.Brushes.Where(b => b.Min.Z < h - 4 && b.Min.Z < 88))
            {
                string fill = b.Terrain != null ? "507B52" : b.Min.Z < 0 ? "293F4A" : b.Max.Z == 64 && b.Min.Z == 0 ? "68B4C7" :
                    b.Max.Z < h && b.Faces[0].Material == RoomPlan.Steel ? "889FAE" : "CBDBDD";
                dc.DrawRectangle(Ink(fill), outline, new Rect(XY(b.Min.X, b.Min.Y), XY(b.Max.X, b.Max.Y)));
                if (b.Terrain != null) Relief(b, (x, y, _) => XY(x, y));
            }
            if (plan.Layout != null && upto == plan.Batches().Count - 1)
            {
                var floor = new FloorLayout(plan.Layout);
                var route = new Pen(Ink("75D6BE"), 1.6) { DashStyle = DashStyles.Dash };
                foreach (var (a, b) in floor.Links) dc.DrawLine(route, XY(a.X, a.Y), XY(b.X, b.Y));
                foreach (var p in floor.Rooms) dc.DrawEllipse(Ink("95E8D2"), outline, XY(p.X, p.Y), 3, 3);
            }
            dc.DrawRectangle(Ink("FFA069"), outline, new Rect(XY(crate.X - 24, crate.Y - 24), XY(crate.X + 24, crate.Y + 24)));
            dc.DrawEllipse(Ink("83EDB0"), outline, XY(origin.X, origin.Y), 5, 5);
            if (rooms != null)
            {
                var route = new Pen(Ink("75D6BE"), 1.6) { DashStyle = DashStyles.Dash };
                if (upto == plan.Batches().Count - 1)
                {
                    foreach (var (a, b) in plan.Design!.Project(plan).Paths)
                        dc.DrawLine(route, XY(a.X, a.Y), XY(b.X, b.Y));
                    if (Highlight != null)
                    {
                        var active = new Pen(Ink("FFD095"), 3);
                        foreach (var (a, b) in Highlight.Links.SelectMany(l => l.Legs))
                            dc.DrawLine(active, XY(a.X, a.Y), XY(b.X, b.Y));
                    }
                }
                foreach (var room in rooms)
                {
                    var p = XY(room.X, room.Y);
                    string hue = room.Spec.Light switch { "cool" => "97D4FF", "warm" => "FFD095", _ => "EFF4F8" };
                    var label = new FormattedText(room.Spec.Name, System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 12, Ink(hue), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                    {
                        MaxTextWidth = Math.Max(1, room.Spec.Width * unit - 12),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                        TextAlignment = TextAlignment.Center
                    };
                    dc.DrawRectangle(Ink("15252D"), room.Spec.Name == plan.Design!.Focus ? new Pen(Ink("51E5F5"), 1) : null,
                        new Rect(p.X - label.Width / 2 - 4, p.Y - 11, label.Width + 8, 22));
                    dc.DrawText(label, new(p.X - label.MaxTextWidth / 2, p.Y - label.Height / 2));
                }
            }
            dc.Pop();
            return;
        }
        foreach (var b in map.Brushes.OrderBy(b => b.Min.X + b.Min.Y))
        {
            var l = b.Min; var r = b.Max;
            if (b.Terrain != null) { Relief(b, (x, y, z) => P(x, y, z)); continue; }
            if (r.Z < 0) continue;
            if (l.Z >= h || b.Key?.Path.EndsWith("/roof") == true) continue;
            if (rooms == null && l.Z == 0 && (l.X >= w / 2 || l.Y >= d / 2)) continue;
            if (rooms != null && (b.Key!.Path.EndsWith("/east/wall") || b.Key.Path.EndsWith("/north/wall"))) continue;
            if (plan.Layout != null && r.Z == h &&
                ((r.X + w / 2) % 512 == 0 && r.X - l.X == 16 || (r.Y + d / 2) % 512 == 0 && r.Y - l.Y == 16)) continue;
            bool floor = l.Z < 0, lamp = l.Z == h - 4 || b.Key?.Path.EndsWith("/panel") == true, steel = b.Faces[0].Material == RoomPlan.Steel;
            Box(l.X, l.Y, l.Z, r.X, r.Y, r.Z, lamp ? "FFE396" : steel ? "415966" : "71848B", lamp ? "FFC371" : steel ? "344754" : "546773", lamp ? "FFF9D9" : floor ? "435963" : steel ? "91B0BD" : "B4C3C6");
            if (floor)
            {
                var tile = new Pen(Ink("516C78"), 0.65);
                for (int x = l.X; x < r.X; x += 64) dc.DrawLine(tile, P(x, l.Y, 1), P(x, r.Y, 1));
                for (int y = l.Y; y < r.Y; y += 64) dc.DrawLine(tile, P(l.X, y, 1), P(r.X, y, 1));
            }
        }
        Box(crate.X - 24, crate.Y - 24, 0, crate.X + 24, crate.Y + 24, 48, "AF613B", "D78048", "FFB574");
        var spawn = P(origin.X, origin.Y, 2);
        dc.DrawEllipse(Ink("7CDEBA"), new Pen(Ink("132D29"), 1), spawn, 6, 3);
        dc.DrawLine(new Pen(Ink("7CDEBA"), 1.8), spawn, P(origin.X, origin.Y, 64));
        dc.Pop();
    }
}
