using System.Text.Json;
using Tower.Mapping;

namespace Tower.Core;

// The host binds both the session and turn. Neither is a tool argument.
public sealed class SceneTools(MapSession session, int grant)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int calls;
    private static object Shape(Dictionary<string, object> properties, params string[] required) =>
        new { type = "object", properties, required, additionalProperties = false };
    public static object[] List()
    {
        var vector = new { type = "array", items = new { type = "integer", minimum = -8192, maximum = 8192 }, minItems = 3, maxItems = 3 };
        var revision = new { type = "integer", minimum = 1 };
        var note = new { type = "string", minLength = 1, maxLength = 1200 };
        var edit = Shape(new()
        {
            ["op"] = new { type = "string", @enum = new[] { "terrain", "sculpt", "flatten", "environment", "weather", "waypoint", "box", "light", "spawn", "prop", "paint", "face", "move", "translate", "resize", "rename", "material", "relight", "remove" } },
            ["id"] = new { type = "integer", minimum = 1 },
            ["ids"] = new { type = "array", items = revision, minItems = 1, maxItems = 32, uniqueItems = true },
            ["offset"] = vector,
            ["label"] = new { type = "string", maxLength = 80 },
            ["at"] = vector,
            ["size"] = vector,
            ["finish"] = new { type = "string", @enum = SceneCatalog.Materials.Concat(SceneCatalog.Props).Concat(["day", "afternoon", "cloud", "warm", "neutral", "cool", "north", "south", "east", "west"]) },
            ["face"] = new { type = "string", @enum = new[] { "west", "east", "south", "north", "bottom", "top" } },
            ["power"] = new { type = "integer", minimum = 1, maximum = 2000 }
        }, "op");
        return [
            new {name="inspect_map", description="Read the current request, recent decisions, draft revision, stable objects, bounds, catalog, standalone diagnostics, trial feedback and limits. Generated geometry only. Inspect before editing.",inputSchema=Shape(new())},
            new {name="stage_changes",description="Stage an atomic draft batch. Explain purpose and assumptions in plan. Coordinates are absolute integer [east,north,up]. box needs label, at (minimum), size, finish from materials. spawn needs label, at (feet center), finish (east/north/west/south). prop needs label, at (minimum corner on floor), finish from props. light needs label, at, finish (warm/neutral/cool), power. Existing objects use id plus only move:at, resize:size, rename:label, material:finish (all faces, clears overrides), paint:face+finish (one brush face), face:finish (spawn direction), relight:finish+power, remove:id only. To move an assembly use translate with ids and relative offset [dx,dy,dz]. Include all parts. Each ID counts toward 32 edits. Outdoor operations and route syntax in inspect_map.construction. Unique labels. No overlaps. Use the returned revision even after rejection.",
                inputSchema=Shape(new(){["revision"]=revision,["plan"]=note,["edits"]=new{type="array",items=edit,minItems=1,maxItems=32}},"revision","plan","edits")},
            new {name="check_path",description="Check one level axis-aligned segment with feet at from and to, standing hull 32x32x72. Reports blockers and continuous floor support on the draft.",
                inputSchema=Shape(new(){["revision"]=revision,["from"]=vector,["to"]=vector},"revision","from","to")},
            new {name="finish_turn",description="Return the draft for human review. Explain achieved work, checks and limitations or ask for clarification. Ends this grant. Never approves, edits Hammer or compiles.",
                inputSchema=Shape(new(){["revision"]=revision,["report"]=note},"revision","report")}
        ];
    }
    private static void Fields(JsonElement obj, params string[] allowed)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected an object.");
        var names = new HashSet<string>();
        foreach (var field in obj.EnumerateObject())
            if (!allowed.Contains(field.Name) || !names.Add(field.Name) || field.Value.ValueKind == JsonValueKind.Null)
                throw new ArgumentException("Unknown, null or repeated field.");
    }

    private static Point Vector(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3 || !v[0].TryGetInt32(out int x) ||
            !v[1].TryGetInt32(out int y) || !v[2].TryGetInt32(out int z))
            throw new ArgumentException("Expected three integer coordinates.");
        return new(x, y, z);
    }
    private static Edit Parse(JsonElement e)
    {
        Fields(e, "op", "id", "label", "at", "size", "finish", "power", "face");
        string? Str(string k) => e.TryGetProperty(k, out var p) ? p.GetString() : null;
        int? Int(string k) => e.TryGetProperty(k, out var p) ? p.GetInt32() : null;
        Point? Vec(string k) => e.TryGetProperty(k, out var p) ? Vector(p) : null;
        return new(Str("op") ?? "", Int("id"), Str("label"), Vec("at"), Vec("size"), Str("finish"), Int("power"), Str("face"));
    }
    private static int[] Pos(Point p) => [p.X, p.Y, p.Z];
    private static Edit[] Batch(JsonElement edits, Scene scene)
    {
        List<Edit> result = [];
        var positions = scene.Objects.ToDictionary(o => o.Id, o => o.At);
        foreach (var entry in edits.EnumerateArray())
        {
            if (entry.GetProperty("op").GetString() == "translate")
            {
                Fields(entry, "op", "ids", "offset");
                var offset = Vector(entry.GetProperty("offset"));
                var ids = entry.GetProperty("ids");
                if (ids.GetArrayLength() is < 1 or > 32 || offset == default ||
                    Pos(offset).Any(n => n is < -8192 or > 8192))
                    throw new ArgumentException("Use 1–32 distinct IDs and a nonzero offset within ±8192.");
                HashSet<int> seen = [];
                foreach (var element in ids.EnumerateArray())
                {
                    int id = element.GetInt32();
                    if (!seen.Add(id) || !positions.TryGetValue(id, out var at))
                        throw new ArgumentException("Translation needs distinct existing IDs.");
                    var next = new Point(checked(at.X + offset.X), checked(at.Y + offset.Y), checked(at.Z + offset.Z));
                    positions[id] = next;
                    result.Add(new("move", id, At: next));
                }
            }
            else
            {
                var edit = Parse(entry);
                if (edit is { Op: "move", Id: int id, At: Point at }) positions[id] = at;
                result.Add(edit);
            }
            if (result.Count > 32) throw new ArgumentException("Limit of 32 edits including translated parts.");
        }
        return result.ToArray();
    }
    private IEnumerable<object> Context(Snapshot s)
    {
        var history = session.History(s, 31).Reverse().ToArray();
        for (int i = Math.Max(0, history.Length - 30); i < history.Length; i++)
        {
            var h = history[i];
            if (h.Event == "Created" || h.Revision == grant) continue;
            yield return new
            {
                h.Revision,
                h.Event,
                h.Message,
                changes = i > 0 && h.Event is "Batch" or "Discarded" or "Restored" or "UndoRequest"
                    ? h.Scene.Difference(history[i - 1].Scene) : null
            };
        }
    }
    private object Inspect(Snapshot s)
    {
        var verifiedTrial = TrialFeedback.Latest(session, s);
        var previousGame = verifiedTrial == null ? null : TrialFeedback.Latest(session, s, verifiedTrial.Revision);
        return new
        {
            source = "Generated draft. Standalone checks use axial air connectivity and static prop envelopes. No live Hammer observations or gameplay guarantee.",
            s.Revision,
            onlyEditableId = s.Scope == 0 ? null : s.Scope,
            inspectionOnly = s.Scope == 0,
            s.Basis,
            s.Phase,
            originalBrief = session.History(s, 1001).LastOrDefault(h => h.Event == "User")?.Message,
            lastReview = session.History(s, 1001).FirstOrDefault(h => h.Event == "Report")?.Message,
            request = session.Read(grant).Message,
            context = Context(s),
            thisRequest = s.Scene.Difference(session.Read(grant).Scene),
            limits = new { batches = 16 - s.Attempts, edits = 96 - s.Used, retries = 3 - s.Failures, objects = 256, coordinates = "±8192, Z up" },
            materials = SceneCatalog.Materials,
            construction = new
            {
                environment = "environment: label, at (in open air), finish day/afternoon/cloud. One per world. Change sky and sun together via weather: id,finish. Make real sky surfaces with sky finish on ceiling and perimeter boxes. Surround the view with scenery. Seal floor and sides below all displacement tiles.",
                terrain = "terrain: label, at (min, typically Z=-16), size [width,depth,16], finish grass. Each dimension multiple of 512 up to 2048. Level top grade typically 0. Put solid foundation below e.g. Z=-32 to -16 and seal sides down to -16. Do not overlap regular floors. One field spans multiple sewn 512 tiles.",
                shaping = "sculpt: id, at [crestX,crestY,gradeZ], size [radiusX,radiusY,rise]. Replaces the hill, radii 128–4096, rise 0–256. Use broad gentle slopes e.g. radii 448 and rise 56. Edges stay flush. flatten: id, at [minX,minY,gradeZ], size [width,depth,0] replaces one level pad per field. Keep spawn and props on flat areas. Ground profile in object data is relative to southwest top corner.",
                route = "waypoint: label, at [x,y,baseGradeZ]. Place ordered stops starting AFTER spawn at each bend then destination, max 12. Legs cardinal, nominal Z constant even on hills, follows terrain automatically. Move or remove by ID. All legs checked. Total 64–8192."
            },
            props = SceneCatalog.Props.ToDictionary(k => k, k => Pos(SceneCatalog.Prop(k).Size)),
            standalone = s.Scene.Diagnose(),
            verifiedTrial,
            previousGame,
            earlierGame = verifiedTrial?.Game == null && previousGame != null ? TrialFeedback.Latest(session, s, previousGame.Revision) : null,
            historicalCompileFailure = TrialFeedback.PastFailure(session, s),
            measurement = "Route brightness is the sum of RGB at 0, 25, 50, 75 and 100 percent from start to end. On a walk these are the nearest lower quarter indices along the ordered samples (spacing up to 16 units). Visited counts successive stations within 22 units of actual player positions. SkySamples counts upward sky hits, not visual reviews. Compare only matching routes, terrain and trial modes. SameScene=false is historical.",
            objects = s.Scene.Objects.Select(o => new
            {
                o.Id,
                o.Label,
                kind = o.Kind,
                o.Paint,
                o.Ground,
                at = Pos(o.At),
                size = o.Size is Point size ? Pos(size) : null,
                end = Pos(o.End),
                o.Finish,
                o.Power
            }),
            changes = s.Scene.Difference(session.Read(s.Basis).Scene)
        };
    }

    public (string Text, bool Error) Invoke(string name, JsonElement args)
    {
        try
        {
            var s = session.Current();
            if (!s.Active || s.Expired() || s.Revision - s.Attempts != grant || grant < 1)
                throw new InvalidOperationException("This turn is closed. No access.");
            if (++calls > 80)
            {
                session.Stop(grant);
                throw new InvalidOperationException("Tool call budget reached. Draft preserved.");
            }
            if (name == "inspect_map")
            {
                Fields(args);
                return (JsonSerializer.Serialize(Inspect(s), Json), false);
            }
            int revision = args.GetProperty("revision").GetInt32();
            if (revision != s.Revision) throw new InvalidOperationException("Stale revision. Inspect again.");
            if (name == "check_path")
            {
                Fields(args, "revision", "from", "to");
                var result = s.Scene.Sweep(Vector(args.GetProperty("from")), Vector(args.GetProperty("to")));
                return (JsonSerializer.Serialize(new { revision, result }, Json), false);
            }
            if (name is not ("stage_changes" or "finish_turn")) throw new ArgumentException("Unknown tool.");
            bool finish = name == "finish_turn";
            if (finish) Fields(args, "revision", "report"); else Fields(args, "revision", "plan", "edits");
            var next = session.Act(revision, args.GetProperty(finish ? "report" : "plan").GetString() ?? "", finish ? null : scene =>
            {
                try { return Batch(args.GetProperty("edits"), scene); }
                catch (InvalidOperationException) { throw new ArgumentException("Invalid edit field type."); }
            });
            bool error = next.Event is "Rejected" or "Budget";
            return (JsonSerializer.Serialize(new
            {
                ok = !error,
                next.Revision,
                next.Phase,
                next.Message,
                changes = next.Scene.Difference(s.Scene),
                objects = next.Scene.Objects.Length,
                next.Used,
                next.Failures,
                standalone = next.Scene.Diagnose(),
                requiresHumanReview = true
            }, Json), error);
        }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or InvalidOperationException or JsonException
            or FormatException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            string error = e is ArgumentException or InvalidOperationException ? e.Message : "Invalid request or unavailable revision. Inspect again.";
            return (JsonSerializer.Serialize(new { ok = false, error }), true);
        }
    }
}
