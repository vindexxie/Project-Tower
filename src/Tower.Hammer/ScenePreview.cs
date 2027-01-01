using System.Diagnostics;
using System.Text.Json;
using Tower.Mapping;
using static Tower.Hammer.BrushCycle;

namespace Tower.Hammer;

// Host-only, one-way observation. No Save, Close, paste or command on an old document.
public static class ScenePreview
{
    public static string Open(LabEditor editor, Scene scene, string digest, Action verifyRevision, CancellationToken token)
    {
        Require(scene.Objects.Any(o => o.Kind == "box"), "A preview needs geometry.");
        var map = scene.Project();
        using var process = Process.GetProcessById(editor.Pid);
        LiveTrial.Validate(editor.GameRoot, process);
        using var lease = new Mutex(false, $"Local\\Tower.BrushTrial.{editor.Pid}");
        try { Require(lease.WaitOne(0), "A trial is already running."); }
        catch (AbandonedMutexException) { throw new IOException("Check the interrupted session before continuing."); }
        try
        {
            uint input = Windows.LastInputTime(), clipboard = Windows.GetClipboardSequenceNumber();
            Require(clipboard != 0, "Clipboard state unavailable.");
            string run = Guid.NewGuid().ToString("N")[..12];
            var folder = Directory.CreateDirectory(Path.Combine("artifacts", "live", run)).FullName;
            var original = Path.Combine(folder, "safe-0.vmf");
            var copy = Path.Combine(folder, $"tower_base_{run}.vmf");
            using var journal = new FileStream(Path.Combine(folder, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            void Log(string step, object detail)
            {
                var note = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, step, run, editor.Pid, digest, detail });
                journal.Write(System.Text.Encoding.UTF8.GetBytes(note + "\n"));
                journal.Flush(true);
                Console.WriteLine(note);
            }
            void Interrupt()
            {
                token.ThrowIfCancellationRequested();
                Require(!File.Exists(Path.Combine(folder, "STOP")), "Stop requested.");
                Require(input == Windows.LastInputTime() && clipboard == Windows.GetClipboardSequenceNumber(),
                    "Desktop input or clipboard change. Inspect the test editor.");
            }
            try
            {
                var frame = new HammerFrame(process, Interrupt);
                verifyRevision();
                Vmf.Create(original, map);
                Vmf.Create(copy, map);
                string hash = BuildRecord.Fingerprint(original);
                Require(File.ReadAllText(original) == Vmf.Serialize(map), "Backup changed.");
                void Guard()
                {
                    verifyRevision();
                    Require(BuildRecord.Fingerprint(original) == hash && BuildRecord.Fingerprint(copy) == hash, "Fixture changed.");
                    frame.Guard();
                }
                Log("Prepared", new { hash, expected = Construction.Expected(map) });
                token.WaitHandle.WaitOne(2000);
                Guard();
                Log("Opening", Path.GetFileName(copy));
                frame.Open(copy);
                Guard();
                var stats = frame.Statistics();
                Log("Observed", stats);
                Require(stats == Construction.Expected(map), "Material or object counts differ.");
                Guard();
                var history = frame.History();
                Require(!history.CanUndo && !history.CanRedo, "Unexpected edit history.");
                Guard();
                Log("Verified", new { view = frame.ActiveView(), history });
                return run;
            }
            catch (Exception e) { Log("Stopped", e.Message); throw; }
        }
        finally { lease.ReleaseMutex(); }
    }
}
