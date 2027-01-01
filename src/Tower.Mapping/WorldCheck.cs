namespace Tower.Mapping;

public sealed record WorldCheck(string[] Issues, Point? Min, Point? Max, Point[] LeakTrail, Point? SuggestedEnd = null)
{
    public bool ReadyForBuild => Issues.Length == 0 && Min != null && Max != null;
}

public sealed partial record Scene
{
    // Draft diagnostics remain available while the design is incomplete.
    // Only structural brushes seal the world or provide permanent footing.
    public WorldCheck Diagnose()
    {
        var map = Project();
        List<string> issues = [];
        var starts = Objects.Where(p => p.Kind == "spawn").ToArray();
        if (starts.Length != 1) issues.Add($"Place exactly one spawn. Found {starts.Length}.");
        if (!Objects.Any(p => p.Kind is "light" or "environment")) issues.Add("Add a point light or environment.");
        bool sky = map.Brushes.Any(b => b.Faces.Any(f => f.Material == "TOOLS/TOOLSSKYBOX"));
        if (sky != (map.Sun != null)) issues.Add("Pair an environment with visible sky brush faces.");
        CheckGround(issues);
        var solid = Objects.Where(p => p.Size != null).ToArray();
        foreach (var p in Objects.Where(p => p.Kind is "prop" or "spawn"))
        {
            var at = p.At;
            var volume = p.Kind == "prop" ? p.Volume() :
                new Brush(new(at.X - 16, at.Y - 16, at.Z), new(at.X + 16, at.Y + 16, at.Z + 80), "HULL");
            if (!Supported(volume) || Objects.Any(t => t.Ground != null && t.End.Z == at.Z && Cells(t, volume).Any(c => c.High > 0))) issues.Add($"#{p.Id} needs a full floor at Z {at.Z}.");
            var hits = solid.Where(b => b != p && volume.Overlaps(b.Volume())).Select(b => b.Id).ToArray();
            if (hits.Length > 0) issues.Add($"#{p.Id} clearance blocked by #{string.Join(", #", hits.Take(8))}.");
        }
        WorldCheck Stop(string issue, Point[]? trail = null) => new([.. issues.Take(15), issue], null, null, trail ?? []);
        var walls = map.Brushes.Where(b => b.Terrain == null).ToArray();
        if (walls.Length == 0) return Stop("Add structural brushes.");
        if (starts.Length != 1) return new(issues.Take(16).ToArray(), null, null, []);
        // Coordinate compression preserves even a single-unit slit. Each open cell
        // is homogeneous and only positive-area face contacts connect two cells.
        int[] Axis(Func<Point, int> get)
        {
            var edges = walls.SelectMany(b => new[] { get(b.Min), get(b.Max) }).Distinct().Order().ToArray();
            return [edges[0] - 1, .. edges, edges[^1] + 1];
        }
        var xs = Axis(p => p.X); var ys = Axis(p => p.Y); var zs = Axis(p => p.Z);
        int nx = xs.Length - 1, ny = ys.Length - 1, nz = zs.Length - 1, layer = nx * ny;
        if (layer * nz > 750000) return Stop("Seal check too complex. Reduce distinct brush planes.");
        // 0 unseen, -1 world, positive parent index + 1.
        int[] parent = new int[layer * nz];
        static int Bin(int[] axis, int v)
        {
            int i = Array.BinarySearch(axis, v);
            return Math.Clamp(i >= 0 ? i : ~i - 1, 0, axis.Length - 2);
        }
        int Cell(Point p) => Bin(xs, p.X) + nx * Bin(ys, p.Y) + layer * Bin(zs, p.Z);
        for (int wall = 0; wall < walls.Length; wall++)
        {
            var b = walls[wall];
            int x = Bin(xs, b.Min.X), end = Bin(xs, b.Max.X), back = Bin(ys, b.Max.Y), top = Bin(zs, b.Max.Z);
            for (int z = Bin(zs, b.Min.Z); z < top; z++)
                for (int y = Bin(ys, b.Min.Y); y < back; y++)
                    Array.Fill(parent, -1 - wall, x + y * nx + z * layer, end - x);
        }
        var origin = starts[0].Feature().Origin;
        int root = Cell(origin);
        if (parent[root] < 0) return Stop("Spawn origin inside a brush.");
        Queue<int> queue = new();
        queue.Enqueue(root); parent[root] = root + 1;
        int x0 = nx, y0 = ny, z0 = nz, x1 = 0, y1 = 0, z1 = 0;
        // VBSP excludes sky faces from world_mins/world_maxs. Measure the
        // exposed non-sky portions separately from the playable air volume.
        int left = nx, front = ny, bottom = nz, right = 0, backEdge = 0, topEdge = 0;
        while (queue.TryDequeue(out int i))
        {
            int x = i % nx, y = i % layer / nx, z = i / layer;
            if (x == 0 || x == nx - 1 || y == 0 || y == ny - 1 || z == 0 || z == nz - 1)
            {
                // Last cells of the escape route, including the first exterior cell.
                List<Point> trail = [];
                static int Middle(int[] edges, int index) => edges[index] + (edges[index + 1] - edges[index]) / 2;
                for (int k = i; trail.Count < 12; k = parent[k] - 1)
                {
                    trail.Add(new(Middle(xs, k % nx), Middle(ys, k % layer / nx), Middle(zs, k / layer)));
                    if (k == root) break;
                }
                trail.Reverse();
                return Stop($"Air from spawn #{starts[0].Id} reaches outside near {trail[^1]}. Seal with world brushes.", trail.ToArray());
            }
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z);
            x1 = Math.Max(x1, x + 1); y1 = Math.Max(y1, y + 1); z1 = Math.Max(z1, z + 1);
            void Visit(int j)
            {
                if (parent[j] == 0) { parent[j] = i + 1; queue.Enqueue(j); }
                else if (sky && parent[j] < 0)
                {
                    int face = j == i - 1 ? 1 : j == i + 1 ? 0 : j == i - nx ? 3 : j == i + nx ? 2 : j == i - layer ? 5 : 4;
                    if (walls[-parent[j] - 1].Faces[face].Material == "TOOLS/TOOLSSKYBOX") return;
                    left = Math.Min(left, face == 0 ? x + 1 : x);
                    front = Math.Min(front, face == 2 ? y + 1 : y);
                    bottom = Math.Min(bottom, face == 4 ? z + 1 : z);
                    right = Math.Max(right, face == 1 ? x : x + 1);
                    backEdge = Math.Max(backEdge, face == 3 ? y : y + 1);
                    topEdge = Math.Max(topEdge, face == 5 ? z : z + 1);
                }
            }
            Visit(i - 1); Visit(i + 1); Visit(i - nx); Visit(i + nx); Visit(i - layer); Visit(i + layer);
        }
        foreach (var e in map.Entities)
            if (parent[Cell(e.Origin)] <= 0) issues.Add($"#{(e.Key!.Number - 1000) / 10} is outside the spawn airspace at {e.Origin}. Check enclosure or connection.");
        if (xs[x1] - xs[x0] > 4096 || ys[y1] - ys[y0] > 4096 || zs[z1] - zs[z0] > 2048)
            issues.Add("Interior exceeds build limit of 4096 × 4096 × 2048.");
        if (sky)
        {
            if (left >= right || front >= backEdge) return Stop("Provide a visible solid floor beneath the sky.");
            (x0, y0, z0, x1, y1, z1) = (left, front, bottom, right, backEdge, topEdge);
        }
        var stops = Objects.Where(o => o.Kind == "waypoint").ToArray();
        Point? suggested = null;
        if (stops.Length > 0)
        {
            var prev = starts[0];
            int distance = 0;
            foreach (var stop in stops)
            {
                var a = prev.At; var b = stop.At;
                int length = Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
                distance += length;
                string part = $"Route #{prev.Id} → #{stop.Id}";
                if (a.Z != b.Z || a.X != b.X && a.Y != b.Y || length == 0)
                    issues.Add($"{part} needs a cardinal leg at base grade. Insert a bend or move the point.");
                else
                {
                    var check = Sweep(a, b);
                    if (!check.clear) issues.Add($"{part} blocked or steep at #{string.Join(", #", check.blockers.Take(8))}.");
                    if (!check.supported) issues.Add($"{part} lacks continuous floor support.");
                }
                prev = stop;
            }
            if (distance is < 64 or > 8192) issues.Add("Use 64–8192 total route units.");
            suggested = prev.At;
        }
        else if (issues.Count == 0) suggested = SuggestRoute(starts[0]);
        if (issues.Count == 0 && suggested == null) issues.Add("No clear, supported 64-unit route from spawn. Check blockers in all four directions.");
        return new(issues.Take(16).ToArray(), new(xs[x0], ys[y0], zs[z0]), new(xs[x1], ys[y1], zs[z1]), [], suggested);
    }

    // Straight sweeps are monotone. Prefer the player's view, then try the
    // remaining cardinal directions. Leave an extra 8 units before contact.
    private Point? SuggestRoute(Piece spawn)
    {
        var start = spawn.At;
        foreach (var direction in new[] { "east", "north", "west", "south" }.OrderByDescending(d => d == spawn.Finish))
        {
            var (dx, dy) = direction switch { "east" => (1, 0), "north" => (0, 1), "west" => (-1, 0), _ => (0, -1) };
            Point At(int n) => new(start.X + dx * n, start.Y + dy * n, start.Z);
            int low = 0, high = 4097;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                var goal = At(mid);
                if (Math.Abs(goal.X) <= 8192 && Math.Abs(goal.Y) <= 8192 && Sweep(start, goal) is { clear: true, supported: true }) low = mid;
                else high = mid;
            }
            if (low >= 64) return At(Math.Max(64, low - 8));
        }
        return null;
    }
}
