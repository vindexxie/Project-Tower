namespace Tower.Mapping;

// Aliases only. The agent cannot supply paths, entity classes or key/value data.
// Upright physics models use rounded-out placement envelopes and a small drop.
public sealed record PropSpec(string Model, Point Size, int Lift);
public static class SceneCatalog
{
    private static readonly Dictionary<string, PropSpec> Models = new()
    {
        ["crate"] = new(Room.Crate, new(44, 44, 44), 22),
        ["longcrate"] = new("models/props_junk/wood_crate002a.mdl", new(44, 72, 44), 22),
        ["drum"] = new("models/props_c17/oildrum001.mdl", new(32, 32, 48), 2),
        ["pallet"] = new("models/props_junk/wood_pallet001a.mdl", new(70, 78, 12), 7),
        ["bin"] = new("models/props_junk/plasticcrate01a.mdl", new(22, 30, 18), 10),
        ["bucket"] = new("models/props_junk/metalbucket01a.mdl", new(20, 20, 20), 11),
        ["chair"] = new("models/props_c17/furniturechair001a.mdl", new(24, 24, 38), 22)
    };
    private static readonly Dictionary<string, string> Surfaces = new()
    {
        ["sky"] = "TOOLS/TOOLSSKYBOX",
        ["grass"] = TerrainPatch.Material,
        ["metal"] = RoomPlan.Steel,
        ["tile"] = "TILE/TILEFLOOR003A",
        ["concrete"] = "CONCRETE/CONCRETEWALL001A",
        ["slab"] = "CONCRETE/CONCRETEFLOOR001A",
        ["brick"] = "BRICK/BRICKWALL001A",
        ["plaster"] = "PLASTER/PLASTERWALL003A",
        ["timber"] = "WOOD/WOODWALL002A",
        ["boards"] = "WOOD/WOODFLOOR001A",
        ["steelplate"] = "METAL/METALFLOOR001A"
    };
    public static IEnumerable<string> Materials => Surfaces.Keys;
    public static IEnumerable<string> Props => Models.Keys;
    public static string Material(string name) => Surfaces.TryGetValue(name, out var path) ? path :
        throw new ArgumentException("Choose a material from inspect_map.");
    public static PropSpec Prop(string name) => Models.TryGetValue(name, out var spec) ? spec :
        throw new ArgumentException("Choose a prop from inspect_map.");
}

// Same plane order as Brush. Null means inherit the brush finish.
public sealed record FacePaint(string? West = null, string? East = null, string? South = null, string? North = null, string? Bottom = null, string? Top = null)
{
    public FacePaint? Set(string face, string? finish)
    {
        var result = face switch
        {
            "west" => this with { West = finish },
            "east" => this with { East = finish },
            "south" => this with { South = finish },
            "north" => this with { North = finish },
            "bottom" => this with { Bottom = finish },
            "top" => this with { Top = finish },
            _ => throw new ArgumentException("Choose west, east, south, north, bottom or top.")
        };
        return result == new FacePaint() ? null : result;
    }
    internal string[] ResolvePaths(string fallback) => new[] { West, East, South, North, Bottom, Top }
        .Select(f => f == null ? fallback : SceneCatalog.Material(f)).ToArray();
}
