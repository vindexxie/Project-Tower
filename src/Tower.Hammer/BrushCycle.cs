using System.Text.RegularExpressions;

namespace Tower.Hammer;

public enum TrialMode { InMemory, Checkpoints, PreservePriorEdit }

internal enum Part { Room, Lamp, Marker }

internal record MapStats(int Solids, int Faces, int Points, int BrushEntities, int Materials, bool Marker = false, bool Lamp = false);
internal record Selection(string Object, string Bounds);
internal record History(string Undo, bool CanUndo, string Redo, bool CanRedo);
internal record Observation(MapStats Stats, History History);

internal interface IBrushHost
{
    void Guard();
    void OpenRoom();
    void Stage(Part part);
    void Paste();
    Selection Selection(Part part);
    Observation Observe();
    void SaveAndVerify(bool inserted);
    void Review();
    void Undo();
    void Record(string step, object? detail = null);
}

// A single bounded trial. An exception stops the sequence, never a compensating undo.
internal static class BrushCycle
{
    internal const string MarkerMaterial = "TILE/TILEFLOOR001A";
    internal const string LampMaterial = "LIGHTS/FLUORESCENTWHITE001A";
    internal const string LampSize = "128w 32l 4h @(0 0 254)";
    internal const string MarkerSize = "32w 32l 16h @(-112 112 8)";

    internal static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static int Selected(Selection selection, Part part)
    {
        var match = Regex.Match(selection.Object, @"^solid with 6 faces \(#(\d+)\)(?:\s+\[dist: [\d.]+\])?$");
        Require(match.Success && selection.Bounds == (part == Part.Marker ? MarkerSize : LampSize),
            $"Unexpected selected brush or coordinates: {selection}.");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static void Run(IBrushHost host, TrialMode mode, CancellationToken cancellation)
    {
        void Ready()
        {
            cancellation.ThrowIfCancellationRequested();
            host.Guard();
        }

        void Change(string name, Action operation)
        {
            Ready();
            host.Record(name + ".started");
            Ready();
            operation();
            Ready();
            host.Record(name + ".completed");
        }

        Observation Inspect(string stage, MapStats expected)
        {
            Ready();
            var state = host.Observe();
            host.Record(stage, state);
            Ready();
            Require(state.Stats == expected, $"Unexpected live map counts during {stage}.");
            return state;
        }

        var original = new MapStats(6, 36, 3, 0, 3);
        Change("open-room", host.OpenRoom);
        var empty = Inspect("original", original);
        Require(!empty.History.CanUndo && !empty.History.CanRedo, "Fresh map already has edit history.");
        int? priorId = null;
        if (mode == TrialMode.PreservePriorEdit)
        {
            Change("stage-marker", () => host.Stage(Part.Marker));
            Change("insert-marker", host.Paste);
            var marker = host.Selection(Part.Marker);
            priorId = Selected(marker, Part.Marker);
            host.Record("marker-selected", marker);
            original = original with { Solids = 7, Faces = 42, Materials = 4, Marker = true };
            var prior = Inspect("unsaved-marker", original);
            Require(prior.History.CanUndo && !prior.History.CanRedo, "Missing prior edit history.");
        }

        Change("stage-lamp", () => host.Stage(Part.Lamp));
        var before = Inspect("before", original);
        Require(before.History.CanUndo == priorId.HasValue && !before.History.CanRedo, "Unexpected prior edit.");
        Change("insert-lamp", host.Paste);
        var selected = host.Selection(Part.Lamp);
        int id = Selected(selected, Part.Lamp);
        Require(id != priorId && id > 2, "Invalid destination object ID.");
        host.Record("lamp-selected", selected);
        var withLamp = original with { Solids = original.Solids + 1, Faces = original.Faces + 6, Materials = original.Materials + 2, Lamp = true };
        var inserted = Inspect("inserted", withLamp);
        Require(inserted.History.CanUndo && !inserted.History.CanRedo &&
            inserted.History.Undo is "Undo Paste" or "Undo Paste Special", "Newest history entry is not the expected paste.");
        if (mode == TrialMode.Checkpoints)
            Change("checkpoint-inserted", () => host.SaveAndVerify(true));

        host.Review();
        var current = Inspect("pre-undo", withLamp);
        Require(current.History == inserted.History && Selected(host.Selection(Part.Lamp), Part.Lamp) == id,
            "History or selected brush changed. Undo refused.");
        Change("undo-lamp", host.Undo);
        var after = Inspect("undone", original);
        Require(after.History.CanRedo && after.History.Redo == inserted.History.Undo.Replace("Undo", "Redo") &&
            after.History.CanUndo == before.History.CanUndo && after.History.Undo == before.History.Undo,
            "Unexpected undo stack after undo.");
        if (mode == TrialMode.Checkpoints)
            Change("checkpoint-undone", () => host.SaveAndVerify(false));
        Ready();
        host.Record("verified", new { mode = mode.ToString(), pastedId = id, priorUnsavedId = priorId });
    }
}
