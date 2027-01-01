namespace Tower.Mapping;

// A spawn commits the draft to direct compilation. Older open studies get a
// disposable enclosure. Both paths require a supported route on the draft.
public sealed record TrialWorld(Map Map, Point Min, Point Max, Point Start, Point End)
{
    public static TrialWorld Create(Scene scene, Point start, Point end)
    {
        var source = scene.Project();
        if (source.Brushes.Count == 0 || !source.Entities.Any(e => e.ClassName is "light" or "light_environment"))
            throw new ArgumentException("A trial needs draft geometry and lighting.");
        if (scene.Objects.Any(p => p.Kind == "waypoint"))
        {
            var route = scene.Diagnose();
            if (!route.ReadyForBuild || route.SuggestedEnd != end || scene.Objects.Single(p => p.Kind == "spawn").At != start)
                throw new ArgumentException("Use the complete valid route from spawn through every waypoint. " + string.Join(" ", route.Issues));
            return new(source, route.Min!.Value, route.Max!.Value, start, end);
        }
        var path = scene.Sweep(start, end);
        if (!path.clear || !path.supported || Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) < 64)
            throw new ArgumentException("Choose a clear, level, supported path of at least 64 units.");
        var spawnVolume = new Brush(new(start.X - 16, start.Y - 16, start.Z), new(start.X + 16, start.Y + 16, start.Z + 80), "HULL");
        if (scene.Objects.Any(p => p.Size != null && spawnVolume.Overlaps(p.Volume()))) throw new ArgumentException("Insufficient player start clearance.");

        if (scene.Objects.Any(p => p.Kind == "spawn"))
        {
            var check = scene.Diagnose();
            if (!check.ReadyForBuild) throw new ArgumentException(string.Join(" ", check.Issues));
            if (scene.Objects.Single(p => p.Kind == "spawn").At != start)
                throw new ArgumentException("The route must begin at the authored spawn feet.");
            return new(source, check.Min!.Value, check.Max!.Value, start, end);
        }
        if (scene.Objects.Any(p => p.Kind is "prop" or "terrain" or "environment"))
            throw new ArgumentException("Place a spawn and seal the draft before testing props.");

        var all = scene.Objects;
        var min = new Point(all.Min(o => o.At.X) - 128, all.Min(o => o.At.Y) - 128, all.Min(o => o.At.Z) - 64);
        var max = new Point(all.Max(o => o.End.X) + 128, all.Max(o => o.End.Y) + 128, Math.Max(start.Z + 80, all.Max(o => o.End.Z)) + 128);
        if (max.X - min.X > 4096 || max.Y - min.Y > 4096 || max.Z - min.Z > 2048)
            throw new ArgumentException("Trial envelope exceeds 4096 × 4096 × 2048.");
        int x = min.X, y = min.Y, z = min.Z, a = max.X, b = max.Y, c = max.Z;
        const string wall = "CONCRETE/CONCRETEWALL001A";
        List<Brush> boxes = [
            new(new(x-16,y-16,z-16),new(a+16,b+16,z),wall),
            new(new(x-16,y-16,c),new(a+16,b+16,c+16),wall),
            new(new(x-16,y-16,z),new(x,b+16,c),wall),
            new(new(a,y-16,z),new(a+16,b+16,c),wall),
            new(new(x,y-16,z),new(a,y,c),wall),
            new(new(x,b,z),new(a,b+16,c),wall),
            ..source.Brushes
        ];
        string yaw = end.X > start.X ? "0" : end.X < start.X ? "180" : end.Y > start.Y ? "90" : "270";
        var spawn = new Entity("info_player_start", start with { Z = start.Z + 8 },
            new Dictionary<string, string> { ["angles"] = "0 " + yaw + " 0" })
        { Key = new(100, "Test spawn") };
        return new(new(boxes, [spawn, .. source.Entities]), min, max, start, end);
    }
}
