namespace Tower.Mapping;

public sealed record WalkLink(string From, string To, int Width, IReadOnlyList<Leg> Legs)
{
    public int Length => Legs.Sum(l => Math.Abs(l.B.X - l.A.X) + Math.Abs(l.B.Y - l.A.Y));
    internal WalkLink Reverse() => new(To, From, Width, Array.AsReadOnly(
        Legs.Reverse().Select(l => new Leg(l.B, l.A)).ToArray()));
}

public sealed record WalkRoute(IReadOnlyList<WalkLink> Links)
{
    public int Length => Links.Sum(l => l.Length);
    public int Narrowest => Links.Min(l => l.Width);
    public string Summary => string.Join(" → ", Links.Select(l => l.From).Append(Links[^1].To)) +
        $" · {Length} units · narrowest passage {Narrowest}";
}

public sealed record RouteCheck(int Rooms, int Passages, int SupportedSweeps, int BlockedTallControls);

// Axis-aligned centerlines through the validated openings. Costs are walked
// distance on this network, including offset bends, independent of room order.
public sealed class WalkNetwork
{
    private readonly string[] names;
    public IReadOnlyList<WalkLink> Links { get; }
    public IReadOnlyList<Leg> FromSpawn { get; }
    internal WalkNetwork(IReadOnlyList<PlacedSpace> rooms, List<WalkLink> links, Point start)
    {
        names = rooms.Select(r => r.Spec.Name).ToArray();
        Links = links.AsReadOnly();
        Point bend = new(rooms[0].X, start.Y, 0);
        FromSpawn = Array.AsReadOnly<Leg>([new(start, bend), new(bend, rooms[0].Center)]);
    }

    public WalkRoute Find(string from, string to)
    {
        if (from == to || !names.Contains(from) || !names.Contains(to))
            throw new ArgumentException("Choose two different named spaces in this plan.");
        var previous = new Dictionary<string, WalkLink>();
        var cost = names.ToDictionary(n => n, _ => int.MaxValue);
        var pending = new PriorityQueue<string, (int, int)>();
        cost[from] = 0;
        pending.Enqueue(from, (0, 0));
        while (pending.TryDequeue(out var here, out var priority))
        {
            if (priority.Item1 != cost[here]) continue;
            if (here == to) break;
            foreach (var link in Links.Where(l => l.From == here || l.To == here))
            {
                var edge = link.From == here ? link : link.Reverse();
                int candidate = cost[here] + edge.Length;
                if (candidate >= cost[edge.To]) continue;
                previous[edge.To] = edge;
                cost[edge.To] = candidate;
                pending.Enqueue(edge.To, (candidate, Array.IndexOf(names, edge.To)));
            }
        }
        if (!previous.ContainsKey(to)) throw new InvalidDataException($"No route from {from} to {to}.");
        var path = new List<WalkLink>();
        for (string node = to; node != from; node = previous[node].From) path.Add(previous[node]);
        path.Reverse();
        return new(path.AsReadOnly());
    }

    // Only verified, non-overlapping BSP world boxes are supplied here.
    // The plan separately reserves the crate and excludes displacement terrain.
    internal RouteCheck Check(IReadOnlyList<Brush> boxes)
    {
        foreach (string name in names.Skip(1)) Find(names[0], name);
        int clear = 0, blocked = 0;
        foreach (var (a, b) in FromSpawn.Concat(Links.SelectMany(l => l.Legs)))
        {
            if (a == b) continue;
            int left = Math.Min(a.X, b.X) - 16, right = Math.Max(a.X, b.X) + 16;
            int bottom = Math.Min(a.Y, b.Y) - 16, top = Math.Max(a.Y, b.Y) + 16;
            var sweep = new Brush(new(left, bottom, 0), new(right, top, 72), "STANDING");
            if (boxes.Any(sweep.Overlaps)) throw new InvalidDataException($"Blocked standing route from {a} to {b}.");
            int support = boxes.Where(s => s.Max.Z == 0).Sum(s =>
                Math.Max(0, Math.Min(right, s.Max.X) - Math.Max(left, s.Min.X)) *
                Math.Max(0, Math.Min(top, s.Max.Y) - Math.Max(bottom, s.Min.Y)));
            if (support != (right - left) * (top - bottom))
                throw new InvalidDataException($"Incomplete floor support from {a} to {b}.");
            clear++;
        }
        foreach (var link in Links)
        {
            // A deliberately over-height hull should meet the lintel.
            var (a, b) = link.Legs[1];
            var tall = new Brush(new(Math.Min(a.X, b.X) - 16, Math.Min(a.Y, b.Y) - 16, 0),
                new(Math.Max(a.X, b.X) + 16, Math.Max(a.Y, b.Y) + 16, 136), "CONTROL");
            if (!boxes.Any(box => box.Min.Z == 128 && tall.Overlaps(box)))
                throw new InvalidDataException($"No overhead obstruction between {link.From} and {link.To}.");
            blocked++;
        }
        return new(names.Length, Links.Count, clear, blocked);
    }
}
