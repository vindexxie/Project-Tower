using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Tower.Mapping;
using static Tower.Hammer.BrushCycle;

namespace Tower.Hammer;

public sealed record TrialUpdate(string Folder, string Step, int? Solids, int? Faces);
public sealed record LabEditor(int Pid, string GameRoot, string Display);

public static class LiveTrial
{
    public static IEnumerable<LabEditor> Available(Action<int, string>? blocked = null)
    {
        foreach (var editor in StockHammer.Inspect())
        {
            if (!editor.Responding || editor.Executable == null) { blocked?.Invoke(editor.Pid, "Editor unavailable."); continue; }
            using var process = Process.GetProcessById(editor.Pid);
            var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(editor.Executable)!, ".."));
            try
            {
                Validate(root, process);
                _ = new HammerFrame(process, () => { });
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                blocked?.Invoke(editor.Pid, e.Message);
                continue;
            }
            yield return new(editor.Pid, root, $"Garry’s Mod Hammer   ·   PID {editor.Pid}");
        }
    }

    internal static void Validate(string gameRoot, Process process)
    {
        var exe = Path.GetFullPath(Path.Combine(gameRoot, "bin", "hammer.exe"));
        Require(process.ProcessName.Equals("hammer", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(exe, process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(gameRoot, "garrysmod", "gameinfo.txt")), "Wrong editor executable or game root.");
        Require(FileVersionInfo.GetVersionInfo(exe).FileVersion == "2026.09.16", "Untested Hammer build.");
    }

    public static void Run(string gameRoot, int pid, TrialMode mode, CancellationToken cancellation,
        Action<TrialUpdate>? report = null, int reviewSeconds = 3)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows desktop required.");
        Require(reviewSeconds is >= 0 and <= 15 && Enum.IsDefined(mode), "Unsupported trial options.");
        using var process = Process.GetProcessById(pid);
        Validate(gameRoot, process);
        using var lease = new Mutex(false, $"Local\\Tower.BrushTrial.{pid}");
        try { Require(lease.WaitOne(0), "An operation is already in progress."); }
        catch (AbandonedMutexException) { throw new IOException("An earlier trial stopped unexpectedly. Inspect the editor."); }
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..12];
            string directory = Path.GetFullPath(Path.Combine("artifacts", "live", tag));
            Directory.CreateDirectory(directory);
            Console.WriteLine($"Trial files: {directory}");
            using var journal = new FileStream(Path.Combine(directory, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            void Log(string step, object? detail)
            {
                var line = JsonSerializer.SerializeToUtf8Bytes(new { utc = DateTimeOffset.UtcNow, step, detail });
                journal.Write(line);
                journal.WriteByte(10);
                journal.Flush(true);
                Console.WriteLine(System.Text.Encoding.UTF8.GetString(line));
                var stats = (detail as Observation)?.Stats;
                report?.Invoke(new(directory, step, stats?.Solids, stats?.Faces));
            }

            try
            {
                Log("preview", new { pid, mode = mode.ToString(), brush = LampSize, action = "Paste one lamp, verify, undo once" });
                var host = new LabHost(process, directory, tag, cancellation, Log, reviewSeconds);
                BrushCycle.Run(host, mode, cancellation);
            }
            catch (Exception ex)
            {
                Log("stopped", new { reason = ex.Message, guidance = "Inspect Hammer. No automatic rollback or replay." });
                throw;
            }
        }
        finally { lease.ReleaseMutex(); }
    }

    private sealed class LabHost : IBrushHost
    {
        private readonly string run;
        private readonly Action<string, object?> log;
        private readonly Dictionary<Part, string> paths = [];
        private readonly Dictionary<Part, string> hashes = [];
        private readonly HammerFrame frame;
        private readonly uint clipboard;
        private readonly uint input;
        private readonly CancellationToken stop;
        private nint room;
        private int revision = 1;
        private readonly int reviewSeconds;

        public LabHost(Process process, string directory, string tag, CancellationToken token, Action<string, object?> record, int reviewSeconds)
        {
            this.reviewSeconds = reviewSeconds;
            run = directory;
            log = record;
            stop = token;
            void Create(Part part, string label, Map map)
            {
                var path = Path.Combine(run, $"tower_{label}_{tag}.vmf");
                Vmf.Create(path, map);
                paths.Add(part, path);
                hashes.Add(part, Hash(path));
            }

            Create(Part.Room, "base", Room.Demo(false));
            Create(Part.Lamp, "lamp", new([Room.Fixture()], []));
            Create(Part.Marker, "marker", new([new Brush(new(-128, 96, 0), new(-96, 128, 16), MarkerMaterial)], []));
            Snapshot("01-before.vmf");
            clipboard = Windows.GetClipboardSequenceNumber();
            Require(clipboard != 0, "Clipboard sequence information is unavailable.");
            input = Windows.LastInputTime();
            frame = new HammerFrame(process, Interrupted);
            log("bound", new { pid = process.Id, revision, clipboard });
        }

        private static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        private void Snapshot(string name)
        {
            string copy = Path.Combine(run, name);
            File.Copy(paths[Part.Room], copy, false);
            Require(Hash(copy) == hashes[Part.Room], "Backup comparison failed.");
            log("snapshot", new { name, revision, sha256 = hashes[Part.Room] });
        }

        private void Interrupted()
        {
            stop.ThrowIfCancellationRequested();
            Require(!File.Exists(Path.Combine(run, "STOP")), "Stop requested.");
            Require(input == Windows.LastInputTime(), "Desktop input detected. Control returned to the user.");
            Require(clipboard == Windows.GetClipboardSequenceNumber(), "Windows clipboard changed.");
        }

        private void Unchanged()
        {
            foreach (var (part, path) in paths)
                Require(Hash(path) == hashes[part], "A lab file changed outside this operation.");
        }

        public void Guard()
        {
            Unchanged();
            frame.Guard();
        }

        public void Record(string step, object? detail = null) => log(step, detail);

        public void OpenRoom()
        {
            room = frame.Open(paths[Part.Room]);
            log("room-bound", new { window = room.ToInt64() });
        }

        public void Stage(Part part)
        {
            var donor = frame.Open(paths[part]);
            var actual = frame.Statistics();
            Require(actual == new MapStats(1, 6, 0, 0, part == Part.Lamp ? 2 : 1, part == Part.Marker, part == Part.Lamp), $"Wrong donor {actual}.");
            frame.SelectAll();
            var selection = frame.Selection(part, source: true);
            Require(Selected(selection, part) == 2, "Unexpected source identity.");
            log("source-selected", new { part = part.ToString(), window = donor.ToInt64(), selection });
            Guard();
            frame.Copy();
            Guard();
            frame.Activate(room);
        }

        public void Paste() => frame.Paste();
        public Selection Selection(Part part) => frame.Selection(part);
        public Observation Observe() => new(frame.Statistics(), frame.History());
        public void Undo() => frame.Undo();

        public void Review()
        {
            log("review", new { seconds = reviewSeconds });
            for (int i = 0; i < reviewSeconds * 10; i++)
            {
                stop.WaitHandle.WaitOne(100);
                Guard();
            }
        }

        public void SaveAndVerify(bool inserted)
        {
            string path = paths[Part.Room];
            var backup = Path.ChangeExtension(path, ".vmx");
            Require(revision == 1 ? !File.Exists(backup) :
                File.Exists(backup) && Hash(backup) == Hash(Path.Combine(run, "01-before.vmf")),
                "Unexpected VMX backup on disk.");
            Guard();
            frame.Save();
            frame.Guard();
            Require(File.Exists(backup) && Hash(backup) == hashes[Part.Room], "Hammer did not preserve the previous VMF.");
            var check = RoomInspection.Verify(File.ReadAllText(path), inserted);
            // Stock Hammer can write revision 2 again after undoing an insertion saved at revision 2.
            Require(inserted ? check.MapVersion == 2 : check.MapVersion is 2 or 3, "Unexpected saved revision.");
            revision = check.MapVersion;
            var current = Hash(path);
            Require(current != hashes[Part.Room], "No new editor output.");
            hashes[Part.Room] = current;
            Snapshot(inserted ? "02-inserted.vmf" : "03-undone.vmf");
            log("geometry-verified", check);
        }
    }
}
