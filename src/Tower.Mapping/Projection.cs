namespace Tower.Mapping;

// Compile named spaces to keyed primitives. Each wall owns its half of a
// passage. The wall cutter also supports several disjoint openings per side.
public sealed class Projection
{
    private sealed record Cut(int Center, int Width, PlacedSpace Child, PlacedSpace Peer, bool Extra);
    private readonly Dictionary<(int, Side), List<Cut>> cuts = [];
    private readonly List<Leg> paths = [];
    private readonly List<Entity> entities = [];
    public IReadOnlyList<Leg> Paths => paths.AsReadOnly();
    public WalkNetwork Routes { get; }
    public IReadOnlyList<Batch> Batches { get; }

    internal Projection(IReadOnlyList<PlacedSpace> rooms, IReadOnlyList<Passage> passages, SunDirection sun)
    {
        var pairs = new HashSet<(int, int)>();
        var links = new List<WalkLink>();
        foreach (var child in rooms.Skip(1))
        {
            var link = child.Spec.To!;
            var parent = rooms.Single(r => r.Spec.Name == link.Parent);
            Join(parent, child, link.Side, link.Width, false);
        }
        foreach (var link in passages)
        {
            var a = rooms.Single(r => r.Slot == link.A);
            var b = rooms.Single(r => r.Slot == link.B);
            Side side = a.Right == b.Left ? Side.East : a.Left == b.Right ? Side.West :
                a.Top == b.Bottom ? Side.North : a.Bottom == b.Top ? Side.South :
                throw new ArgumentException($"{a.Spec.Name} and {b.Spec.Name} must share a wall. Close the extra passage before moving them apart.");
            Join(a, b, side, link.Width, true);
        }
        void Join(PlacedSpace parent, PlacedSpace child, Side direction, int width, bool extra)
        {
            if (!pairs.Add((Math.Min(parent.Slot, child.Slot), Math.Max(parent.Slot, child.Slot))))
                throw new ArgumentException($"{parent.Spec.Name} and {child.Spec.Name} already have a passage.");
            bool horizontal = direction is Side.East or Side.West;
            int lo = horizontal ? Math.Max(parent.Bottom, child.Bottom) : Math.Max(parent.Left, child.Left);
            int hi = horizontal ? Math.Min(parent.Top, child.Top) : Math.Min(parent.Right, child.Right);
            if (hi - lo < width + 96)
                throw new ArgumentException($"Insufficient shared wall for {child.Spec.Name}. Reduce the offset or passage width.");
            int center = (lo + hi) / 2;
            void Add(PlacedSpace room, PlacedSpace peer, Side side)
            {
                if (!cuts.TryGetValue((room.Slot, side), out var list)) cuts[(room.Slot, side)] = list = [];
                list.Add(new Cut(center, width, child, peer, extra));
            }
            Add(parent, child, direction);
            Add(child, parent, Blueprint.Opposite(direction));
            Point Bend(PlacedSpace room) => horizontal ? new(room.X, center, 0) : new(center, room.Y, 0);
            Leg[] legs = [new(parent.Center, Bend(parent)), new(Bend(parent), Bend(child)), new(Bend(child), child.Center)];
            paths.AddRange(legs);
            links.Add(new(parent.Spec.Name, child.Spec.Name, width, Array.AsReadOnly(legs)));
        }

        var demo = Room.Demo().Entities;
        entities.Add(demo.Single(e => e.ClassName == "info_player_start") with { Key = rooms[0].Key(1500, "spawn") });
        entities.Add(demo.Single(e => e.ClassName == "prop_physics") with { Origin = new(112, 112, 24), Key = rooms[0].Key(1501, "crate") });
        var lamp = demo.Single(e => e.ClassName == "light");
        List<Brush> floors = [], perimeter = [], connections = [], roof = [];
        foreach (var room in rooms)
        {
            int h = room.Spec.Height;
            Floor(floors, room);
            roof.Add(new(new(room.Left, room.Bottom, h), new(room.Right, room.Top, h + 16),
                room.Spec.Sky ? "TOOLS/TOOLSSKYBOX" : "CONCRETE/CONCRETEFLOOR001A")
            { Key = room.Key(10, "roof") });
            if (!room.Spec.Sky)
                roof.Add(new(new(room.X - 64, room.Y - 16, h - 4), new(room.X + 64, room.Y + 16, h), RoomPlan.Steel, RoomPlan.Fluorescent)
                { Key = room.Key(20, "panel") });
            foreach (var side in Enum.GetValues<Side>())
            {
                var openings = cuts.GetValueOrDefault((room.Slot, side)) ?? [];
                var batch = openings.Count == 0 ? perimeter : connections;
                batch.AddRange(Wall(room, side, openings));
            }
            string color = room.Spec.Light switch
            {
                "cool" => "188 221 255 450",
                "neutral" => "255 255 255 450",
                _ => "255 239 210 450"
            };
            entities.Add(lamp with
            {
                Key = room.Key(1502, "light"),
                Origin = new(room.X, room.Y, h - 32),
                Properties = new Dictionary<string, string>(lamp.Properties) { ["_light"] = color }
            });
        }
        if (rooms.FirstOrDefault(r => r.Spec.Sky) is { } sky)
            entities.Add(new("light_environment", new(sky.X + 48, sky.Y, sky.Spec.Height - 64),
                new Dictionary<string, string>
                {
                    ["angles"] = FormattableString.Invariant($"0 {sun.Azimuth} 0"),
                    ["pitch"] = FormattableString.Invariant($"-{sun.Elevation}"),
                    ["_light"] = "255 244 218 400",
                    ["_ambient"] = "160 198 255 120",
                    ["_lightHDR"] = "-1 -1 -1 1",
                    ["_ambientHDR"] = "-1 -1 -1 1",
                    ["_lightscaleHDR"] = "1",
                    ["_AmbientScaleHDR"] = "1",
                    ["SunSpreadAngle"] = "3"
                })
            { Key = new ObjectKey(100, "world/sun") });
        List<Batch> batches = [new("Floors and entities", floors), new("Exterior walls", perimeter)];
        if (connections.Count != 0) batches.Add(new("Passages", connections));
        batches.Add(new("Roofs and panels", roof));
        Batches = batches.AsReadOnly();
        var start = entities.Single(e => e.ClassName == "info_player_start").Origin with { Z = 0 };
        Routes = new(rooms, links, start);
        Validate(At(batches.Count - 1));
    }

