using Tower.Core;
using Tower.Mapping;

namespace Tower.Desktop;

public partial class Workspace
{
    private async Task ExerciseOffline()
    {
        if (Offline.IsChecked != true) throw new InvalidOperationException("Expected background mode on startup.");
        Mode.SelectedItem = Access.Autonomous;
        Provider.SelectedIndex = 2;
        if (!Personal || Reply.Visibility != System.Windows.Visibility.Visible || Send.Content.ToString() != "Review reply")
            throw new InvalidOperationException("Missing assistant controls.");
        Reply.Text = """{"request":"Build eight connected rooms in a loop with windows and cool lights"}""";
        await SendRequest();
        if (plan.Layout != "XXX/X-X/XXX" || !Diagram.Overhead || !ready || source != null || !Build.IsEnabled)
            throw new InvalidOperationException("External proposal started automatically or preview failed.");
        ChangeProjection(this, new());
        if (Diagram.Overhead) throw new InvalidOperationException("Cutaway unavailable.");
        ChangeProjection(this, new());
        Reply.Text = """{"request":"Build a room","approve":true}""";
        await SendRequest();
        if (Build.IsEnabled || ready || source != null) throw new InvalidOperationException("Invalid proposal accepted.");
        Reply.Text = """{"layout":"XXX/X-X/XXX","height":256,"windows":true,"doorWidth":160,"doorHeight":144,"walls":"concrete","lighting":"cool"}""";
        await SendRequest();
        if (!ready || source != null || plan.DoorWidth != 160) throw new InvalidOperationException("Expected review.");
        Mode.SelectedItem = Access.ReadOnly;
        if (Build.IsEnabled) throw new InvalidOperationException("Read only failed.");
        Mode.SelectedItem = Access.Assisted;
        var pending = Construct(true, false);
        if (!Reply.IsEnabled || Send.IsEnabled) throw new InvalidOperationException("Unexpected draft controls.");
        Reply.Text = "Next draft";
        await pending;
        if (Reply.Text != "Next draft" || source?.Action != "Generated" || source.Stage != 4 ||
            source.Plan.At(4).Brushes.Count != 144)
            throw new InvalidOperationException("Background plan or reply was lost.");
        Console.WriteLine("Local review, refusal, projection, approval and background build passed. " + source.Id);
        Provider.SelectedIndex = 0;
        NewChat(this, new());
        Prompt.Text = "Build space foundry 896x640x384 then attach offices 512x448x256 east of foundry then attach archive 384x384x224 east of offices then give foundry metal walls then give offices cool lighting";
        await SendRequest();
        if (!ready || plan.Design?.Focus != "offices") throw new InvalidOperationException("Named design missing.");
        await Construct(true, false);
        var built = source ?? throw new InvalidOperationException("Design generation failed.");
        Mode.SelectedItem = Access.Autonomous;
        Prompt.Text = "give it neutral lighting";
        await SendRequest();
        if (revisionBase != built || !ready || source != null || !Sequence.Text.Contains("1 changed"))
            throw new InvalidOperationException("Revision preview missing.");
        await Construct(true, false);
        if (source?.RevisionOf != built.Id) throw new InvalidOperationException("Revision lineage lost.");
        var revised = source;
        NewChat(this, new());
        Records.SelectedItem = Records.Items.Cast<Choice>().Single(c => c.Id == revised.Id);
        ReviewRecord(this, new());
        Prompt.Text = "attach archive 384x384x224 west of offices";
        await SendRequest();
        if (Build.IsEnabled || source != revised) throw new InvalidOperationException("Duplicate name accepted or previous version lost.");
        Prompt.Text = "Move it to the opposite side";
        await SendRequest();
        if (!ready || revisionBase != revised || plan.Design?.Place()[2].X != -1152)
            throw new InvalidOperationException("Reopened branch move failed.");
        await Construct(true, false);
        if (source?.RevisionOf != revised.Id) throw new InvalidOperationException("Branch move failed.");
        Console.WriteLine($"Design {built.Id} → {revised.Id} → {source.Id}");
        Mode.SelectedItem = Access.Assisted;
        NewChat(this, new());
        Offline.IsChecked = false;
        Prompt.Text = "Build space yard 1024x896x384 then attach lodge 512x448x256 east of yard then give yard daylight then set terrain in yard to 56";
        await SendRequest();
        if (!ready || !Build.IsEnabled || Offline.IsChecked != true || Offline.IsEnabled || Resume.IsEnabled || Capture.IsEnabled)
            throw new InvalidOperationException("Outdoor build controls did not stay offline.");
        await Construct(true, false);
        if (source?.Action != "Generated" || !source.Plan.BackgroundOnly() || Resume.IsEnabled || Capture.IsEnabled)
            throw new InvalidOperationException("Outdoor snapshot did not stay offline.");
        var yard = source;
        Prompt.Text = "subdivide terrain in yard then set sun to azimuth 225 elevation 35";
        await SendRequest();
        if (!ready || revisionBase != yard || !plan.Design!.Spaces[0].Tiled || Offline.IsEnabled ||
            plan.Design.Sun != new SunDirection(225, 35) || Capture.IsEnabled)
            throw new InvalidOperationException("Outdoor revision controls failed.");
        await Construct(true, false);
        if (source?.RevisionOf != yard.Id || source.Plan.At(3).Brushes.Count(b => b.Terrain != null) != 4)
            throw new InvalidOperationException("Tiled courtyard was not saved.");
        NewChat(this, new());
        Prompt.Text = "Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store";
        await SendRequest();
        await Construct(true, false);
        var before = source ?? throw new InvalidOperationException("Missing loop base.");
        Mode.SelectedItem = Access.Autonomous;
        Prompt.Text = "Rename workshop to lab then connect it to yard with a 160-unit passage";
        await SendRequest();
        if (revisionBase != before || source != null || !ready || !Sequence.Text.Contains("4 added") || Offline.IsEnabled)
            throw new InvalidOperationException("Passage approval preview failed.");
        Prompt.Text = "changes";
        await SendRequest();
        if (!ready || revisionBase != before || source != null || !Build.IsEnabled)
            throw new InvalidOperationException("Change inspection lost the revision or skipped approval.");
        Prompt.Text = "Route from lab to yard";
        await SendRequest();
        if (!ready || Diagram.Highlight?.Length != 704 || !Diagram.Overhead || revisionBase != before || source != null)
            throw new InvalidOperationException("Route preview changed the proposed edit.");
        await Construct(true, false);
        var loop = source ?? throw new InvalidOperationException("Missing loop revision.");
        Prompt.Text = "remove space lab";
        await SendRequest();
        if (ready || source != loop) throw new InvalidOperationException("Removal lost a passage.");
        Prompt.Text = "close passage between yard and lab then remove space it";
        await SendRequest();
        if (!ready || Diagram.Highlight != null || plan.Design?.Focus != "store" || revisionBase != loop)
            throw new InvalidOperationException("Stale route or removal preview.");
        await Construct(true, false);
        if (source?.RevisionOf != loop.Id || source.Plan.Design?.LastId != 4 || source.Plan.Design.Spaces.Count != 3)
            throw new InvalidOperationException("Removal lineage lost.");
    }

