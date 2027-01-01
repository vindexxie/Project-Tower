namespace Tower.Mapping;

public sealed partial record Scene
{
    private static bool Touches(Piece p, Brush v) => p.At.X < v.Max.X && p.End.X > v.Min.X &&
        p.At.Y < v.Max.Y && p.End.Y > v.Min.Y;

    // Bound each pair of triangles by its four vertices, independently of diagonal.
    private static IEnumerable<(Point Min, Point Max, int High, bool Steep)> Cells(Piece p, Brush v)
    {
        if (!Touches(p, v)) yield break;
        var g = p.Ground!;
        for (int x = Math.Max(0, (v.Min.X - p.At.X) / 64 * 64); x < Math.Min(g.Width, v.Max.X - p.At.X); x += 64)
            for (int y = Math.Max(0, (v.Min.Y - p.At.Y) / 64 * 64); y < Math.Min(g.Depth, v.Max.Y - p.At.Y); y += 64)
            {
                int a = g.Height(x, y), b = g.Height(x + 64, y), c = g.Height(x, y + 64), d = g.Height(x + 64, y + 64);
                int top = Math.Max(Math.Max(a, b), Math.Max(c, d));
                int dx = Math.Max(Math.Abs(a - b), Math.Abs(c - d)), dy = Math.Max(Math.Abs(a - c), Math.Abs(b - d));
                yield return (new(Math.Max(p.At.X + x, v.Min.X), Math.Max(p.At.Y + y, v.Min.Y), p.End.Z),
                    new(Math.Min(p.At.X + x + 64, v.Max.X), Math.Min(p.At.Y + y + 64, v.Max.Y), p.End.Z + top),
                    top, dx * dx + dy * dy > 40 * 40);
            }
    }

    private void CheckGround(List<string> issues)
    {
        foreach (var t in Objects.Where(p => p.Ground != null))
        {
            var baseBox = t.Volume();
            if (!Supported(baseBox)) issues.Add($"Terrain #{t.Id} needs a sealing foundation at Z {t.At.Z}.");
            foreach (var p in Objects.Where(p => p != t))
            {
                if (p.Ground != null && p.End.Z == t.End.Z &&
                    (p.At.X == t.End.X || p.End.X == t.At.X) && p.At.Y < t.End.Y && p.End.Y > t.At.Y && (p.At.Y - t.At.Y) % 512 != 0 ||
                    p.Ground != null && p.End.Z == t.End.Z &&
                    (p.At.Y == t.End.Y || p.End.Y == t.At.Y) && p.At.X < t.End.X && p.End.X > t.At.X && (p.At.X - t.At.X) % 512 != 0)
                    issues.Add($"Align adjacent terrain #{t.Id} and #{p.Id} on the same 512 grid.");
                if (p.Kind is not ("box" or "light" or "environment" or "terrain") || p.At.Z < t.End.Z ||
                    p.At.Z > t.End.Z + t.Ground!.Radii.Z) continue;
                var v = p.Size == null ? new Brush(p.At, new(p.At.X + 1, p.At.Y + 1, p.At.Z + 1), "POINT") : p.Volume();
                if (Cells(t, v).Any(c => c.Max.Z > p.At.Z))
                    issues.Add($"#{p.Id} intersects raised terrain #{t.Id}. Flatten its footprint or move it.");
            }
        }
    }

    public Point[] Route(Point start, Point end)
    {
        var legs = Objects.Where(p => p.Kind == "waypoint").Select(p => p.At).ToArray();
        return legs.Length > 0 ? [start, .. legs] : [start, end];
    }

    // Nominal centerline heights are hints for in-game downward probes.
    // Only the engine can report the actual hull contact position.
    public Point Surface(Point at)
    {
        var t = Objects.FirstOrDefault(p => p.Ground != null && p.End.Z == at.Z &&
            p.At.X <= at.X && p.End.X > at.X && p.At.Y <= at.Y && p.End.Y > at.Y);
        if (t == null) return at;
        int x = at.X - t.At.X, y = at.Y - t.At.Y, u = x % 64, v = y % 64;
        int H(int i, int j) => t.Ground!.Height(x - u + i * 64, y - v + j * 64);
        int z = ((64 - u) * ((64 - v) * H(0, 0) + v * H(0, 1)) + u * ((64 - v) * H(1, 0) + v * H(1, 1)) + 2048) / 4096;
        return at with { Z = at.Z + z };
    }
}