    private static void Floor(List<Brush> floors, PlacedSpace room)
    {
        const string tile = "TILE/TILEFLOOR003A";
        if (room.Spec.Relief == 0)
        {
            floors.Add(new(new(room.Left, room.Bottom, -16), new(room.Right, room.Top, 0), tile)
            { Key = room.Key(0, "floor") });
            return;
        }
        int x = room.Left + 32, y = room.Top - 32;
        int size = Math.Min(room.Spec.Width, room.Spec.Depth) / 2 - 96;
        floors.Add(new(new(room.Left, room.Bottom, -32), new(room.Right, room.Top, -16), tile)
        { Key = room.Key(0, "floor") });
        void Strip(int slot, string name, int left, int bottom, int right, int top) =>
            floors.Add(new(new(left, bottom, -16), new(right, top, 0), tile) { Key = room.Key(slot, name) });
        Strip(30, "south-strip", room.Left, room.Bottom, room.Right, y - size);
        Strip(40, "north-strip", room.Left, y, room.Right, room.Top);
        Strip(50, "west-strip", room.Left, y - size, x, y);
        Strip(60, "east-strip", x + size, y - size, room.Right, y);
        int across = room.Spec.Tiled ? 2 : 1;
        int span = size / across;
        for (int row = 0; row < across; row++)
            for (int col = 0; col < across; col++)
            {
                int left = x + col * span, bottom = y - size + row * span;
                floors.Add(new(new(left, bottom, -16), new(left + span, bottom + span, 0), TerrainPatch.Material)
                {
                    Key = room.Key(70 + 7 * (row * across + col), across == 1 ? "terrain" : $"terrain/{col}-{row}"),
                    Terrain = new(room.Spec.Relief, across, col, row)
                });
            }
    }

