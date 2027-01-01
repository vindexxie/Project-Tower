using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Hammer;

// Historical evidence only. No editor handles, commands or write access.
public sealed record TrialReview(string Outcome, string LastStep, string? Pending,
    string Undo, int? LastSolids, string? LastSnapshot, string Disk)
{
    public bool Consistent => Outcome == "Verified" && Disk == "Matches last snapshot";

    public static TrialReview Read(string tag) => Read(Path.Combine("artifacts", "live"), tag);

    internal static TrialReview Read(string root, string tag)
    {
        if (!Regex.IsMatch(tag, @"\A[0-9a-f]{12}\z"))
            throw new ArgumentException("Provide the 12-character trial ID from Brush Lab.");
        var folder = Path.Combine(root, tag);
        string room = $"tower_base_{tag}";
        using var journal = File.Open(Path.Combine(folder, "events.jsonl"), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (journal.Length > 65536) throw new InvalidDataException("Oversized trial record.");
        var data = new byte[journal.Length];
        journal.ReadExactly(data);
        int end = Array.LastIndexOf(data, (byte)'\n') + 1;
        if (end == 0) throw new InvalidDataException("No complete events. Inspect the test editor.");
        var lines = new UTF8Encoding(false, true).GetString(data, 0, end).Split('\n')[..^1];
        try { return Inspect(folder, room, lines, end != data.Length); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Unreadable trial evidence. Inspect the test editor.", ex);
        }
    }

    // Accept a prefix of the recorded workflow. A gap, duplicate or unexpected
    // command invalidates the record even if the final line claims success.
    private static string[] Steps(string mode)
    {
        if (mode is not ("InMemory" or "PreservePriorEdit" or "Checkpoints"))
            throw new InvalidDataException("Unrecognized trial mode.");
        List<string> steps = ["preview", "snapshot", "bound", "open-room.started", "room-bound",
            "open-room.completed", "original"];
        if (mode == "PreservePriorEdit")
            steps.AddRange(["stage-marker.started", "source-selected", "stage-marker.completed",
                "insert-marker.started", "insert-marker.completed", "marker-selected", "unsaved-marker"]);
        steps.AddRange(["stage-lamp.started", "source-selected", "stage-lamp.completed", "before",
            "insert-lamp.started", "insert-lamp.completed", "lamp-selected", "inserted"]);
        if (mode == "Checkpoints")
            steps.AddRange(["checkpoint-inserted.started", "snapshot", "geometry-verified", "checkpoint-inserted.completed"]);
        steps.AddRange(["review", "pre-undo", "undo-lamp.started", "undo-lamp.completed", "undone"]);
        if (mode == "Checkpoints")
            steps.AddRange(["checkpoint-undone.started", "snapshot", "geometry-verified", "checkpoint-undone.completed"]);
        steps.Add("verified");
        return [.. steps];
    }

    private static TrialReview Inspect(string folder, string room, string[] lines, bool torn)
    {
        string[] names = ["01-before.vmf", "02-inserted.vmf", "03-undone.vmf"];
        List<string> hashes = [];
        string last = "", undo = "No start recorded";
        string? pending = null;
        int? solids = null;
        Dictionary<string, Observation> observations = [];
        using var first = JsonDocument.Parse(lines[0]);
        string mode = first.RootElement.GetProperty("detail").GetProperty("mode").GetString() ?? "";
        var steps = Steps(mode);
        for (int i = 0; i < lines.Length; i++)
        {
            using var entry = JsonDocument.Parse(lines[i]);
            string step = entry.RootElement.GetProperty("step").GetString() ?? "";
            var detail = entry.RootElement.GetProperty("detail");
            if (step == "stopped" && i > 0 && i == lines.Length - 1 && i < steps.Length)
            {
                last = step;
                break;
            }
            if (i >= steps.Length || step != steps[i])
                throw new InvalidDataException($"Unexpected or missing trial event at line {i + 1}.");
            last = step;
            if (step.EndsWith(".started", StringComparison.Ordinal)) pending = step[..^8];
            if (step.EndsWith(".completed", StringComparison.Ordinal)) pending = null;
            if (step == "undo-lamp.started") undo = "Started, delivery uncertain";
            if (step == "undo-lamp.completed") undo = "Completed, result unconfirmed";
            if (step is "original" or "unsaved-marker" or "before" or "inserted" or "pre-undo" or "undone")
            {
                var state = detail.Deserialize<Observation>();
                if (state is not { Stats: not null, History: not null })
                    throw new InvalidDataException("Missing trial observation.");
                observations.Add(step, state);
                solids = state.Stats.Solids;
            }
            if (step == "snapshot")
            {
                // Never use a filename supplied by a journal as a filesystem path.
                string name = names[hashes.Count];
                if (detail.GetProperty("name").GetString() != name)
                    throw new InvalidDataException("Unexpected snapshot name.");
                byte[] bytes = File.ReadAllBytes(Path.Combine(folder, name));
                string hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (detail.GetProperty("sha256").GetString() != hash)
                    throw new InvalidDataException($"Snapshot content changed in {name}.");
                var map = RoomInspection.Verify(Encoding.UTF8.GetString(bytes), hashes.Count == 1);
                if (detail.GetProperty("revision").GetInt32() != map.MapVersion)
                    throw new InvalidDataException("Snapshot revision differs from the journal.");
                hashes.Add(hash);
            }
            if (step == "verified")
            {
                if (detail.GetProperty("mode").GetString() != mode)
                    throw new InvalidDataException("Final trial readings disagree.");
                CheckUndo(observations, mode == "PreservePriorEdit");
                undo = "Verified at trial end";
            }
        }
        string outcome = torn ? "Incomplete" : last switch
        {
            "verified" => "Verified",
            "stopped" => "Stopped",
            _ => "Incomplete"
        };
        bool Matches(string extension, string hash)
        {
            var path = Path.Combine(folder, room + extension);
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file)) == hash;
        }
        string disk = hashes.Count == 0 ? "No recorded snapshot" :
            !Matches(".vmf", hashes[^1]) ? "Room changed or missing" :
            hashes.Count > 1 && !Matches(".vmx", hashes[^2]) ? "Previous backup changed or missing" :
            "Matches last snapshot";
        return new(outcome, last, pending, undo, solids, hashes.Count > 0 ? names[hashes.Count - 1] : null, disk);
    }

    private static void CheckUndo(Dictionary<string, Observation> observations, bool marker)
    {
        var before = observations["before"];
        var inserted = observations["inserted"];
        var after = observations["undone"];
        var room = new MapStats(6, 36, 3, 0, 3);
        var baseline = marker ? new MapStats(7, 42, 3, 0, 4, true) : room;
        var lit = baseline with
        {
            Solids = baseline.Solids + 1,
            Faces = baseline.Faces + 6,
            Materials = baseline.Materials + 2,
            Lamp = true
        };
        if (observations["original"].Stats != room || marker && observations["unsaved-marker"].Stats != baseline ||
            before.Stats != baseline || inserted.Stats != lit || inserted != observations["pre-undo"] ||
            after.Stats != baseline || before.History.CanUndo != marker || before.History.CanRedo ||
            !inserted.History.CanUndo || inserted.History.CanRedo ||
            inserted.History.Undo is not ("Undo Paste" or "Undo Paste Special") ||
            after.History != (before.History with { CanRedo = true, Redo = inserted.History.Undo.Replace("Undo", "Redo") }))
            throw new InvalidDataException("Counts, materials or history contradict the reported undo.");
    }
}
