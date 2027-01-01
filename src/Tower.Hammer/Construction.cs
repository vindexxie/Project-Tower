using System.Diagnostics;
using System.Text.Json;
using Tower.Mapping;
using static Tower.Hammer.BrushCycle;
using static Tower.Hammer.BuildRecord;

namespace Tower.Hammer;

public enum Finish { Keep, UndoLast, Save, OpenOnly, CaptureCopy }
public sealed record BuildUpdate(BuildRecord State, string Event, string Note);

public static class Construction
{
    public static BuildRecord Revise(BuildRecord prior, RoomPlan next, CancellationToken token, Action<BuildUpdate> notify)
    {
        token.ThrowIfCancellationRequested();
        var patch = MapChange.Between(prior.Plan, next);
        var result = BuildRecord.Revise(prior, next, patch, token);
        notify(new(result, "Generated", patch.Summary));
        return result;
    }

    // The background path has no editor reference, clipboard access or desktop input dependency.
    public static BuildRecord Generate(RoomPlan plan, CancellationToken token, Action<BuildUpdate> notify,
        BuildRecord? parent = null, int previewMs = 0)
    {
        token.ThrowIfCancellationRequested();
        Require(previewMs is >= 0 and <= 2000 && !plan.Marker, "Invalid background settings.");
        var batches = plan.Batches();
        var state = Begin(plan, parent);
        using var journal = new FileStream(Path.Combine(state.Folder, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        void Publish()
        {
            var info = RoomInspection.Verify(File.ReadAllText(state.Snapshot), plan.At(state.Stage));
            var update = new BuildUpdate(state, state.Action, $"{batches[state.Stage].Name} • {info.Solids} brushes on disk");
            journal.Write(JsonSerializer.SerializeToUtf8Bytes(update));
            journal.WriteByte(10); journal.Flush(true);
            notify(update);
        }
        Publish();
        while (state.Stage < batches.Count - 1)
        {
            token.WaitHandle.WaitOne(previewMs);
            token.ThrowIfCancellationRequested();
            Require(Read(state.Id) == state, "Staged geometry changed.");
            state = state.Write("Assembled", state.Stage + 1);
            Publish();
        }
        token.ThrowIfCancellationRequested();
        Require(Read(state.Id) == state, "Completed geometry changed.");
        state = state.Write("Generated");
        Publish();
        return state;
    }

    internal static MapStats Expected(Map map)
    {
        var materials = map.Brushes.SelectMany(b => b.Faces).Select(f => f.Material).ToHashSet();
        return new(map.Brushes.Count, map.Brushes.Count * 6, map.Entities.Count, 0, materials.Count,
            materials.Contains(RoomPlan.Tile), materials.Contains(RoomPlan.Fluorescent));
    }

    public static BuildRecord Run(LabEditor editor, RoomPlan plan, Finish finish, CancellationToken token,
        Action<BuildUpdate> notify, BuildRecord? parent = null, int delay = 1500, bool captureStages = false)
    {
        var batches = plan.Batches();
        Require(Enum.IsDefined(finish) && delay is >= 0 and <= 10000, "Unsupported build settings.");
        Require(!plan.BackgroundOnly(), "Terrain and sky lighting currently require a background build.");
        Require(finish != Finish.CaptureCopy || parent != null, "Capture needs a confirmed checkpoint.");
        Require(!plan.Marker || finish != Finish.Save, "Test markers must stay unsaved.");
        Require(finish != Finish.UndoLast || (parent?.Stage ?? 0) < batches.Count - 1, "No new paste to undo.");
        token.ThrowIfCancellationRequested();
        using var process = Process.GetProcessById(editor.Pid);
        LiveTrial.Validate(editor.GameRoot, process);
        using var lease = new Mutex(false, $"Local\\Tower.BrushTrial.{editor.Pid}");
        try { Require(lease.WaitOne(0), "Another Tower writer is active."); }
        catch (AbandonedMutexException) { throw new IOException("Inspect the interrupted session before a fresh run."); }
        try
        {
            uint input = Windows.LastInputTime(), clipboard = Windows.GetClipboardSequenceNumber();
            Require(clipboard != 0, "Clipboard state unavailable.");
            var state = Begin(plan, parent);
            string PathFor(string name) => Path.Combine(state.Folder, name);
            using var journal = new FileStream(PathFor("events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            void Report(string step, string note)
            {
                journal.Write(JsonSerializer.SerializeToUtf8Bytes(new { utc = DateTimeOffset.UtcNow, step, note, state }));
                journal.WriteByte(10);
                journal.Flush(true);
                notify(new(state, step, note));
            }
            void Mark(string action, int? stage = null)
            {
                state = state.Write(action, stage);
                Report(action, batches[state.Stage].Name);
            }
            Report("Prepared", "Checkpoint on disk");
            var paths = new Dictionary<string, string>();
            void Interrupt()
            {
                token.ThrowIfCancellationRequested();
                Require(!File.Exists(PathFor("STOP")), "Stop requested.");
                Require(input == Windows.LastInputTime(), "Desktop input detected. Build stopped.");
                Require(clipboard == Windows.GetClipboardSequenceNumber(), "Clipboard changed.");
            }
            var frame = new HammerFrame(process, Interrupt);
            void Guard()
            {
                foreach (var (path, hash) in paths) Require(Fingerprint(path) == hash, "A working file changed.");
                Require(Read(state.Id) == state, "Recovery state changed.");
                frame.Guard();
            }
            string Create(string role, Map map)
            {
                string path = Path.GetFullPath(PathFor($"tower_{role}_{state.Id}.vmf"));
                Vmf.Create(path, map);
                paths.Add(path, Fingerprint(path));
                return path;
            }
            void Wait()
            {
                for (int left = delay; left > 0; left -= 100)
                {
                    token.WaitHandle.WaitOne(Math.Min(left, 100));
                    frame.Guard();
                }
                Guard();
            }
            History Inspect(Map map)
            {
                Guard();
                var stats = frame.Statistics();
                Report("Observed", stats.ToString());
                Require(stats == Expected(map), "Unexpected material or object counts.");
                var history = frame.History();
                Guard();
                return history;
            }
            Selection SelectedBatch(Batch batch)
            {
                var observed = frame.StableSelection(s => s.Bounds == batch.Bounds && s.Object.Length > 0);
                Report("Selection", observed.ToString());
                if (batch.Brushes.Count == 1) Selected(observed, Part.Marker);
                else Require(observed.Object == $"{batch.Brushes.Count} objects selected.", "Unrecognized multiple selection.");
                return observed;
            }
            void Capture(string file)
            {
                Guard();
                token.WaitHandle.WaitOne(250);
                Guard();
                var (pixels, pane) = frame.Capture();
                Guard();
                using (var output = new FileStream(PathFor(file), FileMode.CreateNew, FileAccess.Write))
                {
                    output.Write(pixels);
                    output.Flush(true);
                }
                Report("Pane", file);
            }
            try
            {
                string path = Create("base", plan.At(state.Stage));
                Require(paths[path] == state.Hash, "Room differs from its checkpoint.");
                Mark("Opening");
                Guard();
                var target = frame.Open(path);
                Report("View", frame.ActiveView());
                var current = Inspect(plan.At(state.Stage));
                Require(!current.CanUndo && !current.CanRedo, "Fresh map already has edit history.");
                Mark("Opened");
                if (finish == Finish.CaptureCopy)
                {
                    Capture("pane.bmp");
                    Mark("Captured");
                    return state;
                }
                if (finish == Finish.OpenOnly) return state;
                if (captureStages) Capture($"stage-{state.Stage}.bmp");
                while (state.Stage + 1 < batches.Count)
                {
                    Guard();
                    int index = state.Stage + 1;
                    var batch = batches[index];
                    var donor = new Map(batch.Brushes, []);
                    string source = Create($"set{index}", donor);
                    Wait();
                    Mark("Staging");
                    Guard();
                    frame.Open(source);
                    Inspect(donor);
                    frame.SelectAll();
                    SelectedBatch(batch);
                    Guard();
                    frame.Copy();
                    Guard();
                    frame.Activate(target);
                    var prior = Inspect(plan.At(state.Stage));
                    Require(current == prior, "Prior history changed.");
                    Mark("Pasting");
                    Guard();
                    frame.Paste();
                    Report("Paste returned", batch.Name);
                    var selected = SelectedBatch(batch);
                    Report("Destination view", frame.ActiveView());
                    current = Inspect(plan.At(index));
                    Require(current.CanUndo && !current.CanRedo && current.Undo is "Undo Paste" or "Undo Paste Special",
                        "Unexpected paste history.");
                    Mark("Confirmed", index);
                    if (captureStages) Capture($"stage-{index}.bmp");
                    if (index == batches.Count - 1 && finish == Finish.UndoLast)
                    {
                        Wait();
                        Require(current == Inspect(plan.At(index)) && SelectedBatch(batch) == selected, "Undo target changed.");
                        Mark("Undoing");
                        Guard();
                        frame.Undo();
                        var after = Inspect(plan.At(index - 1));
                        Require(after == (prior with { CanRedo = true, Redo = current.Undo.Replace("Undo", "Redo") }),
                            "Unexpected history after native undo.");
                        Mark("Undone", index - 1);
                        if (captureStages) Capture("undo.bmp");
                        return state;
                    }
                }
                if (finish == Finish.Save)
                {
                    Require(current.CanUndo, "Nothing new to save.");
                    string backup = Path.ChangeExtension(path, ".vmx");
                    Require(!File.Exists(backup) && current == Inspect(plan.At(state.Stage)), "Unexpected save context.");
                    Mark("Saving");
                    Guard();
                    frame.Save();
                    frame.Guard();
                    Require(Fingerprint(backup) == paths[path], "Previous VMF not backed up.");
                    var bytes = File.ReadAllBytes(path);
                    var info = RoomInspection.Verify(System.Text.Encoding.UTF8.GetString(bytes), plan.At(state.Stage));
                    paths[path] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                    Guard();
                    File.Copy(path, PathFor("hammer.vmf"), false);
                    Require(Fingerprint(PathFor("hammer.vmf")) == paths[path], "Saved copy mismatch.");
                    Report("Geometry verified", info.ToString());
                    Mark("Saved");
                }
                else Mark("Complete");
                return state;
            }
            catch (Exception e)
            {
                Report("Stopped", e.Message);
                throw;
            }
        }
        finally { lease.ReleaseMutex(); }
    }
}
