namespace Tower.Mapping;

// Local coordinates keep the crest and the level pad attached during moves.
// All 512-unit tiles sample the same field, including their shared edges.
public sealed record GroundShape(int Width, int Depth, Point Crest, Point Radii, Point? Pad = null, Point? Extent = null)
{
    public int Height(int x, int y)
    {
        static double Bell(double t) => Math.Abs(t) >= 1 ? 0 : Math.Pow(1 - t * t, 2);
        double factor = Bell((x - Crest.X) / (double)Radii.X) * Bell((y - Crest.Y) / (double)Radii.Y);
        double edge = Math.Min(Math.Min(x, Width - x), Math.Min(y, Depth - y));
        if (Pad is Point p && Extent is Point e)
        {
            int dx = Math.Max(p.X - x, x - p.X - e.X), dy = Math.Max(p.Y - y, y - p.Y - e.Y);
            edge = Math.Min(edge, Math.Max(dx, dy) - 64);
        }
        return (int)Math.Round(Radii.Z * factor * Math.Clamp(edge / 128, 0, 1));
    }

    public GroundShape Change(Point at, Point size, bool flatten)
    {
        if (at.X < 0 || at.Y < 0 || at.X > Width || at.Y > Depth || at.Z != 0)
            throw new ArgumentException("Choose a location on this terrain at base grade.");
        if (flatten)
        {
            if (size.X is < 1 or > 2048 || size.Y is < 1 or > 2048 || size.Z != 0 ||
                at.X + size.X > Width || at.Y + size.Y > Depth)
                throw new ArgumentException("Keep the flat rectangle inside the terrain with size [width,depth,0].");
            return this with { Pad = at, Extent = size };
        }
        if (size.X is < 128 or > 4096 || size.Y is < 128 or > 4096 || size.Z is < 0 or > 256)
            throw new ArgumentException("Use [east radius,north radius,rise] with radii 128–4096 and rise 0–256.");
        return this with { Crest = at, Radii = size };
    }

    public IEnumerable<Brush> Tiles(Piece p)
    {
        if (Width is < 512 or > 2048 || Depth is < 512 or > 2048 || Width % 512 != 0 || Depth % 512 != 0 ||
            p.Size != new Point(Width, Depth, 16) || p.End.Z + Radii.Z > 8192 || p.Paint != null || p.Finish == "sky")
            throw new ArgumentException("Terrain size must be [width,depth,16], in multiples of 512 up to 2048.");
        for (int y = 0; y < Depth; y += 512)
            for (int x = 0; x < Width; x += 512)
            {
                var a = new Point(p.At.X + x, p.At.Y + y, p.At.Z);
                yield return new(a, new(a.X + 512, a.Y + 512, p.End.Z), SceneCatalog.Material(p.Finish))
                {
                    Key = new(200000 + p.Id * 160 + (y / 512 * 4 + x / 512) * 10, p.Label),
                    Terrain = new(Radii.Z, Column: x / 512, Row: y / 512) { Shape = this }
                };
            }
    }
}

public sealed record Daylight(string Sky, SunDirection Sun, string Direct, string Ambient)
{
    public static Daylight Resolve(string finish) => finish switch
    {
        "day" => new("tides", new(135, 56), "255 244 218 450", "169 201 255 140"),
        "afternoon" => new("sky_dust", new(25, 22), "255 182 111 540", "164 181 222 135"),
        "cloud" => new("train", new(180, 40), "220 233 255 170", "192 205 220 210"),
        // Preserve the first experimental revision, excluded from new edits.
        "overcast" => new("sky_day01_06", new(180, 40), "220 233 255 170", "192 205 220 210"),
        _ => throw new ArgumentException("Choose day, afternoon or cloud.")
    };

    internal Entity Environment(Piece p) => new("light_environment", p.At, new Dictionary<string, string>
    {
        ["angles"] = FormattableString.Invariant($"0 {Sun.Azimuth} 0"),
        ["pitch"] = FormattableString.Invariant($"-{Sun.Elevation}"),
        ["_light"] = Direct, ["_ambient"] = Ambient,
        ["_lightHDR"] = "-1 -1 -1 1", ["_ambientHDR"] = "-1 -1 -1 1",
        ["_lightscaleHDR"] = "1", ["_AmbientScaleHDR"] = "1", ["SunSpreadAngle"] = "3"
    }) { Key = p.Key };
}
