using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Core;

public sealed record GameCheck(string[] Issues, int VerifiedProps, double[] RouteBrightness, int Visited = 0, int SkySamples = 0, double? Peak = null)
{
    public bool Passed => Issues.Length == 0;
    // Do not expose arbitrary report strings, model paths or console output.
    public static GameCheck Read(Scene scene, Point start, string id, JsonElement server, JsonElement client, WalkPlan? walk = null)
    {
        if (server.GetProperty("map").GetString() != id || client.GetProperty("map").GetString() != id)
            throw new InvalidDataException("Wrong trial map.");
        static double[] Vector(JsonElement array)
        {
            if (array.GetArrayLength() != 3) throw new InvalidDataException("Invalid game vector.");
            var v = array.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            if (v.Any(n => !double.IsFinite(n) || Math.Abs(n) > 32768)) throw new InvalidDataException("Invalid game value.");
            return v;
        }
        static double Distance(double[] v, Point p) => Math.Sqrt(Math.Pow(v[0] - p.X, 2) + Math.Pow(v[1] - p.Y, 2) + Math.Pow(v[2] - p.Z, 2));
        List<string> issues = [];
        bool Flag(string k) => server.GetProperty(k).GetBoolean();
        if (!Flag("alive") || !Flag("grounded") || Distance(Vector(server.GetProperty("spawn")), start) > 8 ||
            server.GetProperty("distance").GetDouble() is < 0 or > 8) issues.Add("Check spawn clearance and footing.");
        if (!Vector(server.GetProperty("mins")).SequenceEqual([-16d, -16, 0]) || !Vector(server.GetProperty("maxs")).SequenceEqual([16d, 16, 72]))
            issues.Add("Unexpected player hull.");
        if (!Flag("forward")) issues.Add("Forward hull blocked.");
        if (!Flag("reverse")) issues.Add("Reverse hull blocked.");
        int visited = 0, sky = 0;
        double? peak = null;
        if (server.GetProperty("supported").GetInt32() != (walk?.Samples.Length ?? 9)) issues.Add("Incomplete floor support along route.");
        if (walk != null)
        {
            var heights = server.GetProperty("heights").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            visited = server.GetProperty("visited").GetInt32();
            sky = server.GetProperty("sky").GetInt32();
            peak = server.GetProperty("peak").GetDouble();
            if (heights.Length != walk.Samples.Length || visited < 0 || visited > heights.Length || sky < 0 || sky > heights.Length ||
                !double.IsFinite(peak.Value) || Math.Abs(peak.Value) > 16384 || heights.Any(h => !double.IsFinite(h) || Math.Abs(h) > 16384))
                throw new InvalidDataException("Invalid walk samples.");
            if (walk.Sky && sky == 0) issues.Add("No overhead sky along the sampled walk.");
            if (server.TryGetProperty("bad", out var failed) && failed.GetInt32() is int station && station >= 1 && station <= heights.Length)
                issues.Add($"Check clearance and support near {walk.Samples[station - 1]}.");
            for (int i = 0; i < heights.Length; i++)
            {
                var sample = walk.Samples[i];
                if (Math.Abs(heights[i] - sample.Z) > 16 || i > 0 && Math.Abs(heights[i] - heights[i - 1]) > 18)
                {
                    issues.Add($"Unexpected floor transition near {sample}.");
                    break;
                }
            }
            if (!client.GetProperty("complete").GetBoolean() || visited != heights.Length ||
                Distance(Vector(server.GetProperty("finish")), walk.Samples[^1]) > 24)
                issues.Add($"Walk incomplete near {walk.Samples[Math.Min(visited, heights.Length - 1)]}.");
        }
        var light = client.GetProperty("light");
        if (light.GetArrayLength() != 5) throw new InvalidDataException("Expected five light samples.");
        var brightness = light.EnumerateArray().Select(s => Vector(s).Sum()).ToArray();
        for (int i = 0; i < 5; i++) if (brightness[i] <= 0) issues.Add($"Dark light sample at {i * 25}% of route.");
        var expected = scene.Objects.Where(o => o.Kind == "prop").ToArray();
        int matched = 0;
        if (expected.Length > 0)
        {
            var projected = scene.Project().Entities.Where(e => e.ClassName == "prop_physics").ToDictionary(e => e.Key!.Path);
            var found = server.GetProperty("props");
            var remaining = found.ValueKind == JsonValueKind.Object && !found.EnumerateObject().Any()
                ? new List<JsonElement>() : found.EnumerateArray().ToList();
            foreach (var p in expected)
            {
                var entity = projected[p.Label];
                int i = remaining.FindIndex(r => r.GetProperty("model").GetString() == entity.Properties["model"] &&
                    r.GetProperty("physics").GetBoolean() && Distance(Vector(r.GetProperty("at")), entity.Origin) <= 8);
                if (i < 0) issues.Add($"Prop #{p.Id} missing, displaced or without physics.");
                else { remaining.RemoveAt(i); matched++; }
            }
            if (remaining.Count > 0) issues.Add("Unexpected or misplaced physics props.");
        }
        return new(issues.Take(16).ToArray(), matched, brightness, visited, sky, peak);
    }
}

