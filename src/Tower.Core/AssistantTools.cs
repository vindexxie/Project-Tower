using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;
using Tower.Hammer;

namespace Tower.Core;

public static class AssistantTools
{
    public const string Inbox = ".local/inbox";

    public static string Submit(RoomPlan plan)
    {
        plan.At(plan.Batches().Count - 1);
        if (plan.Marker) throw new ArgumentException("Lab markers aren't supported.");
        Directory.CreateDirectory(Inbox);
        var id = Guid.NewGuid().ToString("N")[..12];
        using var file = new FileStream(Path.Combine(Inbox, id + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, plan);
        return id;
    }

    public static RoomPlan Import(string id)
    {
        if (!Regex.IsMatch(id, @"\A[a-f0-9]{12}\z")) throw new ArgumentException("Invalid request ID.");
        string path = Path.Combine(Inbox, id + ".json");
        if (new FileInfo(path).Length > 8192) throw new InvalidDataException("Invalid request size.");
        var plan = JsonSerializer.Deserialize<RoomPlan>(File.ReadAllBytes(path));
        if (plan == null || plan.Marker) throw new InvalidDataException("Invalid request.");
        plan.At(plan.Batches().Count - 1);
        return plan;
    }

    private static object Tool(string name, string description, string arg)
    {
        var schema = new Dictionary<string, object> { { arg, new { type = "string", maxLength = 600 } } };
        return new { name, description, inputSchema = new { type = "object", properties = schema, required = new[] { arg }, additionalProperties = false } };
    }

    private static object Call(JsonElement p)
    {
        string name = p.GetProperty("name").GetString() ?? "";
        var args = p.GetProperty("arguments");
        if (args.EnumerateObject().Count() != 1) throw new ArgumentException("Supply exactly one argument.");
        string Arg(string key) => args.GetProperty(key).GetString() ?? "";
        switch (name)
        {
            case "plan_room":
            case "submit_room":
                var plan = Planner.Parse(Arg("prompt"));
                return new
                {
                    plan,
                    preview = Planner.Describe(plan),
                    batches = plan.Batches().Select(b => new { b.Name, count = b.Brushes.Count, b.Bounds }),
                    requestId = name == "submit_room" ? Submit(plan) : null,
                    requiresDesktopApproval = true
                };
            case "inspect_build":
                var job = BuildRecord.Read(Arg("id"));
                var map = job.Plan.At(job.Stage);
                var camera = RoomInspection.SavedCamera(Vmf.Serialize(map));
                return new
                {
                    job.Id,
                    job.Action,
                    job.Stage,
                    job.Plan,
                    solids = map.Brushes.Count,
                    entities = map.Entities.Count,
                    savedCamera = new { camera.Position, camera.Look, source = "Generated checkpoint" },
                    historical = true
                };
            default: throw new ArgumentException("Unsupported tool.");
        }
    }

    public static void Serve(TextReader input, TextWriter output, SceneTools? scene = null)
    {
        bool initialized = false, ready = false;
        string version = "2025-11-25";
        void Send(object value) { output.WriteLine(JsonSerializer.Serialize(value)); output.Flush(); }
        while (input.ReadLine() is string line)
        {
            object? id = null;
            void Error(int code, string message) => Send(new { jsonrpc = "2.0", id, error = new { code, message } });
            void Result(object result) => Send(new { jsonrpc = "2.0", id, result });
            try
            {
                if (line.Length > 16384) { Error(-32600, "Message too long"); continue; }
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jsonrpc", out var rpc) || rpc.GetString() != "2.0" ||
                    !root.TryGetProperty("method", out var method)) { Error(-32600, "Invalid request"); continue; }
                string name = method.GetString() ?? "";
                if (!root.TryGetProperty("id", out var key))
                {
                    if (initialized && name == "notifications/initialized") ready = true;
                    continue;
                }
                if (key.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) { Error(-32600, "Invalid id"); continue; }
                id = key.Clone();
                if (name == "initialize" && !initialized)
                {
                    var requested = root.GetProperty("params").GetProperty("protocolVersion").GetString();
                    if (requested is "2025-06-18" or "2025-03-26" or "2024-11-05") version = requested;
                    initialized = true;
                    Result(new
                    {
                        protocolVersion = version,
                        capabilities = new { tools = new { listChanged = false } },
                        serverInfo = new { name = "project-tower", version = "0.4.0" }
                    });
                }
                else if (name == "ping") Result(new { });
                else if (!ready) Error(-32002, "Initialize first");
                else if (name == "tools/list") Result(new
                {
                    tools = scene != null ? SceneTools.List() : new[]{
                    Tool("plan_room","Preview a room, split hall or connected building. Try 'eight connected rooms in a loop with windows' or 'layout XX/X- with cool lights'. No editing.","prompt"),
                    Tool("submit_room","Queue a validated room or building for Studio approval using a plan_room prompt. Cannot edit directly.","prompt"),
                    Tool("inspect_build","Read a verified historical checkpoint by run ID. No live access.","id")}
                });
                else if (name == "tools/call")
                {
                    if (scene != null)
                    {
                        var p = root.GetProperty("params");
                        var reply = scene.Invoke(p.GetProperty("name").GetString() ?? "",
                            p.TryGetProperty("arguments", out var a) ? a : JsonSerializer.SerializeToElement(new { }));
                        Result(new { content = new[] { new { type = "text", text = reply.Text } }, isError = reply.Error });
                        continue;
                    }
                    try
                    {
                        var result = Call(root.GetProperty("params"));
                        Result(new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } }, isError = false });
                    }
                    catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        Result(new { content = new[] { new { type = "text", text = "Invalid room request or unavailable checkpoint." } }, isError = true });
                    }
                }
                else Error(-32601, "Unknown method");
            }
            catch (JsonException) { Error(-32700, "Malformed JSON"); }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException) { Error(-32602, "Invalid parameters"); }
        }
    }
}
