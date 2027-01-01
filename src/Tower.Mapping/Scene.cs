using System.Text.Json.Serialization;
namespace Tower.Mapping;

// Identity is local to a scene. Geometry is in world units, with minimum corners
// for boxes and a point origin for lights. Labels carry intent, never authority.
public sealed record Piece(int Id, string Label, Point At, Point? Size, string Finish, int Power = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FacePaint? Paint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GroundShape? Ground = null)
{
    [JsonIgnore] public string Kind => Role ?? (Size == null ? "light" : "box");
    public Point End => Size is { } s ? new(At.X + s.X, At.Y + s.Y, At.Z + s.Z) : At;
    internal ObjectKey Key => new(1000 + Id * 10, Label);
    public Brush Box() => new(At, End, SceneCatalog.Material(Finish), paint: Paint) { Key = Key };
    internal Brush Volume() => new(At, End, "HULL") { Key = Key };
    internal Entity Feature()
    {
        if (Power != 0 || Paint != null) throw new ArgumentException("Unexpected feature settings.");
        if (Role == "spawn" && Size == null)
        {
            int yaw = Finish switch
            {
                "east" => 0,
                "north" => 90,
                "west" => 180,
                "south" => 270,
                _ => throw new ArgumentException("Face east, north, west or south.")
            };
            return new("info_player_start", At with { Z = At.Z + 8 },
                new Dictionary<string, string> { ["angles"] = $"0 {yaw} 0" })
            { Key = Key };
        }
        var spec = SceneCatalog.Prop(Finish);
        if (Role != "prop" || Size != spec.Size) throw new ArgumentException("Invalid prop envelope.");
        return new("prop_physics", new(At.X + spec.Size.X / 2, At.Y + spec.Size.Y / 2, At.Z + spec.Lift),
            new Dictionary<string, string> { ["model"] = spec.Model, ["angles"] = "0 0 0" })
        { Key = Key };
    }

    internal Entity Light()
    {
        string rgb = Finish switch
        {
            "warm" => "255 205 155",
            "cool" => "185 221 255",
            "neutral" => "255 255 255",
            _ => throw new ArgumentException("Choose warm, neutral or cool for a light.")
        };
        return new("light", At, new Dictionary<string, string>
        {
            ["_light"] = FormattableString.Invariant($"{rgb} {Power}"),
            ["_lightHDR"] = "-1 -1 -1 1",
            ["_lightscaleHDR"] = "1"
        })
        { Key = Key };
    }
}

public sealed record Edit(string Op, int? Id = null, string? Label = null, Point? At = null,
    Point? Size = null, string? Finish = null, int? Power = null, string? Face = null);

public sealed partial record Scene(Piece[] Objects, int High)
{
    public static Scene Empty => new([], 0);
    public Map Project()
    {
        if (Objects == null || Objects.Length > 256 || High is < 0 or > 10000)
            throw new ArgumentException("Limit of 256 objects and 10,000 allocated identities.");
        var ids = new HashSet<int>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Brush> solids = [];
        List<Entity> entities = [];
        Daylight? sky = null;
        var occupied = new List<Brush>();
        foreach (var p in Objects)
        {
            if (p == null || p.Id < 1 || p.Id > High || !ids.Add(p.Id) || string.IsNullOrWhiteSpace(p.Label) ||
                p.Label.Length > 80 || p.Label.Trim() != p.Label || p.Label.Any(char.IsControl) || !names.Add(p.Label))
                throw new ArgumentException("Use unique identities and distinct descriptive labels of 1–80 characters.");
            Grid(p.At);
            if ((p.Ground != null) != (p.Kind == "terrain")) throw new ArgumentException("Missing or unexpected terrain settings.");
            if (p.Kind == "waypoint") continue;
            if (p.Kind == "environment")
            {
                if (sky != null) throw new ArgumentException("Edit the existing environment with weather.");
                sky = Daylight.Resolve(p.Finish);
                entities.Add(sky.Environment(p));
            }
            else if (p.Kind == "terrain")
            {
                Grid(p.End);
                foreach (var tile in p.Ground!.Tiles(p))
                {
                    if (solids.Find(b => b.Overlaps(tile)) is { } hit)
                        throw new ArgumentException($"Terrain #{p.Id} intersects {hit.Key!.Path}.");
                    solids.Add(tile);
                    occupied.Add(tile);
                }
            }
            else if (p.Role != null)
            {
                var feature = p.Feature();
                Grid(feature.Origin);
                if (entities.Any(e => e.ClassName == feature.ClassName && e.Origin == feature.Origin))
                    throw new ArgumentException($"Duplicate {p.Role} origin. Choose another location.");
                if (p.Role == "prop") { Grid(p.End); occupied.Add(p.Volume()); }
                entities.Add(feature);
            }
            else if (p.Size is { } size)
            {
                if (size.X is < 1 or > 8192 || size.Y is < 1 or > 8192 || size.Z is < 1 or > 8192 || p.Power != 0)
                    throw new ArgumentException($"Box #{p.Id} needs positive sizes up to 8192 and no light power.");
                Grid(p.End);
                var box = p.Box();
                if (solids.Find(b => b.Overlaps(box)) is { } hit)
                    throw new ArgumentException($"Intersection between #{p.Id} ({p.Label}) and {hit.Key!.Path}. Faces may touch.");
                solids.Add(box);
                occupied.Add(box);
            }
            else
            {
                if (p.Paint != null || p.Power is < 1 or > 2000 || entities.Any(e => e.ClassName == "light" && e.Origin == p.At))
                    throw new ArgumentException("Light origins must be distinct and power must be 1–2000.");
                entities.Add(p.Light());
            }
        }
        if (solids.Count(b => b.Terrain != null) > 32) throw new ArgumentException("Limit of 32 terrain tiles.");
        if (Objects.Count(o => o.Kind == "waypoint") > 12) throw new ArgumentException("Use up to 12 waypoints.");
        foreach (var light in entities.Where(e => e.ClassName is "light" or "light_environment"))
            if (occupied.Find(b => Contains(b, light.Origin)) is { } hit)
                throw new ArgumentException($"{light.Key!.Path} is inside or on {hit.Key!.Path}.");
        return new(solids, entities, sky?.Sky ?? "painted", sky?.Sun);
    }

