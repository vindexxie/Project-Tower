namespace Tower.Mapping;

public sealed record Batch(string Name, IReadOnlyList<Brush> Brushes)
{
    public string Bounds
    {
        get
        {
            int x = Brushes.Min(b => b.Min.X), y = Brushes.Min(b => b.Min.Y), z = Brushes.Min(b => b.Min.Z);
            int w = Brushes.Max(b => b.Max.X) - x, d = Brushes.Max(b => b.Max.Y) - y, h = Brushes.Max(b => b.Max.Z) - z;
            return FormattableString.Invariant($"{w}w {d}l {h}h @({x + w / 2} {y + d / 2} {z + h / 2})");
        }
    }
}

public sealed record RoomPlan(int Width = 512, int Depth = 512, int Height = 256,
    bool Pillars = false, bool Metal = false, bool Marker = false,
    bool Partition = false, bool Windows = false, bool Gallery = false,
    string? Layout = null, int DoorWidth = 128, int DoorHeight = 128, int Steps = 8,
    string Lighting = "warm", Blueprint? Design = null)
{
    public const string Tile = "TILE/TILEFLOOR001A";
    public const string Fluorescent = "LIGHTS/FLUORESCENTWHITE001A";
    public const string Steel = "METAL/METALWALL001A";
    public bool BackgroundOnly() => Design?.Spaces.Any(s => s.Sky || s.Relief != 0) == true;

    public IReadOnlyList<Batch> Batches()
    {
        if (Design != null) return Design.Project(this).Batches;
        if (Width is < 512 or > 1536 || Depth is < 512 or > 1536 || Height is < 192 or > 512 ||
            Width % 32 != 0 || Depth % 32 != 0 || Height % 32 != 0)
            throw new ArgumentException("Use multiples of 32. Width and depth 512–1536, height 192–512.");
        if (Lighting is not ("warm" or "cool" or "neutral")) throw new ArgumentException("Choose warm, neutral or cool lighting.");
        if (DoorWidth is < 80 or > 192 || DoorWidth % 16 != 0 ||
            DoorHeight is < 96 or > 192 || DoorHeight % 16 != 0 || DoorHeight > Height - 16)
            throw new ArgumentException("Use a doorway 80–192 wide and 96–192 high in multiples of 16, with 16 units above it.");
        if (!Partition && (Windows || DoorWidth != 128 || DoorHeight != 128))
            throw new ArgumentException("Openings require a dividing wall.");
        if (Steps is < 5 or > 12 || !Gallery && Steps != 8 ||
            Gallery && (56 + Steps * 16 + 64 > Width / 2 || Steps * 12 + 92 > Height))
            throw new ArgumentException("Use 5–12 gallery steps. Allow a 64-unit landing and 88 units of clear headroom. Try a wider or taller hall.");
        if (Layout != null) return new FloorLayout(Layout).Build(this);
        var shell = Room.Shell(Width, Depth, Height, 16);
        var batches = new List<Batch> { new("Floor and entities", [shell[0]]) };
        if (Marker) batches.Add(new("Earlier test edit", [new(new(-128, 96, 0), new(-96, 128, 16), Tile)]));
        batches.Add(new("Four walls", shell.Skip(2).Select(b => Metal ? new Brush(b.Min, b.Max, Steel) : b).ToArray()));
        if (Pillars)
        {
            List<Brush> columns = [];
            foreach (int x in new[] { -1, 1 })
                foreach (int y in new[] { -1, 1 })
                {
                    int a = x * (Width / 2 - 48), b = y * (Depth / 2 - 48);
                    columns.Add(new(new(a - 16, b - 16, 0), new(a + 16, b + 16, Height), Steel));
                }
            batches.Add(new("Corner pillars", columns));
        }
        if (Partition)
        {
            var pieces = new List<Brush>();
            void Span(int y1, int y2, int z1, int z2) => pieces.Add(new(new(-8, y1, z1), new(8, y2, z2),
                Metal ? Steel : "CONCRETE/CONCRETEWALL001A"));
            Openings(Depth / 2, Span);
            batches.Add(new(Windows ? "Doorway and windows" : "Doorway", pieces));
        }
        if (Gallery)
        {
            // Leave a 48-unit approach
            // past the partition, clearance around the crate and a 16-unit gap to pillars.
            List<Brush> stairs = [];
            int far = Depth / 2 - 80;
            for (int i = 0; i < Steps; i++)
            {
                int start = 56 + i * 16;
                stairs.Add(new(new(start, far - 80, 0), new(start + 16, far, (i + 1) * 12), Steel));
            }
            stairs.Add(new(new(56 + Steps * 16, -far, 0), new(Width / 2, far, Steps * 12), "TILE/TILEFLOOR003A"));
            batches.Add(new("Stairs and gallery", stairs));
        }
        List<Brush> roof = [shell[1]];
        foreach (int center in Partition ? new[] { -Width / 4, Width / 4 } : new[] { 0 })
            roof.Add(new(new(center - 64, -16, Height - 4), new(center + 64, 16, Height), Steel, Fluorescent));
        batches.Add(new("Ceiling and light", roof));
        return batches;
    }

    internal void Openings(int extent, Action<int, int, int, int> span)
    {
        int half = DoorWidth / 2, inner = half + 32, outer = inner + 96;
        span(-extent, extent, DoorHeight, Height);
        if (Windows)
        {
            span(-extent, -outer, 0, DoorHeight);
            span(-outer, -inner, 0, 64);
            span(-inner, -half, 0, DoorHeight);
            span(half, inner, 0, DoorHeight);
            span(inner, outer, 0, 64);
            span(outer, extent, 0, DoorHeight);
        }
        else { span(-extent, -half, 0, DoorHeight); span(half, extent, 0, DoorHeight); }
    }

    internal static Brush CrateSpace(IReadOnlyList<Entity> entities)
    {
        var c = entities.Single(e => e.ClassName == "prop_physics").Origin;
        return new(new(c.X - 32, c.Y - 32, 0), new(c.X + 32, c.Y + 32, 56), Steel);
    }

    public Map At(int stage)
    {
        if (Design != null) return Design.Project(this).At(stage);
        var batches = Batches();
        if (stage < 0 || stage >= batches.Count) throw new ArgumentOutOfRangeException(nameof(stage));
        var brushes = batches.Take(stage + 1).SelectMany(x => x.Brushes).ToArray();
        for (int i = 0; i < brushes.Length; i++)
            if (brushes.Skip(i + 1).Any(brushes[i].Overlaps)) throw new InvalidDataException("Plan contains overlapping brushes.");
        var layout = Layout == null ? null : new FloorLayout(Layout);
        var entities = layout?.Entities(this) ?? Room.Demo().Entities.Select(e => e.ClassName == "light" ?
            e with { Origin = new(Partition ? -Width / 4 : 0, 0, Height - 32) } : e).ToList();
        if (layout == null && Partition) entities.Add(entities.Single(e => e.ClassName == "light") with { Origin = new(Width / 4, 0, Height - 32) });
        if (Lighting != "warm")
            for (int i = 0; i < entities.Count; i++)
                if (entities[i].ClassName == "light")
                    entities[i] = entities[i] with
                    {
                        Properties = new Dictionary<string, string>(entities[i].Properties)
                        { ["_light"] = Lighting == "cool" ? "188 221 255 450" : "255 255 255 450" }
                    };
        var p = entities.Single(e => e.ClassName == "info_player_start").Origin;
        var spawn = new Brush(new(p.X - 18, p.Y - 18, 0), new(p.X + 18, p.Y + 18, 82), Steel);
        var crate = CrateSpace(entities);
        if (brushes.Any(b => b.Overlaps(spawn) || b.Overlaps(crate))) throw new InvalidDataException("Spawn or crate obstructed.");
        var map = new Map(brushes, entities);
        if (stage == batches.Count - 1) layout?.VerifyPassages(map);
        return map;
    }
}