    private static IEnumerable<Brush> Wall(PlacedSpace room, Side side, List<Cut> openings)
    {
        bool vertical = side is Side.East or Side.West;
        int edge = side switch
        {
            Side.East => room.Right - 16,
            Side.West => room.Left,
            Side.North => room.Top - 16,
            _ => room.Bottom
        };
        int cursor = vertical ? room.Bottom : room.Left + 16;
        int end = vertical ? room.Top : room.Right - 16;
        int number = 100 + (int)side * 320;
        string role = side.ToString().ToLowerInvariant();
        Brush Piece(int from, int to, int z, ObjectKey key)
        {
            var min = vertical ? new Point(edge, from, z) : new Point(from, edge, z);
            var max = vertical ? new Point(edge + 16, to, room.Spec.Height) : new Point(to, edge + 16, room.Spec.Height);
            return new(min, max, room.Spec.Walls == "metal" ? RoomPlan.Steel : "CONCRETE/CONCRETEWALL001A") { Key = key };
        }
        foreach (var cut in openings.OrderBy(c => c.Center))
        {
            int start = cut.Center - cut.Width / 2;
            if (start - cursor < 16) throw new ArgumentException($"Openings too close in {room.Spec.Name}.");
            // Preserve legacy ranges. Extended cuts reserve 16 IDs per ordered pair
            // (two brushes with six faces each), outside every space's base range.
            ObjectKey Key(int offset, string part)
            {
                if (!cut.Extra && cut.Child.Slot <= 16)
                    return room.Key(number + 16 * cut.Child.Slot + offset, $"{role}/{cut.Child.Spec.Name}/{part}");
                int pair = (room.Slot - 1) * Blueprint.MaxId + cut.Peer.Slot - 1;
                int first = cut.Extra ? 2_000_000 : 7_000_000;
                string path = cut.Extra ? "link/" + cut.Peer.Spec.Name : cut.Child.Spec.Name;
                return new(first + pair * 16 + offset, $"{room.Spec.Name}/{role}/{path}/{part}");
            }
            yield return Piece(cursor, start, 0, Key(0, "pier"));
            yield return Piece(start, start + cut.Width, 128, Key(7, "lintel"));
            cursor = start + cut.Width;
        }
        yield return Piece(cursor, end, 0, room.Key(number, role + "/wall"));
    }

    public Map At(int stage)
    {
        if (stage < 0 || stage >= Batches.Count) throw new ArgumentOutOfRangeException(nameof(stage));
        return new(Batches.Take(stage + 1).SelectMany(b => b.Brushes).ToArray(), entities.AsReadOnly());
    }

    private void Validate(Map map)
    {
        var solids = map.Brushes;
        var crate = RoomPlan.CrateSpace(entities);
        for (int i = 0; i < solids.Count; i++)
            if (solids[i].Overlaps(crate) || solids.Skip(i + 1).Any(solids[i].Overlaps))
                throw new ArgumentException("The proposed geometry overlaps another solid or the crate.");
        var legs = paths.Concat(Routes.FromSpawn);
        foreach (var (a, b) in legs)
        {
            var corridor = new Brush(new(Math.Min(a.X, b.X) - 20, Math.Min(a.Y, b.Y) - 20, 0),
                new(Math.Max(a.X, b.X) + 20, Math.Max(a.Y, b.Y) + 20, 88), "CLEARANCE");
            if (corridor.Overlaps(crate) || solids.Any(corridor.Overlaps) ||
                solids.Any(b => b.Terrain != null && corridor.Overlaps(new Brush(b.Min, b.Max with { Z = b.Terrain.Rise }, "TERRAIN"))))
                throw new ArgumentException($"Obstructed route at {a} to {b}. Try a different offset.");
        }
    }
}
