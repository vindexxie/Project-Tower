using System.Security.Cryptography;
using System.Text.Json;
using Tower.Hammer;
using Tower.Mapping;

namespace Tower.Checks;

// Only the file and observation events missing from the scripted host are simulated.
internal sealed class TrialFiles : IDisposable
{
    private const string Tag = "012345abcdef";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("tower-review-");
    private string Folder => Path.Combine(root.FullName, Tag);
    internal string Journal => Path.Combine(Folder, "events.jsonl");
    internal string Snapshot => Path.Combine(Folder, "01-before.vmf");
    internal string RoomFile => Path.Combine(Folder, $"tower_base_{Tag}.vmf");
    internal string Backup => Path.ChangeExtension(RoomFile, ".vmx");
    internal List<string> Lines { get; } = [];
    internal TrialReview Read() => TrialReview.Read(root.FullName, Tag);
    internal void Write() => File.WriteAllLines(Journal, Lines);

    internal TrialFiles(TrialMode mode = TrialMode.PreservePriorEdit)
    {
        Directory.CreateDirectory(Folder);
        void Add(string step, object? detail) => Lines.Add(JsonSerializer.Serialize(new { step, detail }));
        void Save(string name, int revision, bool lamp)
        {
            if (File.Exists(RoomFile)) File.Copy(RoomFile, Backup, true);
            var vmf = Vmf.Serialize(Room.Demo(lamp)).Replace("\"mapversion\" \"1\"", $"\"mapversion\" \"{revision}\"");
            File.WriteAllText(RoomFile, vmf);
            File.Copy(RoomFile, Path.Combine(Folder, name));
            var sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(RoomFile)));
            Add("snapshot", new { name, revision, sha256 });
            if (revision > 1) Add("geometry-verified", RoomInspection.Verify(vmf, lamp));
        }
        Add("preview", new { mode = mode.ToString() });
        Save("01-before.vmf", 1, false);
        Add("bound", null);
        var host = new TrialHost
        {
            WriteEvent = (step, detail) =>
            {
                Add(step, detail);
                if (step == "open-room.started") Add("room-bound", null);
                if (step is "stage-marker.started" or "stage-lamp.started") Add("source-selected", null);
                if (step == "checkpoint-inserted.started") Save("02-inserted.vmf", 2, true);
                if (step == "checkpoint-undone.started") Save("03-undone.vmf", 2, false);
                if (step == (mode == TrialMode.Checkpoints ? "checkpoint-inserted.completed" : "inserted"))
                    Add("review", null);
            }
        };
        BrushCycle.Run(host, mode, default);
        Write();
    }

    public void Dispose()
    {
        File.Delete(Journal);
        File.Delete(Snapshot);
        File.Delete(RoomFile);
        File.Delete(Backup);
        File.Delete(Path.Combine(Folder, "02-inserted.vmf"));
        File.Delete(Path.Combine(Folder, "03-undone.vmf"));
        Directory.Delete(Folder);
        root.Delete();
    }
}
