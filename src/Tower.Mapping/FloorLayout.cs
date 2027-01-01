namespace Tower.Mapping;

// Rows run along +Y. Every occupied cell has a clear central cross.
// X walls own the corners, so orthogonal walls end flush without overlapping.
public sealed class FloorLayout
{
    public const int Pitch = 512;
    public string Code { get; }
    public IReadOnlyList<Point> Rooms { get; }
    public IReadOnlyList<(Point A, Point B)> Links { get; }
    public int Width { get; }
    public int Depth { get; }

    public FloorLayout(string code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 11)
            throw new ArgumentException("Use a floor plan up to three rows by three columns.");
        Code = code;
        var rows = code.Split('/');
        int columns = rows[0].Length;
        if (columns is < 1 or > 3 || rows.Length > 3 ||
            rows.Any(r => r.Length != columns || !r.Contains('X') || r.Any(c => c is not ('X' or '-'))) ||
            Enumerable.Range(0, columns).Any(x => rows.All(r => r[x] == '-')))
            throw new ArgumentException("Use equal rows of X for a room and - for a gap, like XX/X-. Omit empty rows and columns.");
        Width = columns * Pitch;
        Depth = rows.Length * Pitch;
        var rooms = new List<Point>();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < columns; x++)
                if (rows[y][x] == 'X')
                    rooms.Add(new(x * Pitch + (Pitch - Width) / 2, y * Pitch + (Pitch - Depth) / 2, 0));
        var links = (from a in rooms
                     from b in rooms
                     where b.X == a.X + Pitch && b.Y == a.Y || b.Y == a.Y + Pitch && b.X == a.X
                     select (A: a, B: b)).ToArray();
        var seen = new HashSet<Point> { rooms[0] };
        var queue = new Queue<Point>(seen);
        while (queue.TryDequeue(out var room))
            foreach (var link in links.Where(e => e.A == room || e.B == room))
            {
                var next = link.A == room ? link.B : link.A;
                if (seen.Add(next)) queue.Enqueue(next);
            }
        if (rooms.Count < 2 || seen.Count != rooms.Count)
            throw new ArgumentException("Connect at least two rooms along shared edges. Diagonal contact isn't a passage.");
        Rooms = rooms.AsReadOnly();
        Links = Array.AsReadOnly(links);
    }

    internal IReadOnlyList<Batch> Build(RoomPlan plan)
    {
        if (Width != plan.Width || Depth != plan.Depth || !plan.Partition || plan.Gallery || plan.Marker || plan.Pillars)
            throw new ArgumentException("Use the layout's own footprint. Pillars, stairs and test markers require a separate hall.");
        int h = plan.Height;
        string wall = plan.Metal ? RoomPlan.Steel : "CONCRETE/CONCRETEWALL001A";
        List<Brush> floors = [], perimeter = [], partitions = [], trim = [], roof = [];
        foreach (var p in Rooms)
        {
            int x = p.X, y = p.Y;
            floors.Add(new(new(x - 256, y - 256, -16), new(x + 256, y + 256, 0), "TILE/TILEFLOOR003A"));
            roof.Add(new(new(x - 256, y - 256, h), new(x + 256, y + 256, h + 16), "CONCRETE/CONCRETEFLOOR001A"));
            roof.Add(new(new(x - 64, y - 16, h - 4), new(x + 64, y + 16, h), RoomPlan.Steel, RoomPlan.Fluorescent));
            foreach (int sign in new[] { -1, 1 })
            {
                if (!Rooms.Contains(p with { X = x + sign * Pitch }))
                {
                    int edge = x + sign * 248;
                    perimeter.Add(new(new(edge - 8, y - 256, 0), new(edge + 8, y + 256, h), wall));
                }
                if (!Rooms.Contains(p with { Y = y + sign * Pitch }))
                {
                    int edge = y + sign * 248;
                    perimeter.Add(new(new(x - 240, edge - 8, 0), new(x + 240, edge + 8, h), wall));
                }
            }
        }
        foreach (var (a, b) in Links)
        {
            bool alongX = a.X != b.X;
            int x = (a.X + b.X) / 2, y = (a.Y + b.Y) / 2;
            Point Local(int normal, int across, int z) =>
                alongX ? new(x + normal, y + across, z) : new(x + across, y + normal, z);
            plan.Openings(alongX ? 256 : 240, (l, r, bottom, top) =>
                partitions.Add(new(Local(-16, l, bottom), Local(16, r, top), wall)));
            int half = plan.DoorWidth / 2, height = plan.DoorHeight;
            foreach (int face in new[] { -20, 20 })
            {
                void Frame(int l, int r, int bottom, int top) =>
                    trim.Add(new(Local(face - 4, l, bottom), Local(face + 4, r, top), RoomPlan.Steel));
                Frame(-half - 8, -half, 0, height);
                Frame(half, half + 8, 0, height);
                Frame(-half - 8, half + 8, height, height + 8);
            }
        }
        return [new("Floors and entities", floors), new("Perimeter", perimeter),
            new("Connecting walls", partitions), new("Steel frames", trim), new("Roofs and panels", roof)];
    }

    internal List<Entity> Entities(RoomPlan plan)
    {
        var demo = Room.Demo().Entities;
        var entry = Rooms[0];
        var end = Rooms[^1];
        var entities = new List<Entity>
        {
            demo.Single(e => e.ClassName == "info_player_start") with { Origin = new(entry.X - 144, entry.Y - 128, 8) },
            demo.Single(e => e.ClassName == "prop_physics") with { Origin = new(end.X + 112, end.Y + 112, 24) }
        };
        var light = demo.Single(e => e.ClassName == "light");
        entities.AddRange(Rooms.Select(p => light with { Origin = p with { Z = plan.Height - 32 } }));
        return entities;
    }

    // Check a continuous rectangular sweep along each straight leg, including
    // the two entry legs. This is a geometric clearance test, not Source physics.
    public void VerifyPassages(Map map)
    {
        var spawn = map.Entities.Single(e => e.ClassName == "info_player_start").Origin;
        var crate = RoomPlan.CrateSpace(map.Entities);
        void Sweep(Point a, Point b)
        {
            var path = new Brush(new(Math.Min(a.X, b.X) - 20, Math.Min(a.Y, b.Y) - 20, 0),
                new(Math.Max(a.X, b.X) + 20, Math.Max(a.Y, b.Y) + 20, 88), "CLEARANCE");
            if (crate.Overlaps(path) || map.Brushes.Any(path.Overlaps))
                throw new InvalidDataException($"Blocked passage between {a} and {b}.");
        }
        var corner = spawn with { X = Rooms[0].X };
        Sweep(spawn, corner);
        Sweep(corner, Rooms[0]);
        foreach (var (a, b) in Links) Sweep(a, b);
        foreach (var p in Rooms)
            if (!map.Brushes.Any(b => b.Max.Z == 0 && b.Min.X <= p.X - 256 && b.Max.X >= p.X + 256 &&
                b.Min.Y <= p.Y - 256 && b.Max.Y >= p.Y + 256))
                throw new InvalidDataException($"Missing floor at {p}.");
    }
}
