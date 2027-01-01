using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Core;

// Host-only. Build inputs are immutable session/revision coordinates, never
// caller-supplied VMF data. A build always gets a fresh output directory.
public sealed record TrialBuild(string Session, int Revision, string Digest, Point Start, Point End,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Standalone = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WalkPlan? Walk = null)
{
    public static string Folder(string id)
    {
        if (!Regex.IsMatch(id, @"\A[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\z"))
            throw new ArgumentException("Invalid trial build ID.");
        return Path.Combine("artifacts", id);
    }

    private static Snapshot Source(string id, int revision)
    {
        var session = new MapSession(id);
        var s = session.Read(revision);
        if (s.Phase is not ("Ready" or "Review") ||
            !session.History(session.Current(), 1001).Any(h => h.Revision == revision && h.Hash == s.Hash))
            throw new InvalidDataException("Expected a verified historical review or accepted revision.");
        return s;
    }

    public static TrialBuild Prepare(string build, string id, int revision, Point start, Point end, bool requireStandalone = false)
    {
        string dir = Folder(build);
        var s = Source(id, revision);
        var spec = new TrialBuild(id, revision, s.Hash, start, end, s.Scene.Objects.Any(p => p.Kind == "spawn"), WalkPlan.Create(s.Scene, start, end));
        if (requireStandalone && !spec.Standalone) throw new ArgumentException("Standalone build requires an authored spawn.");
        var trial = TrialWorld.Create(s.Scene, start, end);
        var path = Path.Combine(dir, "trial.vmf");
        Vmf.Create(path, trial.Map);
        RoomInspection.Verify(File.ReadAllText(path), trial.Map);
        using var stream = new FileStream(Path.Combine(dir, "trial.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, spec);
        return spec;
    }

    public static TrialBuild Verify(string build, bool seal) => Verify(build, seal, out _);

    internal static TrialBuild Verify(string build, bool seal, out byte[] receipt)
    {
        string dir = Folder(build);
        string FileFor(string suffix) => Path.Combine(dir, "trial." + suffix);
        if (new FileInfo(FileFor("json")).Length > 32768) throw new InvalidDataException("Oversized trial record.");
        var spec = JsonSerializer.Deserialize<TrialBuild>(File.ReadAllBytes(FileFor("json"))) ?? throw new InvalidDataException("Invalid trial record.");
        var s = Source(spec.Session, spec.Revision);
        if (s.Hash != spec.Digest) throw new InvalidDataException("Source revision changed.");
        if (spec.Standalone != s.Scene.Objects.Any(p => p.Kind == "spawn")) throw new InvalidDataException("Unexpected trial mode.");
        var trial = TrialWorld.Create(s.Scene, spec.Start, spec.End);
        if (JsonSerializer.Serialize(spec.Walk) != JsonSerializer.Serialize(WalkPlan.Create(s.Scene, spec.Start, spec.End)))
            throw new InvalidDataException("Route mismatch.");
        string vmf = Vmf.Serialize(trial.Map);
        if (new FileInfo(FileFor("vmf")).Length != vmf.Length ||
            !File.ReadAllBytes(FileFor("vmf")).SequenceEqual(Encoding.ASCII.GetBytes(vmf)))
            throw new InvalidDataException("Trial VMF differs from source.");
        var info = RoomInspection.Verify(vmf, trial.Map);
        if (new FileInfo(FileFor("bsp")).Length > 128 * 1024 * 1024) throw new InvalidDataException("Oversized trial BSP.");
        var bytes = File.ReadAllBytes(FileFor("bsp"));
        var bsp = BspInspection.VerifyTrial(bytes, info.MapVersion, trial);
        receipt = JsonSerializer.SerializeToUtf8Bytes(new
        {
            build,
            spec,
            vmf = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(vmf))),
            bsp = Convert.ToHexString(SHA256.HashData(bytes)),
            inspection = bsp
        });
        if (seal)
        {
            using var output = new FileStream(FileFor("receipt"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(receipt);
        }
        else if (new FileInfo(FileFor("receipt")).Length != receipt.Length || !File.ReadAllBytes(FileFor("receipt")).SequenceEqual(receipt))
            throw new InvalidDataException("Trial receipt mismatch.");
        return spec;
    }
}