    private static bool Contains(Brush b, Point p) => b.Min.X <= p.X && p.X <= b.Max.X &&
        b.Min.Y <= p.Y && p.Y <= b.Max.Y && b.Min.Z <= p.Z && p.Z <= b.Max.Z;

    private static void Grid(Point p)
    {
        if (p.X is < -8192 or > 8192 || p.Y is < -8192 or > 8192 || p.Z is < -8192 or > 8192)
            throw new ArgumentException("Coordinates must stay within ±8192.");
    }

    public Scene Apply(IReadOnlyList<Edit> edits)
    {
        if (edits.Count is < 1 or > 32) throw new ArgumentException("Stage 1–32 operations per batch.");
        int high = High;
        var objects = Objects.ToList();
        foreach (var e in edits)
        {
            bool Is(params string[] fields) =>
                new[] {e.Id != null ? "id" : "", e.Label != null ? "label" : "", e.At != null ? "at" : "",
                    e.Size != null ? "size" : "", e.Finish != null ? "finish" : "", e.Power != null ? "power" : "", e.Face!=null ? "face" : ""}
                .Where(s => s.Length != 0).SequenceEqual(fields);
            if (e.Op == "box" && Is("label", "at", "size", "finish") || e.Op == "light" && Is("label", "at", "finish", "power"))
            {
                objects.Add(new(++high, e.Label!, e.At!.Value, e.Size, e.Finish!, e.Power ?? 0));
                continue;
            }
            if (e.Finish == "overcast") throw new ArgumentException("Use cloud for a supported sky.");
            if (e.Op == "terrain" && Is("label", "at", "size", "finish"))
            {
                var (w, d, _) = e.Size!.Value;
                objects.Add(new(++high, e.Label!, e.At!.Value, e.Size, e.Finish!, Role: "terrain",
                    Ground: new(w, d, new(w / 2, d / 2, 0), new(w / 2, d / 2, 0))));
                continue;
            }
            if (e.Op == "waypoint" && Is("label", "at"))
            {
                objects.Add(new(++high, e.Label!, e.At!.Value, null, "route", Role: e.Op));
                continue;
            }
            if (e.Op is "prop" or "spawn" or "environment" && Is("label", "at", "finish"))
            {
                objects.Add(new(++high, e.Label!, e.At!.Value, e.Op == "prop" ? SceneCatalog.Prop(e.Finish!).Size : null, e.Finish!, Role: e.Op));
                continue;
            }
            int index = objects.FindIndex(p => p.Id == e.Id);
            if (index < 0) throw new ArgumentException("Missing creation fields or unknown target ID. Inspect the scene.");
            var p = objects[index];
            if (e.Op == "remove" && Is("id")) { objects.RemoveAt(index); continue; }
            objects[index] = e.Op switch
            {
                "move" when Is("id", "at") => p with { At = e.At!.Value },
                "resize" when p.Kind == "box" && Is("id", "size") => p with { Size = e.Size },
                "rename" when Is("id", "label") => p with { Label = e.Label! },
                "material" when p.Kind == "box" && Is("id", "finish") => p with { Finish = e.Finish!, Paint = null },
                "paint" when p.Kind == "box" && Is("id", "finish", "face") => p with
                {
                    Paint = (p.Paint ?? new FacePaint()).Set(e.Face!, e.Finish == p.Finish ? null : e.Finish)
                },
                "weather" when p.Kind == "environment" && Is("id", "finish") => p with { Finish = e.Finish! },
                "sculpt" or "flatten" when p.Ground != null && Is("id", "at", "size") => p with
                {
                    Ground = p.Ground.Change(new(checked(e.At!.Value.X - p.At.X), checked(e.At.Value.Y - p.At.Y),
                        checked(e.At.Value.Z - p.End.Z)), e.Size!.Value, e.Op == "flatten")
                },
                "face" when p.Kind == "spawn" && Is("id", "finish") => p with { Finish = e.Finish! },
                "relight" when p.Kind == "light" && Is("id", "finish", "power") => p with { Finish = e.Finish!, Power = e.Power!.Value },
                _ => throw new ArgumentException("Unsupported action, target type or unexpected fields.")
            };
        }
        if (objects.SequenceEqual(Objects)) throw new ArgumentException("No effective change. Inspect before retrying.");
        var next = new Scene(objects.ToArray(), high);
        next.Project();
        return next;
    }