// A link is a local host observation, never a grant. Recompute the receipt,
// read only the linked map's two reports and bind evidence to the tested bytes.
public sealed record TrialFeedback(int Revision, bool Standalone, bool SameScene, Point From, Point To,
    FloorLighting LdrFloor, FloorLighting HdrFloor, GameCheck? Game, Point[]? Route = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string? LocalBuild { get; private init; }
    private static (string Path, string Hash, TrialFeedback Value) Observe(string build, string? map, MapSession? owner = null, Snapshot? current = null)
    {
        var spec = TrialBuild.Verify(build, false, out var receipt);
        var session = new MapSession(spec.Session);
        if (owner != null && (owner.Id != spec.Session || spec.Revision > current!.Revision))
            throw new InvalidDataException("Unrelated trial.");
        var scene = session.Read(spec.Revision).Scene;
        var root = TrialBuild.Folder(build);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        JsonElement Load(string file)
        {
            string path = Path.Combine(root, file);
            if (new FileInfo(path).Length > 131072) throw new InvalidDataException("Oversized observation.");
            var bytes = File.ReadAllBytes(path);
            digest.AppendData(SHA256.HashData(bytes));
            return JsonSerializer.Deserialize<JsonElement>(bytes);
        }
        digest.AppendData(SHA256.HashData(receipt));
        var inspection = JsonSerializer.Deserialize<JsonElement>(receipt).GetProperty("inspection");
        GameCheck? game = null;
        if (map != null)
        {
            if (!Regex.IsMatch(map, @"\Agm_tower_[a-f0-9]{12}\z")) throw new ArgumentException("Invalid test map ID.");
            game = GameCheck.Read(scene, spec.Start, map, Load(map + "_server.json"), Load(map + "_client.json"), spec.Walk);
        }
        var path = Path.Combine(MapSession.Root, session.Id, $"trial-{spec.Revision:D6}-{build}-{map ?? "build"}.link");
        return (path, Convert.ToHexString(digest.GetHashAndReset()), new(spec.Revision, spec.Standalone,
            current == null || scene.Objects.SequenceEqual(current.Scene.Objects), spec.Start, spec.End,
            inspection.GetProperty("LdrFloor").Deserialize<FloorLighting>()!,
            inspection.GetProperty("HdrFloor").Deserialize<FloorLighting>()!, game, spec.Walk?.Stops) { LocalBuild = build });
    }

    public static TrialFeedback Record(string build, string? map = null)
    {
        var observation = Observe(build, map);
        using var file = new FileStream(observation.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(System.Text.Encoding.ASCII.GetBytes(observation.Hash));
        return observation.Value;
    }

    public static object? PastFailure(MapSession session, Snapshot current)
    {
        try
        {
            var file = Directory.EnumerateFiles(Path.Combine(MapSession.Root, session.Id), "failure-*.link")
                .OrderDescending(StringComparer.Ordinal).FirstOrDefault();
            if (file == null || new FileInfo(file).Length != 64) return null;
            var m = Regex.Match(Path.GetFileName(file), @"\Afailure-([0-9]{6})-[0-9]{8}-[0-9]{6}-[a-f0-9]{8}-(vbsp|vvis|vrad|bsp)-(leak|geometry|light|material|portals|compiler|inspection)\.link\z");
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int revision) || revision > current.Revision) return null;
            var source = session.Read(revision);
            if (source.Hash != File.ReadAllText(file)) return null;
            return new
            {
                revision,
                stage = m.Groups[2].Value,
                category = m.Groups[3].Value,
                sameScene = source.Scene.Objects.SequenceEqual(current.Scene.Objects),
                historical = true
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException) { return null; }
    }

    public static TrialFeedback? Latest(MapSession session, Snapshot current, int? gameBefore = null)
    {
        try
        {
            var file = Directory.EnumerateFiles(Path.Combine(MapSession.Root, session.Id), gameBefore == null ? "trial-*.link" : "trial-*-gm_tower_*.link")
                .Where(f => Path.GetFileName(f).Length > 12 && string.CompareOrdinal(Path.GetFileName(f), $"trial-{gameBefore ?? current.Revision + 1:D6}") < 0)
                .OrderByDescending(f => Path.GetFileName(f)[..12], StringComparer.Ordinal)
                .ThenByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (file == null || new FileInfo(file).Length != 64) return null;
            var match = Regex.Match(Path.GetFileName(file), @"\Atrial-[0-9]{6}-([0-9]{8}-[0-9]{6}-[0-9a-f]{8})-(build|gm_tower_[0-9a-f]{12})\.link\z");
            if (!match.Success) return null;
            string kind = match.Groups[2].Value;
            var observation = Observe(match.Groups[1].Value, kind == "build" ? null : kind, session, current);
            return file == observation.Path && File.ReadAllText(file) == observation.Hash ? observation.Value : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            KeyNotFoundException or JsonException or InvalidOperationException or FormatException)
        { return null; }
    }
}