    // Explicit developer exercise. Uses a dedicated PID and new documents only.
    private async Task ExerciseModes()
    {
        static void Check(bool valid, string note)
        {
            if (!valid) throw new InvalidOperationException(note);
            Console.WriteLine(note + " passed.");
        }
        Mode.SelectedItem = Access.ReadOnly;
        Prompt.Text = "Build a 768 by 640 by 320 concrete hall with a doorway and stairs";
        await SendRequest();
        Check(ready && !Build.IsEnabled && source == null, "Read-only preview");
        Mode.SelectedItem = Access.Restricted;
        await Construct(true, false);
        Check(source == null && Activity.Text.StartsWith("Stopped"), "Restricted size refusal");
        Prompt.Text = "Make it 512 by 512 by 256 with no pillars and two windows";
        await SendRequest();
        Check(plan == new RoomPlan(Partition: true, Windows: true, Gallery: true) && Build.IsEnabled, "Restricted redirect");
        Offline.IsChecked = true;
        Buttons();
        var pending = Construct(true, false);
        Check(Prompt.IsEnabled && !Send.IsEnabled && !pending.IsCompleted, "Typing while generating");
        Prompt.Text = "A draft for later";
        await pending;
        Check(Prompt.Text == "A draft for later" && source?.Action == "Generated", "Background result and draft retention");
        var initial = source!;
        await Construct(true, true, true);
        Check(source?.Parent == initial.Id && source.Action == "Captured" && Camera.Source != null, "Restricted camera copy");
        Console.WriteLine("Image run " + source!.Id);
        Offline.IsChecked = false;
        Mode.SelectedItem = Access.Autonomous;
        RecordPanes.IsChecked = true;
        Undo.IsChecked = true;
        Prompt.Text = "Make a single room, 512 by 512 by 256 with no stairs and no pillars";
        await SendRequest();
        Check(plan == new RoomPlan() && source?.Action == "Undone" && Camera.Source != null, "Autonomous prompt, live camera and grouped Undo");
        Console.WriteLine("Live run " + source!.Id);
    }
}