    // Preview only. Prefer a broad surface supporting other boxes over an
    // overhanging roof. Without contacts fall back to the largest level.
    public int PlanLevel()
    {
        if (Objects.FirstOrDefault(p => p.Kind == "spawn") is { } start) return start.At.Z;
        var boxes = Objects.Where(p => p.Kind == "box").ToArray();
        bool Supports(Piece a) => boxes.Any(b => b.At.Z == a.End.Z &&
            a.At.X < b.End.X && b.At.X < a.End.X && a.At.Y < b.End.Y && b.At.Y < a.End.Y);
        return boxes.GroupBy(b => b.End.Z)
            .OrderByDescending(g => g.Any(Supports))
            .ThenByDescending(g => g.Sum(b => (long)b.Size!.Value.X * b.Size.Value.Y))
            .ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
    }

    public PathCheck Sweep(Point from, Point to)
    {
        Grid(from); Grid(to);
        if (from.Z != to.Z || from.X != to.X && from.Y != to.Y)
            throw new ArgumentException("Check one horizontal axis at a time at the same foot height.");
        var volume = new Brush(new(Math.Min(from.X, to.X) - 16, Math.Min(from.Y, to.Y) - 16, from.Z),
            new(Math.Max(from.X, to.X) + 16, Math.Max(from.Y, to.Y) + 16, from.Z + 72), "HULL");
        var boxes = Objects.Where(p => p.Size != null).ToArray();
        int[] blockers = boxes.Where(p => volume.Overlaps(p.Volume())).Select(p => p.Id).ToArray();
        var terrain = Objects.Where(p => p.Ground != null && Touches(p, volume)).ToArray();
        if (terrain.Length == 0) return new(blockers.Length == 0, blockers, Supported(volume), "Draft boxes and prop envelopes only");
        var hits = blockers.ToHashSet();
        foreach (var p in terrain)
        {
            if (p.End.Z != from.Z) continue;
            foreach (var cell in Cells(p, volume))
            {
                if (cell.Steep) hits.Add(p.Id);
                if (cell.High == 0) continue;
                var head = new Brush(cell.Min, cell.Max with { Z = cell.Max.Z + 72 }, "HULL");
                foreach (var b in boxes.Where(b => head.Overlaps(b.Volume()))) hits.Add(b.Id);
            }
        }
        return new(hits.Count == 0, hits.ToArray(), Supported(volume), "Terrain follows base grade. Conservative 64-unit grid slope and overhead check.");
    }

    private bool Supported(Brush volume)
    {
        int covered = Objects.Where(p => p.Kind is "box" or "terrain" && p.End.Z == volume.Min.Z).Sum(p =>
            Math.Max(0, Math.Min(p.End.X, volume.Max.X) - Math.Max(p.At.X, volume.Min.X)) *
            Math.Max(0, Math.Min(p.End.Y, volume.Max.Y) - Math.Max(p.At.Y, volume.Min.Y)));
        return covered == (volume.Max.X - volume.Min.X) * (volume.Max.Y - volume.Min.Y);
    }

    public object Difference(Scene before)
    {
        var old = before.Objects.ToDictionary(o => o.Id);
        return new
        {
            added = Objects.Where(p => !old.ContainsKey(p.Id)).Select(p => p.Id),
            changed = Objects.Where(p => old.TryGetValue(p.Id, out var item) && p != item).Select(p => p.Id),
            removed = old.Keys.Except(Objects.Select(p => p.Id)),
            retained = Objects.Count(p => old.GetValueOrDefault(p.Id) == p)
        };
    }
}

public sealed record PathCheck(bool clear, int[] blockers, bool supported, string source);
