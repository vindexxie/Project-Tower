using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tower.Mapping;

namespace Tower.Core;

public sealed record Snapshot(int Revision, int Basis, string Phase, string Event, string Message, Scene Scene,
    int Used, int Attempts, int Failures, string Previous, string Hash,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Scope = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Expires = null)
{
    public bool Expired() => Expires == null || DateTimeOffset.UtcNow >= Expires;
    public bool Active => Phase == "Working";
    public bool Pending => Phase is "Working" or "Review" or "Stopped";
}

// One session per explicit local grant. A model can append draft versions only.
// The process lock serializes editor-independent writers across desktop and MCP.
public sealed class MapSession
{
    public const string Root = "artifacts/agent";
    public string Id { get; }
    private string Folder => Path.Combine(Root, Id);
    private string Version(int number) => Path.Combine(Folder, number.ToString("D6"));
    public string VmfPath(int number) => Path.Combine(Version(number), "scene.vmf");
    public MapSession(string id)
    {
        if (!Valid(id)) throw new ArgumentException("Invalid map session.");
        Id = id;
    }
    private static bool Valid(string id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);
    public static IEnumerable<MapSession> Recent() => !Directory.Exists(Root) ? [] :
        new DirectoryInfo(Root).EnumerateDirectories().Where(d => Valid(d.Name) && Directory.Exists(Path.Combine(d.FullName, "000000"))
            && !File.Exists(Path.Combine(d.FullName, "integration.test")))
            .OrderByDescending(d => d.LastWriteTimeUtc).Select(d => new MapSession(d.Name));

