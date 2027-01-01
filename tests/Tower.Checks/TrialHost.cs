using Tower.Hammer;

// Scripted observations from Hammer, with independent fault injection around native operations.
internal sealed class TrialHost : IBrushHost
{
    private Part staged;
    private bool marker, lamp, undone;
    internal List<string> Events { get; } = [];
    internal List<bool> Saves { get; } = [];
    internal int UndoCalls { get; private set; }
    internal int Pastes { get; private set; }
    internal bool Interrupted { get; set; }
    internal bool LoseUndoReply { get; init; }
    internal bool LosePasteReply { get; init; }
    internal Action<string> OnRecord { get; init; } = _ => { };
    internal Action<string, object?>? WriteEvent { get; init; }
    internal Func<Observation, int, Observation>? ObserveOverride { get; init; }
    internal Func<Selection, int, Selection>? SelectionOverride { get; init; }
    private int observations, selections;

    public void Guard()
    {
        if (Interrupted) throw new InvalidOperationException("Editor changed.");
    }

    public void OpenRoom() { }
    public void Stage(Part part) => staged = part;

    public void Paste()
    {
        Pastes++;
        if (staged == Part.Marker) marker = true;
        else lamp = true;
        if (LosePasteReply) throw new IOException("Unknown paste outcome.");
    }

    public void Review() { }

    public void Undo()
    {
        UndoCalls++;
        lamp = false;
        undone = true;
        if (LoseUndoReply) throw new IOException("Unknown undo outcome.");
    }

    public Selection Selection(Part part)
    {
        var selection = part == Part.Marker
            ? new Selection("solid with 6 faces (#56)", "32w 32l 16h @(-112 112 8)")
            : new Selection("solid with 6 faces (#58)   [dist: 322.0]", "128w 32l 4h @(0 0 254)");
        return SelectionOverride?.Invoke(selection, ++selections) ?? selection;
    }

    public Observation Observe()
    {
        int count = 6 + (marker ? 1 : 0) + (lamp ? 1 : 0);
        var stats = new MapStats(count, count * 6, 3, 0, 3 + (marker ? 1 : 0) + (lamp ? 2 : 0), marker, lamp);
        var history = new History(marker || lamp ? "Undo Paste" : "Can't Undo", marker || lamp,
            undone ? "Redo Paste" : "Can't Redo", undone);
        var sample = new Observation(stats, history);
        return ObserveOverride?.Invoke(sample, ++observations) ?? sample;
    }

    public void SaveAndVerify(bool inserted) => Saves.Add(inserted);
    public void Record(string step, object? detail)
    {
        Events.Add(step);
        WriteEvent?.Invoke(step, detail);
        OnRecord(step);
    }
}
