using System.Diagnostics;
using Tower.Mapping;

namespace Tower.Hammer;

// Developer-only revision experiment. Never uses a pre-existing open document.
public static class Diagnostics
{
    public static void Compare(LabEditor editor, string savedTrial, Action<string> report)
    {
        var source = BuildRecord.Read(savedTrial);
        if (source.Action != "Saved" || source.Plan != new RoomPlan()) throw new ArgumentException("Use a saved default studio room.");
        var saved = Path.Combine(source.Folder, "hammer.vmf");
        var original = BuildRecord.Fingerprint(saved);
        using var process = Process.GetProcessById(editor.Pid);
        LiveTrial.Validate(editor.GameRoot, process);
        using var lease = new Mutex(false, $"Local\\Tower.BrushTrial.{editor.Pid}");
        if (!lease.WaitOne(0)) throw new IOException("Editor busy.");
        try
        {
            var input = Windows.LastInputTime();
            var frame = new HammerFrame(process, () => BrushCycle.Require(input == Windows.LastInputTime(), "Desktop input detected."));
            foreach (var (fromHammer, offset) in new[] { (false, 0), (false, 1), (true, 0), (true, 1), (true, -1) })
            {
                var id = Guid.NewGuid().ToString("N")[..12];
                var folder = Directory.CreateDirectory(Path.Combine("artifacts", "live", id)).FullName;
                var path = Path.Combine(folder, $"tower_base_{id}.vmf");
                if (fromHammer) File.Copy(saved, path, false); else Vmf.Create(path, Room.Demo());
                var info = RoomInspection.Verify(File.ReadAllText(path));
                var hash = BuildRecord.Fingerprint(path);
                if (fromHammer && hash != original) throw new IOException("Saved map changed.");
                var backup = Path.Combine(folder, "01-before.vmf");
                File.Copy(path, backup, false);
                using var journal = new FileStream(Path.Combine(folder, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                void Record(string line)
                {
                    report(line);
                    journal.Write(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { id, line }));
                    journal.WriteByte(10);
                    journal.Flush(true);
                }
                void Check()
                {
                    if (BuildRecord.Fingerprint(path) != hash || BuildRecord.Fingerprint(backup) != hash) throw new IOException("Diagnostic VMF changed.");
                    frame.Guard();
                }
                Check();
                frame.Open(path);
                Record($"{id}  revision {info.MapVersion}  query={info.MapVersion + offset}  {frame.ActiveView()}");
                if (frame.Statistics() != Construction.Expected(Room.Demo()) || frame.History().CanUndo) throw new IOException("Unexpected diagnostic room.");
                var reply = StockHammer.ExchangeFixture(editor.Pid, path, info.MapVersion, info.MapVersion + offset, Check);
                Record(reply.ToString());
                Check();
                if (!reply.Completed)
                    throw new IOException("Session unavailable or uncertain. No further requests.");
            }
        }
        finally { lease.ReleaseMutex(); }
    }
}