    public static MapSession Create()
    {
        var session = new MapSession(Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(session.Folder);
        session.Publish(new(0, 0, "Ready", "Created", "", Scene.Empty, 0, 0, 0, "", ""));
        return session;
    }

    private static string Digest(Snapshot s) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(s with { Hash = "" })));

    private Snapshot Publish(Snapshot next)
    {
        if (next.Revision > 1000) throw new InvalidOperationException("Session history limit reached.");
        var map = next.Scene.Project();
        var vmf = Vmf.Serialize(map);
        RoomInspection.Verify(vmf, map);
        var entry = next with { Hash = Digest(next) };
        string temp = Directory.CreateDirectory(Path.Combine(Folder, "pending-" + Guid.NewGuid().ToString("N"))).FullName;
        void Write(string file, byte[] bytes)
        {
            using var output = new FileStream(Path.Combine(temp, file), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
            output.Flush(true);
        }
        Write("scene.vmf", Encoding.ASCII.GetBytes(vmf));
        Write("revision.json", JsonSerializer.SerializeToUtf8Bytes(entry));
        // An append-only receipt prevents a missing latest directory from
        // reopening an older tool grant. Uncertain publication fails closed.
        using (var receipt = new FileStream(Path.Combine(Folder, $"{next.Revision:D6}.receipt"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            receipt.Write(Encoding.ASCII.GetBytes(entry.Hash));
            receipt.Flush(true);
        }
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Move(temp, Version(next.Revision)); break; }
            catch (Exception ex) when (attempt < 5 && (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 65535) is 32 or 33 or 5))
            {
                // A scanner can briefly hold the staged directory. Retry only
                // this publication, never an action or an uncertain destination.
                Thread.Sleep(25 << attempt);
                if (Directory.Exists(Version(next.Revision)) ||
                    !File.ReadAllBytes(Path.Combine(temp, "scene.vmf")).SequenceEqual(Encoding.ASCII.GetBytes(vmf)) ||
                    !File.ReadAllBytes(Path.Combine(temp, "revision.json")).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(entry)))
                    throw new IOException("Uncertain draft publication. Stop and inspect the revision.");
            }
        }
        return Read(next.Revision);
    }

    private Snapshot Record(int version)
    {
        if (version is < 0 or > 1000) throw new InvalidDataException("Invalid revision.");
        string file = Path.Combine(Version(version), "revision.json");
        if (new FileInfo(file).Length > 524288) throw new InvalidDataException("Oversized revision.");
        var state = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(file));
        var receipt = Path.Combine(Folder, $"{version:D6}.receipt");
        if (state == null || state.Revision != version || state.Scene == null || state.Basis > version ||
            File.Exists(receipt) && (new FileInfo(receipt).Length != 64 || File.ReadAllText(receipt) != state.Hash) ||
            state.Basis < 0 || state.Hash != Digest(state)) throw new InvalidDataException("Revision was altered.");
        return state;
    }

    public Snapshot Read(int version)
    {
        var s = Record(version);
        var bytes = Encoding.ASCII.GetBytes(Vmf.Serialize(s.Scene.Project()));
        if (new FileInfo(VmfPath(version)).Length != bytes.Length || !File.ReadAllBytes(VmfPath(version)).SequenceEqual(bytes))
            throw new InvalidDataException("Scene snapshot changed. No edits allowed.");
        return s;
    }
    public int Latest => Directory.EnumerateFileSystemEntries(Folder).Select(Path.GetFileNameWithoutExtension)
        .Where(n => n?.Length == 6 && n.All(char.IsAsciiDigit)).Select(n => int.Parse(n!)).Max();

    public Snapshot Current()
    {
        var s = Read(Latest);
        if (File.Exists(Path.Combine(Folder, "000000.receipt")) && !File.Exists(Path.Combine(Folder, $"{s.Revision:D6}.receipt")))
            throw new InvalidDataException("Missing revision receipt.");
        if (s.Revision > 0 && s.Previous != Record(s.Revision - 1).Hash)
            throw new InvalidDataException("Unexpected predecessor.");
        if (s.Basis != s.Revision) Read(s.Basis);
        return s;
    }

    public Snapshot Preview(int revision)
    {
        var s = Current();
        if (s.Revision != revision || s.Phase is not ("Review" or "Ready") || !s.Scene.Objects.Any(p => p.Kind == "box"))
            throw new InvalidOperationException("Choose the current review or saved revision with geometry.");
        return s;
    }
    public IEnumerable<Snapshot> History(Snapshot s, int limit = 24)
    {
        yield return s;
        while (s.Revision > 0 && --limit > 0)
        {
            var prior = Record(s.Revision - 1);
            if (prior.Hash != s.Previous) throw new InvalidDataException("History mismatch.");
            yield return prior;
            s = prior;
        }
    }
    private FileStream Lock()
    {
        for (int attempt = 0; ; attempt++)
            try { return new FileStream(Path.Combine(Folder, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException e) when (attempt < 6 && (e.HResult & 65535) is 32 or 33) { Thread.Sleep(15 << attempt); }
    }
    private Snapshot Append(int expected, Func<Snapshot, Snapshot> decide, bool stopGrant = false)
    {
        using var gate = Lock();
        var s = Current();
        if (expected != (stopGrant ? s.Revision - s.Attempts : s.Revision)) throw new InvalidOperationException("Stale revision. Inspect the scene again.");
        var next = decide(s);
        if (Current().Hash != s.Hash) throw new InvalidDataException("Base changed during review.");
        return Publish(next with { Revision = s.Revision + 1, Previous = s.Hash });
    }
    internal static string Text(string value, int limit = 1200)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value.Any(c => char.IsControl(c) && !char.IsWhiteSpace(c)))
            throw new ArgumentException($"Use 1–{limit} characters.");
        return value.Trim();
    }

    public Snapshot Ask(int expected, string prompt, int? scope = null, bool readOnly = false) => Append(expected, s =>
    {
        if (s.Active) throw new InvalidOperationException("Stop the current turn first.");
        if (System.Text.RegularExpressions.Regex.IsMatch(prompt, @"\bsk-[A-Za-z0-9_-]{17,}"))
            throw new ArgumentException("This looks like an API key. Use the masked key field in Settings, never chat.");
        if (scope != null && (readOnly || !s.Scene.Objects.Any(p => p.Id == scope))) throw new ArgumentException("Choose an object on this revision.");
        if (readOnly) scope = 0;
        if (s.Revision > 979) throw new InvalidOperationException("Too little revision space for a new turn.");
        return s with { Phase = "Working", Event = "User", Message = Text(prompt, 12000), Used = 0, Attempts = 0, Failures = 0, Scope = scope, Expires = DateTimeOffset.UtcNow.AddMinutes(20) };
    });

    public Snapshot Stop(int grant) => Append(grant, s => s.Active ?
        s with { Phase = "Stopped", Event = "Stopped", Message = "Draft preserved. Send another instruction to continue." } :
        throw new InvalidOperationException("No active turn."), true);

    public Snapshot Accept(int expected) => Append(expected, s => s.Phase == "Review" ?
        s with { Phase = "Ready", Event = "Accepted", Message = "Saved locally. Earlier versions remain available.", Basis = expected + 1 } :
        throw new InvalidOperationException("Wait for the agent to submit a review."));

    public Snapshot UndoRequest(int expected) => Append(expected, s =>
    {
        if (s.Phase is not ("Review" or "Stopped") || s.Event is "Restored" or "UndoRequest")
            throw new InvalidOperationException("Choose a finished follow-up request.");
        var ask = History(s, 20).FirstOrDefault(h => h.Event == "User");
        if (ask == null || ask.Revision <= s.Basis + 1) throw new InvalidOperationException("No earlier draft.");
        var prior = Read(ask.Revision - 1);
        if (ask.Previous != prior.Hash || prior.Phase is not ("Review" or "Stopped") || prior.Basis != s.Basis)
            throw new InvalidOperationException("Earlier draft unavailable.");
        return prior with
        {
            Event = "UndoRequest",
            Message = $"Returned to draft {prior.Revision} before the last request.",
            Scene = prior.Scene with { High = s.Scene.High }
        };
    });

    public Snapshot Discard(int expected) => Append(expected, s => s.Phase is "Stopped" or "Review" ?
        s with
        {
            Phase = "Ready",
            Event = "Discarded",
            Message = "Returned to the last accepted version.",
            Scene = Read(s.Basis).Scene with { High = s.Scene.High },
            Basis = expected + 1
        } :
        throw new InvalidOperationException("Stop before discarding."));

    public Snapshot Restore(int expected, int revision) => Append(expected, s =>
    {
        if (s.Pending || revision < 0 || revision >= s.Revision) throw new InvalidOperationException("Finish reviewing the current turn first.");
        var old = History(s, 1001).Single(v => v.Revision == revision);
        if (old.Phase != "Ready") throw new InvalidOperationException("Choose a saved version.");
        return s with
        {
            Phase = "Review",
            Event = "Restored",
            Message = $"Proposed return to revision {revision}.",
            Scene = Read(revision).Scene with { High = s.Scene.High }
        };
    });

    // Failures consume a revision and a retry. Batches are all-or-nothing.
    internal Snapshot Act(int expected, string summary, Func<Scene, Edit[]>? actions) => Append(expected, s =>
    {
        if (!s.Active || s.Expired()) throw new InvalidOperationException("No active grant. Ask the user to start a turn.");
        try
        {
            string note = Text(summary);
            if (actions == null) return s with { Phase = "Review", Event = "Report", Message = note };
            if (s.Scope == 0) throw new ArgumentException("Inspection only. No edits authorized.");
            var edits = actions(s.Scene);
            if (s.Scope != null && edits.Any(e => e.Id != s.Scope))
                throw new ArgumentException($"Only preview object #{s.Scope} is authorized for this turn.");
            if (s.Attempts >= 16 || s.Used + edits.Length > 96)
                return s with { Phase = "Stopped", Event = "Budget", Message = "Turn limit reached. Review the preserved draft." };
            var scene = s.Scene.Apply(edits);
            return s with { Scene = scene, Event = "Batch", Message = note, Used = s.Used + edits.Length, Attempts = s.Attempts + 1 };
        }
        catch (Exception e) when (e is ArgumentException or JsonException or FormatException or OverflowException or KeyNotFoundException)
        {
            string message = e is ArgumentException ? e.Message : "Invalid operation fields. Inspect the tool schema.";
            return s with
            {
                Event = "Rejected",
                Message = message,
                Failures = s.Failures + 1,
                Attempts = s.Attempts + 1,
                Phase = s.Failures >= 2 || s.Attempts >= 15 ? "Stopped" : "Working"
            };
        }
    });
}
