using System.Windows;
using System.Windows.Media;
using Tower.Core;
using Tower.Mapping;
using Point = System.Windows.Point;

namespace Tower.Desktop;

public sealed class SceneView : FrameworkElement
{
    private Scene scene = Scene.Empty;
    private TrialFeedback? trial;
    private readonly List<(Geometry Shape, Piece Piece)> targets = [];
    public bool Plan { get; private set; }
    public Action<Piece?>? Picked;
    private int? picked;
    private double zoom = 1;
    private Vector pan;
    protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
    {
        var next = Math.Clamp(zoom * (e.Delta > 0 ? 1.25 : 0.8), 1, 8);
        var cursor = e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2);
        pan = next == 1 ? new Vector() : cursor + (pan - cursor) * (next / zoom);
        zoom = next;
        InvalidateVisual();
        e.Handled = true;
    }
    public void Set(Scene value, TrialFeedback? observation = null)
    {
        scene = value;
        trial = observation?.SameScene == true ? observation : null;
        zoom = 1; pan = new();
        picked = null;
        Picked?.Invoke(null);
        InvalidateVisual();
    }
    public void Toggle() { Plan = !Plan; Set(scene, trial); }
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.ClickCount == 2) { Set(scene, trial); return; }
        var hit = targets.LastOrDefault(t => t.Shape.FillContains(p)).Piece;
        picked = hit?.Id;
        Picked?.Invoke(hit);
        InvalidateVisual();
    }
    private static SolidColorBrush ColorBrush(string hex) => new((Color)ColorConverter.ConvertFromString("#" + hex));
    private static IEnumerable<Piece> Sorted(Piece[] boxes)
    {
        static bool Behind(Piece a, Piece b) => a.At.X >= b.End.X || a.At.Y >= b.End.Y || a.End.Z <= b.At.Z;
        var pending = boxes.OrderByDescending(p => p.At.Y + p.At.X - p.At.Z).ToList();
        while (pending.Count > 0)
        {
            int index = pending.FindIndex(p => !pending.Any(q => Behind(q, p) && !Behind(p, q)));
            if (index < 0) index = 0;
            var next = pending[index];
            pending.RemoveAt(index);
            yield return next;
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        targets.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        dc.DrawRectangle(ColorBrush("101518"), null, new Rect(0, 0, w, h));
        Point Screen(double x, double y, double z) => Plan ? new(x, -y) : new(0.86 * x - 0.51 * y, -0.31 * x - 0.52 * y - 0.8 * z);
        var visible = scene.Objects.Where(p => p.Finish != "sky" && p.Kind != "environment").ToArray();
        var corners = visible.SelectMany(p => from x in new[] { p.At.X, p.End.X }
                                                    from y in new[] { p.At.Y, p.End.Y }
                                                    from z in new[] { p.At.Z, p.End.Z }
                                                    select Screen(x, y, z)).ToArray();
        Rect extent = Rect.Empty;
        foreach (var v in corners) extent.Union(v);
        if (extent.IsEmpty) extent = new Rect(-256, -256, 512, 512);
        double unit = zoom * Math.Min((w - 36) / Math.Max(96, extent.Width), Math.Max(20, h - 88) / Math.Max(96, extent.Height));
        Point P(int x, int y, int z)
        {
            var v = Screen(x, y, z);
            return new(pan.X + w / 2 + (v.X - extent.Left - extent.Width / 2) * unit, pan.Y + h / 2 + (v.Y - extent.Top - extent.Height / 2) * unit);
        }
        int step = 16;
        while (step * unit < 24) step *= 2;
        var grid = new Pen(ColorBrush("1D2A30"), 0.75);
        int cx = scene.Objects.Length == 0 ? 0 : (int)scene.Objects.Average(p => p.At.X);
        int cy = scene.Objects.Length == 0 ? 0 : (int)scene.Objects.Average(p => p.At.Y);
        int cz = scene.Objects.Length == 0 ? 0 : scene.Objects.Min(p => p.At.Z);
        for (int i = -64; i <= 64; i++)
        {
            int x = step * (cx / step + i), y = step * (cy / step + i);
            dc.DrawLine(grid, P(x, cy - 64 * step, cz), P(x, cy + 64 * step, cz));
            dc.DrawLine(grid, P(cx - 64 * step, y, cz), P(cx + 64 * step, y, cz));
        }
        var outline = new Pen(ColorBrush("29333B"), 0.8);
        var focus = new Pen(ColorBrush("51E5F5"), 2);
        void Face(Piece item, string fill, params Point[] points)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open()) { g.BeginFigure(points[0], true, true); g.PolyLineTo(points.Skip(1).ToArray(), true, false); }
            dc.DrawGeometry(ColorBrush(fill), picked == item.Id ? focus : outline, shape);
            targets.Add((shape, item));
        }
        var boxes = visible.Where(p => p.Size != null).ToArray();
        int level = Plan ? scene.PlanLevel() : 0;
        foreach (var b in Plan ? boxes.Where(p => p.At.Z <= level + 80).OrderBy(p => p.At.Z) : Sorted(boxes))
        {
            var (x, y, z) = b.At; var (a, d, t) = b.End;
            static (string West, string South, string Top) Palette(string finish) => finish switch
            {
                "grass" => ("414C39", "5E7549", "79955A"),
                "brick" => ("743F38", "A45F4F", "C9866A"),
                "boards" or "timber" => ("74503D", "A4734B", "CCA275"),
                "steelplate" => ("384952", "526575", "667F90"),
                "plaster" => ("8E8780", "BFBAB0", "EFE8D5"),
                "drum" or "bucket" => ("426164", "4C8A90", "66B0B1"),
                "crate" or "longcrate" or "pallet" or "bin" or "chair" => ("875424", "C7873E", "FAC879"),
                "metal" => ("3F5D6C", "567887", "90B3C0"),
                "tile" => ("AD805A", "DEAC76", "FFE0AF"),
                "slab" => ("44515D", "4E606C", "75848A"),
                _ => ("829196", "B4C3C4", "DFE7E5")
            };
            if (b.Ground is { } ground)
            {
                for (int i = ground.Width - 64; i >= 0; i -= 64)
                    for (int j = ground.Depth - 64; j >= 0; j -= 64)
                    {
                        Point Tile(int u, int v) => P(x + i + u, y + j + v, t + ground.Height(i + u, j + v));
                        int rise = ground.Height(i + 32, j + 32);
                        string shade = rise switch { 0 => "486B53", < 18 => "608456", < 36 => "7E9A58", < 56 => "9DB466", _ => "C1C780" };
                        Face(b, shade, Tile(0, 0), Tile(64, 0), Tile(64, 64), Tile(0, 64));
                    }
                continue;
            }
            var west = Palette(b.Paint?.West ?? b.Finish).West;
            var south = Palette(b.Paint?.South ?? b.Finish).South;
            var top = Palette(b.Paint?.Top ?? b.Finish).Top;
            if (!Plan)
            {
                Face(b, west, P(x, y, z), P(x, d, z), P(x, d, t), P(x, y, t));
                Face(b, south, P(x, y, z), P(a, y, z), P(a, y, t), P(x, y, t));
            }
            Face(b, top, P(x, y, t), P(a, y, t), P(a, d, t), P(x, d, t));
            if (Plan && b.Kind == "prop")
            {
                if (b.Finish is "drum" or "bucket")
                    dc.DrawEllipse(null, outline, P((x + a) / 2, (y + d) / 2, t), (a - x) * unit * 0.39, (d - y) * unit * 0.39);
                if (b.Finish is "crate" or "longcrate" or "pallet")
                {
                    dc.DrawLine(outline, P(x, y, t), P(a, d, t));
                    dc.DrawLine(outline, P(x, d, t), P(a, y, t));
                }
            }
        }
        if (Plan)
        {
            var stops = scene.Objects.Where(p => p.Kind is "spawn" or "waypoint").OrderBy(p => p.Kind == "spawn" ? 0 : 1).ToArray();
            var path = trial?.Game != null ? trial.Route ?? [trial.From, trial.To] : stops.Select(p => p.At).ToArray();
            var color = ColorBrush(trial?.Game == null ? "FFDA82" : trial.Game.Passed ? "6EF2D6" : "FFA278");
            for (int i = 1; i < path.Length; i++)
            {
                var start = P(path[i - 1].X, path[i - 1].Y, path[i - 1].Z);
                var end = P(path[i].X, path[i].Y, path[i].Z);
                dc.DrawLine(new Pen(ColorBrush("1D2A30"), 4), start, end);
                dc.DrawLine(new Pen(color, 2) { DashStyle = DashStyles.Dash }, start, end);
                var mark = new EllipseGeometry(end, 4.5, 4.5);
                dc.DrawGeometry(color, i < stops.Length && picked == stops[i].Id ? focus : outline, mark);
                if (i < stops.Length) targets.Add((mark, stops[i]));
            }
            foreach (var s in scene.Objects.Where(p => p.Kind == "spawn"))
            {
                var c = P(s.At.X, s.At.Y, s.At.Z);
                Vector d = s.Finish switch { "east" => new(1, 0), "north" => new(0, -1), "west" => new(-1, 0), _ => new(0, 1) };
                Vector side = new(-d.Y, d.X);
                Face(s, "57F4BE", c + 14 * d, c - 9 * d + 9 * side, c - 5 * d, c - 9 * d - 9 * side);
            }
            foreach (var l in scene.Objects.Where(p => p.Kind == "light"))
            {
                var circle = new EllipseGeometry(P(l.At.X, l.At.Y, l.At.Z), 5, 5);
                dc.DrawGeometry(ColorBrush(l.Finish == "cool" ? "96E2FF" : l.Finish == "warm" ? "FFAE62" : "FFF2B0"), picked == l.Id ? focus : outline, circle);
                targets.Add((circle, l));
            }
        }
    }
}
