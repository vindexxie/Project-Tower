namespace Tower.Mapping;

public readonly record struct Point(int X, int Y, int Z)
{
    public override string ToString() => FormattableString.Invariant($"{X} {Y} {Z}");
}

public sealed record Face(Point A, Point B, Point C, string U, string V, string Material);

public sealed class Brush
{
    public ObjectKey? Key { get; init; }
    public TerrainPatch? Terrain { get; init; }
    public Point Min { get; }
    public Point Max { get; }
    public IReadOnlyList<Face> Faces { get; }

    public Brush(Point min, Point max, string material, string? underside = null, FacePaint? paint = null)
    {
        if (min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z ||
            Math.Min(min.X, Math.Min(min.Y, min.Z)) < -16384 ||
            Math.Max(max.X, Math.Max(max.Y, max.Z)) > 16384)
            throw new ArgumentException("Expected positive box dimensions inside the Source 1 grid.");

        Min = min;
        Max = max;
        var x = min with { X = max.X };
        var y = min with { Y = max.Y };
        var z = min with { Z = max.Z };
        var xy = x with { Y = max.Y };
        var yz = y with { Z = max.Z };
        var xz = x with { Z = max.Z };
        const string u = "[1 0 0 0] 0.25", v = "[0 1 0 0] 0.25";
        const string down = "[0 0 -1 0] 0.25", back = "[0 -1 0 0] 0.25";

        // The VMF plane normal points out of the brush in the direction (A-B) x (C-B).
        Faces = Array.AsReadOnly<Face>([
            new(z, min, y, v, down, material), new(xy, x, xz, v, down, material),
            new(x, min, z, u, down, material), new(yz, y, xy, u, down, material),
            new(y, min, x, u, back, underside ?? material), new(xz, z, yz, u, back, material)
        ]);
        if (paint != null)
        {
            var finishes = paint.ResolvePaths(material);
            Faces = Array.AsReadOnly(Faces.Select((f, i) => f with { Material = finishes[i] }).ToArray());
        }
    }

    public bool Overlaps(Brush other) =>
        Min.X < other.Max.X && Max.X > other.Min.X &&
        Min.Y < other.Max.Y && Max.Y > other.Min.Y &&
        Min.Z < other.Max.Z && Max.Z > other.Min.Z;
}

public sealed record ObjectKey(int Number, string Path);
public sealed record Entity(string ClassName, Point Origin, IReadOnlyDictionary<string, string> Properties)
{
    public ObjectKey? Key { get; init; }
}

public sealed record Map(IReadOnlyList<Brush> Brushes, IReadOnlyList<Entity> Entities, string Sky = "painted", SunDirection? Sun = null);

public static class Room
{
    public const string Crate = "models/props_junk/wood_crate001a.mdl";

    public static IReadOnlyList<Brush> Shell(int width, int depth, int height, int thickness)
    {
        if (width is <= 0 or > 32768 || depth is <= 0 or > 32768 || height is <= 0 or > 16384 ||
            width % 2 != 0 || depth % 2 != 0 || thickness is <= 0 or > 16384)
            throw new ArgumentException("Use positive dimensions with even width and depth.");

        int x = width / 2, y = depth / 2, a = x + thickness, b = y + thickness;
        const string wall = "CONCRETE/CONCRETEWALL001A";
        return [
            new(new(-a, -b, -thickness), new(a, b, 0), "TILE/TILEFLOOR003A"),
            new(new(-a, -b, height), new(a, b, height + thickness), "CONCRETE/CONCRETEFLOOR001A"),
            new(new(-a, -b, 0), new(-x, b, height), wall),
            new(new(x, -b, 0), new(a, b, height), wall),
            new(new(-x, -b, 0), new(x, -y, height), wall),
            new(new(-x, y, 0), new(x, b, height), wall)
        ];
    }

    public static Brush Fixture() => new(new(-64, -16, 252), new(64, 16, 256),
        "METAL/METALWALL001A", "LIGHTS/FLUORESCENTWHITE001A");

    public static Map Demo(bool includeFixture = true)
    {
        var brushes = Shell(512, 512, 256, 16).ToList();
        if (includeFixture) brushes.Add(Fixture());
        return new(brushes, [
            new("info_player_start", new(-144, -128, 8), new Dictionary<string, string> { ["angles"] = "0 35 0" }),
            new("light", new(0, 0, 224), new Dictionary<string, string> { ["_light"] = "255 239 210 450", ["_lightHDR"] = "-1 -1 -1 1", ["_lightscaleHDR"] = "1" }),
            new("prop_physics", new(96, 48, 24), new Dictionary<string, string> { ["model"] = Crate, ["angles"] = "0 15 0" })
        ]);
    }
}
