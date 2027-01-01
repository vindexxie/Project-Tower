using Tower.Mapping;

namespace Tower.Core;

// The host regenerates every coordinate from the verified scene before launch.
// Keep the original two-endpoint receipt for older rooms.
public sealed record WalkPlan(Point[] Stops, Point[] Samples, int[] Corners, bool Sky)
{
    public static WalkPlan? Create(Scene scene, Point from, Point to)
    {
        if (!scene.Objects.Any(p => p.Kind is "environment" or "terrain" or "waypoint")) return null;
        var stops = scene.Route(from, to);
        List<Point> samples = [scene.Surface(from)];
        List<int> corners = [0];
        for (int i = 1; i < stops.Length; i++)
        {
            var a = stops[i - 1]; var b = stops[i];
            int dx = b.X - a.X, dy = b.Y - a.Y;
            int steps = (Math.Abs(dx) + Math.Abs(dy) + 15) / 16;
            for (int j = 1; j <= steps; j++)
                samples.Add(scene.Surface(new(a.X + dx * j / steps, a.Y + dy * j / steps, a.Z)));
            corners.Add(samples.Count - 1);
        }
        return new(stops, samples.ToArray(), corners.ToArray(), scene.Objects.Any(p => p.Kind == "environment"));
    }
}
