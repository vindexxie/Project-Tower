using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Hammer;

public sealed record BuildRecord(string Id, RoomPlan Plan, int Stage, string Action, string Hash, string? Parent,
    string? DesignHash = null, string? RevisionOf = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Folder => Path.Combine("artifacts", "live", Id);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Snapshot => Path.Combine(Folder, $"safe-{Stage}.vmf");
    private static readonly JsonSerializerOptions Options = new();
    private static string? DesignDigest(RoomPlan plan) => plan.Design == null ? null :
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan.Design)));
    internal static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void CheckId(string id)
    {
        if (id == null || !Regex.IsMatch(id, @"\A[a-f0-9]{12}\z"))
            throw new ArgumentException("Expected a 12-character Tower run ID.");
    }

    public static BuildRecord Read(string id)
    {
        CheckId(id);
        var path = Path.Combine("artifacts", "live", id, "state.json");
        // Readers keep their current version without blocking the writer's atomic replacement.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > 8192) throw new InvalidDataException("Oversized recovery record.");
        var record = JsonSerializer.Deserialize<BuildRecord>(input, Options);
        if (record == null || record.Id != id || record.Plan == null ||
            record.Action is not ("Prepared" or "Opening" or "Opened" or "Staging" or "Pasting" or "Confirmed" or
                "Undoing" or "Undone" or "Saving" or "Saved" or "Complete" or "Captured" or "Generated" or "Assembled"))
            throw new InvalidDataException("Invalid recovery record.");
        if (record.Parent != null) CheckId(record.Parent);
        if (record.RevisionOf != null) CheckId(record.RevisionOf);
        if (record.DesignHash != DesignDigest(record.Plan))
            throw new InvalidDataException("Named design or focus changed. Recovery refused.");
        var expected = Encoding.ASCII.GetBytes(Vmf.Serialize(record.Plan.At(record.Stage)));
        if (new FileInfo(record.Snapshot).Length != expected.Length ||
            !File.ReadAllBytes(record.Snapshot).SequenceEqual(expected) ||
            Fingerprint(record.Snapshot) != record.Hash)
            throw new InvalidDataException("Checkpoint changed. Recovery refused.");
        return record;
    }

    internal BuildRecord Write(string action, int? stage = null)
    {
        var next = this with { Action = action, Stage = stage ?? Stage };
        if (stage.HasValue)
        {
            byte[] wanted = Encoding.ASCII.GetBytes(Vmf.Serialize(Plan.At(next.Stage)));
            if (!File.Exists(next.Snapshot)) Durable(next.Snapshot, wanted);
            var hash = Fingerprint(next.Snapshot);
            if (hash != Convert.ToHexString(SHA256.HashData(wanted))) throw new InvalidDataException("Checkpoint mismatch.");
            next = next with { Hash = hash };
        }
        string temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Options);
        Durable(temp, bytes);
        // A transient Windows sharing conflict can block a rename. Retry only
        // publishing the same bytes, never an editor operation or an uncertain write.
        for (int attempt = 0; ; attempt++)
        {
            bool replace = Hash.Length != 0;
            if (replace && Read(Id) != this) throw new InvalidDataException("State changed before publication.");
            try
            {
                File.Move(temp, Path.Combine(Folder, "state.json"), replace);
                break;
            }
            catch (Exception ex) when (attempt < 4 && (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 65535) is 32 or 33))
            {
                Thread.Sleep(20 << attempt);
                if (!File.Exists(temp) || !File.ReadAllBytes(temp).SequenceEqual(bytes))
                    throw new IOException("Checkpoint publication is uncertain. Stopping.", ex);
            }
        }
        return next;
    }

    private static void Durable(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(true);
    }

    // A recovery always creates a new identity. Nothing in the old directory is rewritten.
    internal static BuildRecord Begin(RoomPlan plan, BuildRecord? parent)
    {
        if (parent != null && (Read(parent.Id) != parent || plan != parent.Plan))
            throw new InvalidOperationException("Checkpoint changed. Review again.");
        var record = new BuildRecord(Guid.NewGuid().ToString("N")[..12], plan, parent?.Stage ?? 0, "Prepared", "", parent?.Id, DesignDigest(plan));
        Directory.CreateDirectory(record.Folder);
        return record.Write("Prepared", record.Stage);
    }

    internal static BuildRecord Revise(BuildRecord prior, RoomPlan next, MapChange patch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Read(prior.Id) != prior || prior.Action != "Generated" || prior.Stage != prior.Plan.Batches().Count - 1)
            throw new InvalidDataException("Review a complete and unchanged background design first.");
        int stage = next.Batches().Count - 1;
        var record = new BuildRecord(Guid.NewGuid().ToString("N")[..12], next, stage, "Prepared", "", null, DesignDigest(next), prior.Id);
        Directory.CreateDirectory(record.Folder);
        // No intermediates are published. Write and verify the whole proposed revision
        // in a new directory, leaving every file of the base revision untouched.
        var vmf = Vmf.Serialize(patch.Result);
        RoomInspection.Verify(vmf, next.At(stage));
        Durable(record.Snapshot, Encoding.ASCII.GetBytes(vmf));
        Durable(Path.Combine(record.Folder, "changes.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            previous = prior.Id,
            previousHash = prior.Hash,
            previousDesignHash = prior.DesignHash,
            patch.Renamed,
            patch.Added,
            patch.Removed,
            patch.Changed,
            patch.Retained
        }));
        token.ThrowIfCancellationRequested();
        if (Read(prior.Id) != prior) throw new InvalidDataException("Base changed during revision.");
        record = record.Write("Generated", stage);
        Durable(Path.Combine(record.Folder, "events.jsonl"), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new BuildUpdate(record, "Generated", patch.Summary)) + "\n"));
        return Read(record.Id);
    }
}
