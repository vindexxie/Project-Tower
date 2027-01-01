using System.Globalization;
using System.Numerics;
using Tower.Checks;
using Tower.Core;
using System.Text.Json;
using Tower.Hammer;
using Tower.Mapping;

if (args is ["--codex-local"]) return await CodexLoop.Run();

int count = 0, failed = 0;
void Test(string name, Action body)
{
    count++;
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception e) { failed++; Console.Error.WriteLine($"FAIL {name} — {e}"); }
}

static void Check(bool condition)
{
    if (!condition) throw new Exception("Assertion failed.");
}

static void Throws<T>(Action body) where T : Exception
{
    try { body(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

var room = Room.Demo();
var vmf = Vmf.Serialize(room);
Test("Six touching walls cover the shell with a clear interior", () =>
{
    var shell = Room.Shell(512, 512, 256, 16);
    var air = new Brush(new(-256, -256, 0), new(256, 256, 256), "TEST");
    Check(shell.Count == 6);
    long total = 0;
    foreach (var b in shell)
    {
        Check(!b.Overlaps(air));
        Check(b.Min.X >= -272 && b.Min.Y >= -272 && b.Min.Z >= -16);
        Check(b.Max.X <= 272 && b.Max.Y <= 272 && b.Max.Z <= 272);
        total += (long)(b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y) * (b.Max.Z - b.Min.Z);
    }
    Check(total == 544L * 544 * 288 - 512L * 512 * 256);
    for (int i = 0; i < room.Brushes.Count; i++)
        Check(!room.Brushes.Skip(i + 1).Any(room.Brushes[i].Overlaps));
});
Test("Each brush defines six distinct outward-facing planes", () =>
{
    static Vector3 V(Point p) => new(p.X, p.Y, p.Z);
    foreach (var b in room.Brushes)
    {
        var center = (V(b.Min) + V(b.Max)) / 2;
        var normals = new HashSet<Vector3>();
        foreach (var f in b.Faces)
        {
            var normal = Vector3.Cross(V(f.A) - V(f.B), V(f.C) - V(f.B));
            Check(Vector3.Dot(normal, V(f.B) - center) > 0);
            Check(normals.Add(Vector3.Normalize(normal)));
        }
        Check(normals.Count == 6);
    }
});
Test("Invalid dimensions and out-of-grid bounds are refused", () =>
{
    Throws<ArgumentException>(() => Room.Shell(511, 512, 256, 16));
    Throws<ArgumentException>(() => Room.Shell(512, 512, 256, 0));
    Throws<ArgumentException>(() => Room.Shell(512, 512, 16384, 16));
    Throws<ArgumentException>(() => new Brush(default, default, "test"));
});
Test("The fixture has the intended center, extent and underside", () =>
{
    var lamp = Room.Fixture();
    Check(lamp.Min == new Point(-64, -16, 252) && lamp.Max == new Point(64, 16, 256));
    var panel = lamp.Faces.Single(s => s.Material.StartsWith("LIGHTS/", StringComparison.Ordinal));
    Check(panel.A.Z == 252 && panel.B.Z == 252 && panel.C.Z == 252);
});
Test("Spawn clearance, crate placement and light are separate", () =>
{
    var clearance = new Brush(new(-160, -144, 8), new(-128, -112, 80), "TEST");
    var crateZone = new Brush(new(56, 8, 0), new(136, 88, 64), "TEST");
    Check(room.Entities.Single(e => e.ClassName == "info_player_start").Origin == new Point(-144, -128, 8));
    Check(room.Entities.Single(e => e.ClassName == "prop_physics").Origin == new Point(96, 48, 24));
    Check(room.Entities.Single(e => e.ClassName == "light").Origin == new Point(0, 0, 224));
    Check(!clearance.Overlaps(crateZone) && !room.Brushes.Any(b => b.Overlaps(clearance) || b.Overlaps(crateZone)));
});
Test("VMF output is deterministic across cultures and verifies", () =>
{
    var previous = CultureInfo.CurrentCulture;
    try
    {
        CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
        Check(Vmf.Serialize(Room.Demo()) == vmf);
        Check(RoomInspection.Verify(vmf) == new RoomInspection(1, 7, 42, 3));
    }
    finally { CultureInfo.CurrentCulture = previous; }
});
Test("Malformed, duplicated, incomplete and moved fixtures fail verification", () =>
{
    foreach (var bad in new[] { vmf[..^4], vmf.Replace("\"id\" \"3\"", "\"id\" \"4\""),
        Vmf.Serialize(Room.Demo(false)), vmf.Replace("96 48 24", "96 48 224"),
        vmf.Replace("(-64 -16 252)", "(-64 -16 251)"), vmf.Replace("FLUORESCENT", "UNKNOWN") })
        Throws<InvalidDataException>(() => RoomInspection.Verify(bad));
});
Test("Writer rejects embedded VMF syntax", () =>
{
    Throws<ArgumentException>(() => Vmf.Serialize(new([new(default, new(1, 1, 1), "bad\"\n}")], [])));
});
Test("Create never replaces an existing file", () =>
{
    var path = Path.GetTempFileName();
    try
    {
        File.WriteAllText(path, "preserve");
        Throws<IOException>(() => Vmf.Create(path, room));
        Check(File.ReadAllText(path) == "preserve");
    }
    finally { File.Delete(path); }
});
Test("Truncated or empty BSP data cannot pass", () =>
{
    Throws<InvalidDataException>(() => BspInspection.Verify([1, 2, 3], 1));
    var empty = new byte[1036];
    "VBSP"u8.CopyTo(empty);
    empty[4] = 20;
    empty[1032] = 1;
    Throws<InvalidDataException>(() => BspInspection.Verify(empty, 1));
});
Test("Target checks include the full path, editor executable, view and endpoint", () =>
{
    string path = Path.GetFullPath("tower_base_012345abcdef.vmf"), exe = Path.GetFullPath("hammer.exe");
    var p = new Probe(40, exe, $"Hammer (Garry's Mod) - {path} - Textured Shaded", 1, true);
    Check(StockHammer.IsLabTarget(p, exe, path));
    Check(!StockHammer.IsLabTarget(p with { EndpointCount = 2 }, exe, path));
    Check(!StockHammer.IsLabTarget(p with { Responding = false }, exe, path));
    Check(!StockHammer.IsLabTarget(p, exe + ".bak", path));
    Check(!StockHammer.IsLabTarget(p, exe, Path.GetFullPath(Path.Combine("elsewhere", Path.GetFileName(path)))));
    Check(!StockHammer.IsLabTarget(p with { WindowTitle = p.WindowTitle + "*" }, exe, path));
    Check(!StockHammer.IsLabTarget(p, exe, path.Replace("tower_base", "personal")));
});
Test("Session uses only begin, version and end, in order", () =>
{
    var commands = new List<string>();
    var result = StockHammer.RunSession("room", cmd => { commands.Add(cmd); return Reply.Accepted; });
    Check(result.Completed && result.Version == VersionSignal.Nonzero);
    Check(commands.SequenceEqual(["session_begin room 1", "map_check_version room 1", "session_end"]));
});
Test("A rejected or uncertain begin never ends a different session", () =>
{
    foreach (var reply in new[] { Reply.Rejected, Reply.Unknown })
    {
        int sent = 0;
        var result = StockHammer.RunSession("room", _ => { sent++; return reply; });
        Check(!result.Completed && sent == 1 && result.End == Reply.NotSent);
    }
});
Test("Zero version reply and exceptions still close our accepted session", () =>
{
    var result = StockHammer.RunSession("room", cmd => cmd.StartsWith("map_") ? Reply.Rejected : Reply.Accepted);
    Check(result.Completed && result.Version == VersionSignal.Zero && result.End == Reply.Accepted);
    var commands = new List<string>();
    Throws<IOException>(() => StockHammer.RunSession("room", cmd =>
    {
        commands.Add(cmd);
        if (commands.Count == 2) throw new IOException();
        return Reply.Accepted;
    }));
    Check(commands.Last() == "session_end");
});
Test("Unknown cleanup result never reports a successful session", () =>
    Check(!StockHammer.RunSession("room", cmd => cmd == "session_end" ? Reply.Unknown : Reply.Accepted).Completed));

Test("Live mode uses exactly one paste and undo, no saves", () =>
{
    var host = new TrialHost();
    BrushCycle.Run(host, TrialMode.InMemory, default);
    Check(host.Pastes == 1 && host.UndoCalls == 1 && host.Saves.Count == 0 && host.Events.Last() == "verified");
});
Test("A prior unsaved edit survives the cycle without a save", () =>
{
    var host = new TrialHost();
    BrushCycle.Run(host, TrialMode.PreservePriorEdit, default);
    Check(host.Pastes == 2 && host.UndoCalls == 1 && host.Saves.Count == 0);
    Check(host.Observe().Stats is { Marker: true, Lamp: false, Solids: 7 });
});
Test("Only checkpoint mode requests the two isolated saves", () =>
{
    var host = new TrialHost();
    BrushCycle.Run(host, TrialMode.Checkpoints, default);
    Check(host.Saves.SequenceEqual([true, false]) && host.UndoCalls == 1);
});
Test("Cancellation after paste never triggers an automatic undo", () =>
{
    using var cancellation = new CancellationTokenSource();
    var host = new TrialHost { OnRecord = step => { if (step == "inserted") cancellation.Cancel(); } };
    Throws<OperationCanceledException>(() => BrushCycle.Run(host, TrialMode.Checkpoints, cancellation.Token));
    Check(host.UndoCalls == 0 && host.Saves.Count == 0 && !host.Events.Contains("verified"));
});
Test("A guard change at the last command boundary stops the write", () =>
{
    foreach (string boundary in new[] { "insert-lamp.started", "undo-lamp.started" })
    {
        TrialHost? host = null;
        host = new TrialHost { OnRecord = step => { if (step == boundary) host!.Interrupted = true; } };
        Throws<InvalidOperationException>(() => BrushCycle.Run(host, TrialMode.InMemory, default));
        Check(host.UndoCalls == 0 && host.Pastes == (boundary == "insert-lamp.started" ? 0 : 1));
    }
});
Test("Bad counts or missing material stop before undo", () =>
{
    var host = new TrialHost
    {
        ObserveOverride = (state, i) => i != 3 ? state :
        state with { Stats = state.Stats with { Lamp = false } }
    };
    Throws<InvalidOperationException>(() => BrushCycle.Run(host, TrialMode.Checkpoints, default));
    Check(host.UndoCalls == 0 && host.Saves.Count == 0);
});
Test("A different top undo entry is never invoked", () =>
{
    var host = new TrialHost
    {
        ObserveOverride = (state, i) => i != 4 ? state :
        state with { History = state.History with { Undo = "Undo Move" } }
    };
    Throws<InvalidOperationException>(() => BrushCycle.Run(host, TrialMode.InMemory, default));
    Check(host.UndoCalls == 0);
});
Test("Changed object ID or location blocks undo even with matching counts", () =>
{
    foreach (var changed in new[] { new Selection("solid with 6 faces (#61)", BrushCycle.LampSize),
                                   new Selection("solid with 6 faces (#58)", "128w 32l 4h @(0 0 250)") })
    {
        var host = new TrialHost { SelectionOverride = (selection, i) => i == 2 ? changed : selection };
        Throws<InvalidOperationException>(() => BrushCycle.Run(host, TrialMode.InMemory, default));
        Check(host.UndoCalls == 0);
    }
});
Test("Delivery failures never retry or compensate", () =>
{
    foreach (bool failPaste in new[] { true, false })
    {
        var host = new TrialHost { LosePasteReply = failPaste, LoseUndoReply = !failPaste };
        Throws<IOException>(() => BrushCycle.Run(host, TrialMode.InMemory, default));
        Check(host.Pastes == 1 && host.UndoCalls == (failPaste ? 0 : 1) && !host.Events.Contains("verified"));
    }
});
Test("A missing prior marker or wrong redo entry invalidates the result", () =>
{
    foreach (bool missing in new[] { true, false })
    {
        var host = new TrialHost
        {
            ObserveOverride = (state, _) => !state.History.CanRedo ? state :
            missing ? state with { Stats = state.Stats with { Marker = false } } :
            state with { History = state.History with { Redo = "Redo Move" } }
        };
        Throws<InvalidOperationException>(() => BrushCycle.Run(host, TrialMode.PreservePriorEdit, default));
        Check(host.UndoCalls == 1 && !host.Events.Contains("verified"));
    }
});
Test("The six-brush post-undo room must contain all original faces and entities", () =>
{
    string restored = Vmf.Serialize(Room.Demo(false));
    Check(RoomInspection.Verify(restored, false).Solids == 6);
    Throws<InvalidDataException>(() => RoomInspection.Verify(vmf, false));
    Throws<InvalidDataException>(() => RoomInspection.Verify(restored.Replace("0 0 224", "0 0 223"), false));
    Throws<InvalidDataException>(() => RoomInspection.Verify(restored.Replace("WALL001A", "WALL002A"), false));
});
Test("A known document rejects a different full path with a matching filename", () =>
{
    var path = Path.GetFullPath("one/test.vmf");
    Check(HammerFrame.Caption(path + " - Right", path));
    Check(!HammerFrame.Caption(Path.GetFullPath("two/test.vmf") + " - Right", path));
    Check(!HammerFrame.Caption(path + " - Right*", path));
});

Test("Empty hosts are eligible, unrelated maps and unrecorded lookalikes are excluded", () =>
{
    var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    Check(HammerFrame.Eligible(["Messages"], root));
    Check(!HammerFrame.Eligible(["user.vmf"], root));
    Check(!HammerFrame.Eligible(["tower_base_012345abcdef.vmf"], root));
    Check(!HammerFrame.Eligible([Path.GetFullPath("elsewhere/tower_base_012345abcdef.vmf")], root));
});

Test("Historical review validates the unsaved case without changing the files", () =>
{
    using var run = new TrialFiles();
    var journal = File.ReadAllBytes(run.Journal);
    Check(run.Read() is { Consistent: true, Pending: null, LastSolids: 7 });
    Check(journal.SequenceEqual(File.ReadAllBytes(run.Journal)));
    Check(File.ReadAllBytes(run.RoomFile).SequenceEqual(File.ReadAllBytes(run.Snapshot)));
});
Test("Review checks the previous VMX even when the two saves have equal revisions", () =>
{
    using var plain = new TrialFiles(TrialMode.InMemory);
    Check(plain.Read() is { Consistent: true, LastSolids: 6, LastSnapshot: "01-before.vmf" });
    using var run = new TrialFiles(TrialMode.Checkpoints);
    Check(run.Read() is { Consistent: true, LastSolids: 6, LastSnapshot: "03-undone.vmf" });
    File.Copy(run.RoomFile, run.Backup, true);
    Check(run.Read() is { Consistent: false, Disk: "Previous backup changed or missing" });
    File.Delete(run.Backup);
    Check(!run.Read().Consistent);
});
Test("Every interrupted prefix and a torn final line stay unverified", () =>
{
    using var run = new TrialFiles();
    for (int i = 1; i < run.Lines.Count; i++)
    {
        File.WriteAllLines(run.Journal, run.Lines.Take(i));
        var review = run.Read();
        Check(!review.Consistent && review.Outcome == "Incomplete");
        if (review.LastStep == "undo-lamp.started")
            Check(review is { Pending: "undo-lamp", LastSolids: 8 });
        File.AppendAllText(run.Journal, run.Lines[i][..^1]);
        Check(run.Read() == review);
    }
    run.Write();
    File.AppendAllText(run.Journal, "{");
    Check(!run.Read().Consistent);
});
Test("Stop during review leaves eight recorded solids and no undo start", () =>
{
    using var run = new TrialFiles();
    File.WriteAllLines(run.Journal, run.Lines.TakeWhile(x => !x.Contains("pre-undo"))
        .Append("""{"step":"stopped","detail":null}"""));
    Check(run.Read() is { Outcome: "Stopped", LastSolids: 8, Pending: null, Consistent: false, Undo: "No start recorded" });
});
Test("Review rejects a missing undo boundary and a contradictory marker", () =>
{
    using var run = new TrialFiles();
    File.WriteAllLines(run.Journal, run.Lines.Where(x => !x.Contains("undo-lamp.started")));
    Throws<InvalidDataException>(() => run.Read());
    File.WriteAllLines(run.Journal, run.Lines.Select(x => x.Contains("undone") ? x.Replace("\"Marker\":true", "\"Marker\":false") : x));
    Throws<InvalidDataException>(() => run.Read());
});
Test("Review detects changed room, missing room and damaged starting backup", () =>
{
    using var run = new TrialFiles();
    File.AppendAllText(run.RoomFile, " ");
    Check(!run.Read().Consistent);
    File.Delete(run.RoomFile);
    Check(!run.Read().Consistent);
    File.AppendAllText(run.Snapshot, " ");
    Throws<InvalidDataException>(() => run.Read());
});
Test("Review rejects paths, journal-directed filenames and an active writer", () =>
{
    Throws<ArgumentException>(() => TrialReview.Read("../012345abcdef"));
    using var run = new TrialFiles();
    using (var writer = File.Open(run.Journal, FileMode.Open, FileAccess.Write, FileShare.Read))
        Throws<IOException>(() => run.Read());
    File.WriteAllLines(run.Journal, run.Lines.Select(x => x.Replace("01-before.vmf", "../other.vmf")));
    Throws<InvalidDataException>(() => run.Read());
});

Test("Batch geometry matches the original room and valid stages never overlap", () =>
{
    var plan = new RoomPlan();
    Check(RoomInspection.Verify(Vmf.Serialize(plan.At(2))).Solids == 7);
    Check(plan.Batches()[1].Bounds == "544w 544l 256h @(0 0 128)");
    foreach (var p in new[] { new RoomPlan(512, 512, 192, true, true, true), new RoomPlan(1536, 1536, 512, true) })
    {
        for (int i = 0; i < p.Batches().Count; i++)
        {
            var m = p.At(i);
            Check(RoomInspection.Verify(Vmf.Serialize(m), m).Entities == 3);
            Check(Construction.Expected(m).Lamp == (i == p.Batches().Count - 1));
        }
    }
});
Test("Room redirects preserve prior choices and respect explicit material constraints", () =>
{
    var first = Planner.Parse("Make a 768 by 640 by 256 concrete room with four pillars", null, new RoomPlan(Metal: true));
    Check(first == new RoomPlan(768, 640, 256, true));
    var second = Planner.Parse("Make it 512 wide without the pillars", first);
    Check(second == new RoomPlan(512, 640));
    Check(Planner.Parse("Make it 768 wide, with four metal pillars.", new RoomPlan()) == new RoomPlan(768, 512, 256, true));
    Check(Planner.Parse("A 512 × 512 × 256 room with metal walls", second) == new RoomPlan(Metal: true));
});
Test("Invalid dimensions, unsupported features and control commands cannot become plans", () =>
{
    foreach (string request in new[] { "Build a 500x512x256 room", "Use 2000 by 512 by 256", "Delete the room", "stop", "room with ramps", "1000 pillars", "room 12x12", "open C:\\private" })
        Throws<ArgumentException>(() => Planner.Parse(request));
    Throws<ArgumentException>(() => new RoomPlan(1024, 513).Batches());
});
Test("Read only forbids changes. Assisted and restricted modes require approval", () =>
{
    var plan = new RoomPlan();
    Throws<InvalidOperationException>(() => Planner.Authorize(plan, Access.ReadOnly, true));
    Throws<InvalidOperationException>(() => Planner.Authorize(plan, Access.Assisted, false));
    Throws<InvalidOperationException>(() => Planner.Authorize(plan, Access.Restricted, false));
    Throws<InvalidOperationException>(() => Planner.Authorize(new RoomPlan(640), Access.Restricted, true));
    Planner.Authorize(plan, Access.Restricted, true);
    Planner.Authorize(plan, Access.Autonomous, false);
});
Test("Version controls separate observed reply from session cleanup", () =>
{
    List<string> commands = [];
    var result = StockHammer.RunSession("test", cmd => { commands.Add(cmd); return Reply.Accepted; }, 2, 3);
    Check(commands.SequenceEqual(["session_begin test 2", "map_check_version test 3", "session_end"]));
    Check(result.Version == VersionSignal.Nonzero && result.Completed);
});
// Never queue test requests or intentionally damaged checkpoints in the real desktop inbox.
var checkRoot = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N")));
Directory.SetCurrentDirectory(checkRoot.FullName);
Test("Pending paste forks only the previous verified stage. Stale parents and bad snapshots fail", () =>
{
    var plan = new RoomPlan();
    var ready = BuildRecord.Begin(plan, null).Write("Confirmed", 1);
    var pending = ready.Write("Pasting");
    Throws<InvalidOperationException>(() => BuildRecord.Begin(plan, ready));
    var copy = BuildRecord.Begin(plan, pending);
    Check(copy.Stage == 1 && copy.Id != pending.Id && copy.Hash == pending.Hash && copy.Parent == pending.Id);
    Check(BuildRecord.Read(pending.Id) == pending);
    Throws<InvalidOperationException>(() => BuildRecord.Begin(plan with { Pillars = true }, pending));
    File.AppendAllText(copy.Snapshot, " ");
    Throws<InvalidDataException>(() => BuildRecord.Read(copy.Id));
    Throws<ArgumentException>(() => BuildRecord.Read("../012345abcdef"));
});
Test("MCP initialization, queued approval and invalid tool calls stay constrained", () =>
{
    string[] calls = [
        """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
        """{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""",
        """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
        """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
        """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"submit_room","arguments":{"prompt":"A concrete room with four pillars"}}}""",
        """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"shell","arguments":{"prompt":"anything"}}}""",
        """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"inspect_build","arguments":{"id":"../escape"}}}"""];
    var output = new StringWriter();
    AssistantTools.Serve(new StringReader(string.Join('\n', calls)), output);
    var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => JsonSerializer.Deserialize<JsonElement>(x)).ToArray();
    Check(replies.Length == 6 && replies[0].TryGetProperty("error", out _));
    Check(replies[2].GetProperty("result").GetProperty("tools").GetArrayLength() == 3);
    var result = JsonSerializer.Deserialize<JsonElement>(replies[3].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
    Check(result.GetProperty("requiresDesktopApproval").GetBoolean());
    Check(AssistantTools.Import(result.GetProperty("requestId").GetString()!) == new RoomPlan(Pillars: true));
    Check(replies.Skip(4).All(x => x.GetProperty("result").GetProperty("isError").GetBoolean()));
});

Test("Document switch, replacement and disappearance refuse further work", () =>
{
    HammerFrame.CheckHandles([11, 12], [12, 11], 12, 12);
    Throws<InvalidOperationException>(() => HammerFrame.CheckHandles([11, 12], [11, 12], 12, 11));
    Throws<InvalidOperationException>(() => HammerFrame.CheckHandles([11, 12], [11, 13], 11, 11));
    Throws<InvalidOperationException>(() => HammerFrame.CheckHandles([11, 12], [12], 12, 12));
    Throws<InvalidOperationException>(() => HammerFrame.CheckHandles([11], [11], 12, 12));
});
Test("Every existing map needs a record, and duplicate filenames are refused", () =>
{
    var job = BuildRecord.Begin(new RoomPlan(), null);
    string name = $"tower_base_{job.Id}.vmf";
    File.Copy(job.Snapshot, Path.Combine(job.Folder, name));
    File.WriteAllText(Path.Combine(job.Folder, "events.jsonl"), "{}");
    Check(HammerFrame.Eligible([name], "artifacts"));
    Check(!HammerFrame.Eligible([name, name], "artifacts"));
    Check(!HammerFrame.Eligible([name, "tower_base_111111111111.vmf"], "artifacts"));
});
Test("A label on an otherwise blank hardware pane cannot pass capture validation", () =>
{
    int[] image = new int[256 * 128];
    Array.Fill(image, 0xffffff, 0, 1200);
    Check(!PaneImage.HasContent(image, 256, 128));
    for (int i = 0; i < image.Length; i += 8) image[i] = 0x666666;
    Check(PaneImage.HasContent(image, 256, 128));
    Check(RoomInspection.SavedCamera(vmf) == ("[-200 -200 100]", "[80 64 114]"));
});
Test("Unrelated messages cannot turn model suggestions into autonomous plans", () =>
{
    Throws<ArgumentException>(() => Planner.Parse("What day is it?", null, new RoomPlan()));
    Throws<ArgumentException>(() => Planner.Parse("Do not build a room", null, new RoomPlan()));
});

Test("The split hall requires 28 brushes, two lights and the correct stage boundaries", () =>
{
    var plan = Planner.Parse("A 768 by 640 by 320 hall with four pillars, two windows, a doorway and a staircase");
    Check(plan == new RoomPlan(768, 640, 320, true, Partition: true, Windows: true, Gallery: true));
    var sizes = plan.Batches().Select((b, i) => plan.At(i).Brushes.Count);
    Check(sizes.SequenceEqual([1, 5, 9, 16, 25, 28]));
    var whole = plan.At(5);
    Check(whole.Entities.Count == 4 && whole.Entities.Count(e => e.ClassName == "light") == 2);
    string saved = Vmf.Serialize(whole);
    Check(RoomInspection.Verify(saved, whole).Faces == 168);
    Throws<InvalidDataException>(() => RoomInspection.Verify(saved.Replace("\"192 0 288\"", "\"-192 0 288\""), whole));
});
Test("An interior doorway and window slots stay clear without piercing the shell", () =>
{
    var plan = new RoomPlan(Partition: true, Windows: true);
    var map = plan.At(plan.Batches().Count - 1);
    foreach (int y in new[] { -144, 0, 144 })
    {
        var opening = new Brush(new(-8, y - 48, y == 0 ? 0 : 64), new(8, y + 48, 128), "TEST");
        Check(!map.Brushes.Any(b => opening.Overlaps(b)));
    }
    Check(plan.Batches()[1].Brushes.Count == 4);
    Throws<ArgumentException>(() => new RoomPlan(Windows: true).Batches());
});
Test("Minimum and maximum gallery layouts maintain tread sizes and headroom", () =>
{
    foreach (var plan in new[]{new RoomPlan(512,512,192,true,true,true,true,true,true),
        new RoomPlan(1536,1536,512,true,false,false,true,false,true)})
    {
        var floor = plan.At(plan.Batches().Count - 1);
        var b = plan.Batches().Single(b => b.Name == "Stairs and gallery").Brushes;
        Check(b.Count == 9 && b[^1].Max.Z == 96 && b[^1].Max.X == plan.Width / 2);
        for (int i = 0; i < 8; i++)
        {
            var tread = b[i];
            Check(tread.Max.Z == (i + 1) * 12 && tread.Max.X - tread.Min.X == 16 && tread.Max.Y - tread.Min.Y == 80);
            var air = new Brush(tread.Min with { Z = tread.Max.Z }, tread.Max with { Z = tread.Max.Z + 82 }, "TEST");
            Check(!floor.Brushes.Any(s => s.Overlaps(air)));
        }
    }
});
Test("Room requests can add and remove partition, windows and gallery independently", () =>
{
    var p = Planner.Parse("Split the room with a doorway and two windows");
    p = Planner.Parse("Add 8 steps to a gallery", p);
    Check(p.Partition && p.Windows && p.Gallery);
    p = Planner.Parse("Remove the windows", p);
    Check(p.Partition && !p.Windows && p.Gallery);
    Check(Planner.Parse("Single room without stairs", p) == new RoomPlan());
    Throws<ArgumentException>(() => Planner.Parse("Add a spiral staircase"));
});
Test("Window crops use physical pane coordinates and refuse mismatched or clipped surfaces", () =>
{
    WindowCapture.Rect window = new(-1920, 0, 0, 1040), pane = new(-1850, 150, -1250, 450);
    Check(WindowCapture.Crop(window, pane, 1920, 1040) == new WindowCapture.Rect(70, 150, 670, 450));
    Throws<InvalidOperationException>(() => WindowCapture.Crop(window, pane, 1936, 1056));
    Throws<InvalidOperationException>(() => WindowCapture.Crop(window, pane with { Left = -1930 }, 1920, 1040));
    Throws<InvalidOperationException>(() => WindowCapture.Crop(window, pane with { Bottom = 1041 }, 1920, 1040));
    var data = PaneImage.Encode(new int[128 * 72], 128, 72);
    Check(data.Length == 128 * 72 * 4 + 54 && data[0] == 'B' && data[1] == 'M');
});
Test("Background interruption keeps a verified copy and resumes with a different identity", () =>
{
    using var cancel = new CancellationTokenSource();
    var plan = new RoomPlan(768, 640, 320, true, Partition: true, Windows: true, Gallery: true);
    BuildRecord? held = null;
    Throws<OperationCanceledException>(() => Construction.Generate(plan, cancel.Token, u =>
    {
        if (u.State.Stage == 3) { held = u.State; cancel.Cancel(); }
    }));
    Check(held is { Stage: 3, Action: "Assembled" });
    var continued = Construction.Generate(plan, default, _ => { }, held);
    Check(continued.Parent == held!.Id && continued.Id != held.Id && BuildRecord.Read(held.Id) == held);
    Check(continued.Action == "Generated" && RoomInspection.Verify(File.ReadAllText(continued.Snapshot), plan.At(5)).Solids == 28);
    Check(!Directory.EnumerateFiles(continued.Folder, "tower_*.vmf").Any());
});
Test("A background job cannot advance past a changed checkpoint", () =>
{
    Throws<InvalidDataException>(() => Construction.Generate(new RoomPlan(), default, u =>
    {
        if (u.State.Stage == 1) File.AppendAllText(u.State.Snapshot, " ");
    }));
});

Test("Older record handles cannot overwrite a newer checkpoint", () =>
{
    var initial = BuildRecord.Begin(new RoomPlan(), null);
    var current = initial.Write("Opened");
    Throws<InvalidDataException>(() => initial.Write("Staging"));
    Check(BuildRecord.Read(current.Id) == current);
});
Test("A brief reader lock during publication retains the original stage", () =>
{
    var initial = BuildRecord.Begin(new RoomPlan(), null);
    using var reader = new FileStream(Path.Combine(initial.Folder, "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
    var release = Task.Run(() => { Thread.Sleep(65); reader.Dispose(); });
    var next = initial.Write("Opened");
    release.GetAwaiter().GetResult();
    Check(next == BuildRecord.Read(initial.Id) && next.Stage == initial.Stage && next.Hash == initial.Hash);
});

Test("All 511 nonempty three by three masks match independent flood fill after trimming", () =>
{
    for (int bits = 1; bits < 512; bits++)
    {
        var occupied = Enumerable.Range(0, 9).Where(i => (bits & (1 << i)) != 0).Select(i => (x: i % 3, y: i / 3)).ToArray();
        var reachable = new HashSet<(int x, int y)> { occupied[0] };
        for (int i = 0; i < 9; i++)
            foreach (var p in occupied)
                if (reachable.Any(q => Math.Abs(p.x - q.x) + Math.Abs(p.y - q.y) == 1)) reachable.Add(p);
        int left = occupied.Min(p => p.x), top = occupied.Min(p => p.y);
        int cols = occupied.Max(p => p.x) + 1 - left, rows = occupied.Max(p => p.y) + 1 - top;
        string code = string.Join('/', Enumerable.Range(top, rows).Select(y =>
            new string(Enumerable.Range(left, cols).Select(x => occupied.Contains((x, y)) ? 'X' : '-').ToArray())));
        if (occupied.Length == 1 || occupied.Length != reachable.Count)
        {
            Throws<ArgumentException>(() => new FloorLayout(code));
            continue;
        }
        var p1 = new RoomPlan(cols * 512, rows * 512, 224, Partition: true, Layout: code, Windows: true, DoorWidth: 192, DoorHeight: 192);
        var map = p1.At(4);
        Check(map.Entities.Count == occupied.Length + 2);
        Check(map.Brushes.Count == occupied.Length * 7 + new FloorLayout(code).Links.Count * 11);
    }
});
Test("Planner searches for connected loops, chains and branches and rejects impossible requests", () =>
{
    var loop = Planner.Parse("Build eight connected rooms in a loop with cool lights and 160 by 144 doorways");
    Check(loop.Layout == "XXX/X-X/XXX" && loop.Lighting == "cool" && loop.DoorWidth == 160 && loop.DoorHeight == 144);
    Check(Planner.Parse("five connected rooms branching").Layout == "-X-/XXX/-X-");
    var chain = new FloorLayout(Planner.Parse("7 connected rooms in a chain").Layout!);
    Check(chain.Links.Count == 6 && chain.Rooms.Count == 7);
    Throws<ArgumentException>(() => Planner.Parse("5 connected rooms in a loop"));
    Throws<ArgumentException>(() => Planner.Parse("layout X-/-X"));
    Throws<ArgumentException>(() => Planner.Parse("layout X/XXX"));
    Throws<ArgumentException>(() => Planner.Parse("layout XX/X- with stairs"));
    Throws<ArgumentException>(() => Planner.Parse("layout XX with 512 by 512 by 256"));
    Throws<InvalidOperationException>(() => Planner.Authorize(loop, Access.Restricted, true));
    Check(Planner.Parse("Single room with warm lights", loop) == new RoomPlan());
});
Test("Passage checks detect obstructions, absent support and displaced crates", () =>
{
    var plan = Planner.Parse("Build layout xx/x- with 80x96 doorways and windows");
    var map = plan.At(4);
    var floor = new FloorLayout(plan.Layout!);
    floor.VerifyPassages(map);
    foreach (var (a, b) in floor.Links)
    {
        int x = (a.X + b.X) / 2, y = (a.Y + b.Y) / 2;
        Brush blocker = new(new(x - 1, y - 1, 87), new(x + 1, y + 1, 96), "TEST");
        Throws<InvalidDataException>(() => floor.VerifyPassages(map with { Brushes = [.. map.Brushes, blocker] }));
    }
    Throws<InvalidDataException>(() => floor.VerifyPassages(map with { Brushes = map.Brushes.Skip(1).ToArray() }));
    var moved = map.Entities.Select(e => e.ClassName == "prop_physics" ? e with { Origin = floor.Rooms[1] } : e).ToArray();
    Throws<InvalidDataException>(() => floor.VerifyPassages(map with { Entities = moved }));
    Check(RoomInspection.SavedCamera(Vmf.Serialize(map)).Position == "[-456 -456 100]");
});
Test("Gallery changes validate landing, headroom, light color and exact aperture", () =>
{
    var plan = Planner.Parse("Build a 768 by 640 by 320 hall with 10 steps, a 160x144 doorway, windows and neutral lighting");
    var map = plan.At(plan.Batches().Count - 1);
    Check(plan.Steps == 10 && plan.Batches()[^2].Brushes.Last().Max.Z == 120);
    Check(map.Entities.Where(e => e.ClassName == "light").All(e => e.Properties["_light"] == "255 255 255 450"));
    Check(!map.Brushes.Any(new Brush(new(-8, -80, 0), new(8, 80, 144), "TEST").Overlaps));
    Check(Planner.Parse("Remove the stairs", plan).Steps == 8);
    foreach (string bad in new[] { "512x512x320 room with 12 steps", "768x640x192 room with 9 steps", "112x80 doorway", "144x130 doorway", "4 stairs", "15 steps" })
        Throws<ArgumentException>(() => Planner.Parse(bad));
});
Test("Branching plan recovers without rewriting earlier checkpoints or accepting changed topology", () =>
{
    var plan = Planner.Parse("five connected rooms branching with windows");
    var partial = BuildRecord.Begin(plan, null).Write("Assembled", 2);
    var result = Construction.Generate(plan, default, _ => { }, partial);
    Check(result.Parent == partial.Id && result.Id != partial.Id && result.Action == "Generated");
    Check(BuildRecord.Read(partial.Id) == partial && BuildRecord.Read(result.Id) == result);
    Throws<InvalidOperationException>(() => BuildRecord.Begin(plan with { Layout = "XXX/-X-/-X-" }, partial));
    var state = Path.Combine(result.Folder, "state.json");
    File.WriteAllText(state, File.ReadAllText(state).Replace("-X-/XXX/-X-", "XXX/-X-/-X-"));
    Throws<InvalidDataException>(() => BuildRecord.Read(result.Id));
});

Test("Personal assistant replies accept only checked standalone proposals", () =>
{
    Check(PersonalAssistant.Read("""{"request":"Build a split hall with windows"}""") == new RoomPlan(Partition: true, Windows: true));
    var plan = PersonalAssistant.Read("""{"layout":"XX/X-","height":256,"windows":true,"doorWidth":128,"doorHeight":128,"walls":"concrete","lighting":"cool"}""");
    Check(plan == Planner.Parse("Build layout XX/X- with windows and cool lighting"));
    Check(AssistantTools.Import(AssistantTools.Submit(plan)) == plan);
    foreach (string invalid in new[] { "{}", "null", "[]", new string('a', 601),
        """{"request":"Build a room","request":"Build a room"}""",
        """{"request":"Build a room","approved":true}""",
        """{"request":"undo"}""", """{"request":{}}""", """{"request":"layout X-/-X"}""",
        """{"layout":"XX/X-","height":-256,"windows":true,"doorWidth":128,"doorHeight":128,"walls":"metal","lighting":"cool"}""" })
        Throws<ArgumentException>(() => PersonalAssistant.Read(invalid));
});

Test("Compiled lighting measures signed RGB exponents and refuses dark or truncated data", () =>
{
    var planes = new byte[20];
    BitConverter.GetBytes(1f).CopyTo(planes, 8);
    var face = new byte[56];
    face[36] = 10;
    var lighting = new byte[44];
    for (int i = 0; i < 11; i++)
    {
        lighting[4 * i] = 128;
        lighting[4 * i + 3] = i < 5 ? (byte)255 : (byte)1;
    }
    Check(CompiledGeometry.Measure(planes, face, lighting) == new FloorLighting(11, 0, 0.25));
    Throws<InvalidDataException>(() => CompiledGeometry.Measure(planes, face, new byte[44]));
    Throws<InvalidDataException>(() => CompiledGeometry.Measure(planes, face, lighting[..40]));
    face[20] = 4;
    Throws<InvalidDataException>(() => CompiledGeometry.Measure(planes, face, lighting));
    face[0] = 1;
    Throws<InvalidDataException>(() => CompiledGeometry.Measure(planes, face, lighting));
});
Test("Compiled solid checks detect shifted planes, nonsolid contents and repeated sides", () =>
{
    var planes = new byte[120];
    var sides = new byte[48];
    var brushes = new byte[12];
    brushes[4] = 6;
    brushes[8] = 1;
    for (int i = 0; i < 6; i++)
    {
        BitConverter.GetBytes(i % 2 == 0 ? 1f : -1f).CopyTo(planes, 20 * i + 4 * (i / 2));
        BitConverter.GetBytes(16f).CopyTo(planes, 20 * i + 12);
        sides[i * 8] = (byte)i;
    }
    var map = new Map([new(new(-16, -16, -16), new(16, 16, 16), "TEST")], []);
    void Verify() => CompiledGeometry.CheckBoxes(map, planes, brushes, sides);
    Verify();
    brushes[8] = 0;
    Throws<InvalidDataException>(Verify);
    brushes[8] = 1;
    BitConverter.GetBytes(15f).CopyTo(planes, 12);
    Throws<InvalidDataException>(Verify);
    BitConverter.GetBytes(16f).CopyTo(planes, 12);
    sides[8] = 0;
    Throws<InvalidDataException>(Verify);
});

Test("Camera crops require one frame origin across borders and stacked displays", () =>
{
    WindowCapture.Rect outer = new(-8, -1448, 2568, 8), visible = new(0, -1440, 2560, 0);
    WindowCapture.Rect pane = new(128, -1320, 1024, -720);
    Check(WindowCapture.ResolveCrop(outer, visible, pane, 2560, 1440) == new WindowCapture.Rect(128, 120, 1024, 720));
    Check(WindowCapture.ResolveCrop(outer, visible, pane, 2576, 1456) == new WindowCapture.Rect(136, 128, 1032, 728));
    Throws<InvalidOperationException>(() => WindowCapture.ResolveCrop(outer, new(0, -1440, 2576, 16), pane, 2576, 1456));
    Throws<InvalidOperationException>(() => WindowCapture.ResolveCrop(outer, visible, pane, 1920, 1080));
});
Test("A scaled upper label and thin border cannot validate a bottom-up camera bitmap", () =>
{
    int[] pixels = new int[320 * 128];
    for (int y = 0; y < 128; y++)
        for (int x = 0; x < 320; x++)
            if (y > 80 && x < 120 || x < 3 || x > 316 || y < 3) pixels[y * 320 + x] = 0xffffff;
    Check(!PaneImage.HasContent(pixels, 320, 128));
    for (int y = 8; y < 72; y++) Array.Fill(pixels, 0x557755, 320 * y + 90, 32);
    Check(PaneImage.HasContent(pixels, 320, 128));
});

Test("Named design keeps focus, keys and room-specific properties through disk revisions", () =>
{
    var plan = Planner.Parse("Build space foundry 896x640x384 then attach offices 512x448x256 east of foundry then attach archive 384x384x224 east of offices then give foundry metal walls then give offices cool lighting");
    var original = Construction.Generate(plan, default, _ => { });
    var disk = BuildRecord.Read(original.Id);
    Check(disk == original && disk.Plan.Design!.Focus == "offices");
    var adjusted = Planner.Parse("Give it neutral lighting", disk.Plan);
    var delta = MapChange.Between(plan, adjusted);
    Check(delta.Changed.SequenceEqual(["offices/light"]) && delta.Retained == 33 && delta.Added.Length + delta.Removed.Length == 0);
    var next = Construction.Revise(disk, adjusted, default, _ => { });
    Check(next.RevisionOf == disk.Id && BuildRecord.Read(disk.Id) == disk && BuildRecord.Read(next.Id) == next);
    Check(File.ReadAllText(next.Snapshot).Replace("255 255 255 450", "188 221 255 450") == File.ReadAllText(original.Snapshot));
    Check(File.ReadAllText(Path.Combine(next.Folder, "changes.json")).Contains("offices/light"));
    var moved = Planner.Parse("Move it to the opposite side then widen passage to offices to 192", adjusted);
    var positions = moved.Design!.Place();
    Check(positions[1].X == -704 && positions[2].X == -1152 && positions[1].Spec.To!.Width == 192);
    Check(positions[0].Spec == plan.Design!.Spaces[0] && positions[1].Spec.Light == "neutral");
});
Test("Offset connections, multiple openings and independent branches compile to stable IDs", () =>
{
    var plan = Planner.Parse("Build space depot 768x1152x320 then attach a1 448x448x224 east of depot offset 288 then attach a2 448x448x256 east of depot offset -288");
    var changed = Planner.Parse("Resize a1 to 544 by 448 by 224 then give it metal walls", plan);
    var patch = MapChange.Between(plan, changed);
    Check(!patch.Changed.Any(k => k.StartsWith("a2/")));
    Check(RoomInspection.Verify(Vmf.Serialize(patch.Result), patch.Result).Entities == 5);
    Check(Planner.Parse("Move a2 west of depot", changed).Design!.Place()[2].X == -608);
    Check(AssistantTools.Import(AssistantTools.Submit(changed)) == changed);
});
Test("Invalid edits reject the whole turn and preserve the base checkpoint", () =>
{
    var plan = Planner.Parse("Build space hall 768x512x320 then attach wing 384x448x192 east of hall");
    var source = Construction.Generate(plan, default, _ => { });
    foreach (string invalid in new[] { "attach wing 384x384x192 west of hall", "move wing east of wing",
        "attach store 512x512x224 east of hall", "move wing north of hall offset 880", "give wing cool lighting then erase hall",
        "attach annex 512x512x224 north of nowhere", "resize hall to 1x512x192", "widen passage to wing to 400" })
        Throws<ArgumentException>(() => Planner.Parse(invalid, plan));
    Check(BuildRecord.Read(source.Id) == source);
    using var stop = new CancellationTokenSource();
    stop.Cancel();
    var next = Planner.Parse("give wing cool lighting", plan);
    Throws<OperationCanceledException>(() => Construction.Revise(source, next, stop.Token, _ => { }));
    var path = Path.Combine(source.Folder, "state.json");
    File.WriteAllText(path, File.ReadAllText(path).Replace("wing", "renamed"));
    Throws<InvalidDataException>(() => Construction.Revise(source, next, default, _ => { }));
});
Test("Legacy room and connected layout retain exact VMF fingerprints", () =>
{
    var plan = Planner.Parse("Build eight connected rooms in a loop with windows, 160 by 144 doorways and cool lighting.");
    string Fingerprint(Map map) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(Vmf.Serialize(map))));
    Check(Fingerprint(plan.At(4)) == "F68A3E3D2486E2656289D9BDB8B2B50C6A91EBD5FC3154E0DD06BE9F565D2AC1");
    Check(Fingerprint(Room.Demo(false)) == "12648961F4AFB5601920450108DB53BCE325D040418B89A4183443F16BEA6137");
});

Test("Outdoor revisions preserve named identity and exact displacement data", () =>
{
    var plan = Planner.Parse("Build space yard 1024x896x384 then attach lodge 512x448x256 east of yard then give yard daylight then set terrain in yard to 56");
    Check(plan.BackgroundOnly());
    var map = plan.At(plan.Batches().Count - 1);
    var patch = map.Brushes.Single(b => b.Terrain != null);
    Check(patch.Key!.Path == "yard/terrain" && patch.Terrain!.Height(4, 4) == 56);
    Check(map.Entities.Single(e => e.ClassName == "light_environment").Key!.Path == "world/sun");
    var text = Vmf.Serialize(map);
    Check(RoomInspection.Verify(text, map).Solids == 22);
    Throws<InvalidDataException>(() => RoomInspection.Verify(text.Replace("\"power\" \"3\"", "\"power\" \"2\""), map));
    var updated = Planner.Parse("Raise terrain in yard to 64", plan);
    var delta = MapChange.Between(plan, updated);
    Check(delta.Changed.SequenceEqual(["yard/terrain"]) && delta.Retained == 26);
    var built = Construction.Generate(plan, default, _ => { });
    var revised = Construction.Revise(built, updated, default, _ => { });
    Check(BuildRecord.Read(revised.Id).Plan == updated);
    var indoor = Planner.Parse("Remove daylight from yard then remove terrain from yard", updated);
    Check(!indoor.BackgroundOnly() && indoor.At(3).Entities.Count == 4);
});
Test("Terrain remains flush at all edges, bounded and isolated from named paths", () =>
{
    for (int height = 8; height <= 64; height += 8)
    {
        var patch = new TerrainPatch(height);
        for (int y = 0; y <= 8; y++)
            for (int x = 0; x <= 8; x++)
            {
                int z = patch.Height(x, y);
                Check(z >= 0 && z <= height);
                if (x is 0 or 8 || y is 0 or 8) Check(z == 0);
            }
    }
    Throws<ArgumentException>(() => Planner.Parse("Build space yard 512x512x256 then add terrain to yard"));
    Throws<ArgumentException>(() => Planner.Parse("Build space yard 896x896x320 then set terrain in yard to 72"));
    Throws<ArgumentException>(() => Planner.Parse("Build space yard 896x896x320 then add terrain to yard then attach gate 384x384x224 west of yard offset 224"));
});
Test("Two courtyard openings share one sun and cannot be handed to a live adapter", () =>
{
    var plan = Planner.Parse("Build space yard 896x896x320 then attach garden 768x768x256 west of yard then give yard daylight then give garden daylight");
    Check(plan.At(3).Entities.Count(e => e.ClassName == "light_environment") == 1);
    Throws<InvalidOperationException>(() => Construction.Run(new(-1, "", ""), plan, Finish.Keep, default, _ => { }));
    Throws<InvalidDataException>(() => CompiledGeometry.CheckSun(new byte[88], new()));
    Throws<InvalidDataException>(() => CompiledGeometry.CheckTerrain([new(new(0, 0, -16), new(256, 256, 0), "test")], [], [], [], [], [], [], []));
});

Test("Unsupported multi-storey and selection prompts cannot silently become a default room", () =>
{
    foreach (var command in new[] { "Build a three-story warehouse with an attached office", "Build a warehouse with an elevated walkway", "Replace the selected windows", "Add terrain to the hall" })
        Throws<ArgumentException>(() => Planner.Parse(command));
});

Test("Saved design identities are verified by content independently of editor numbers", () =>
{
    var map = Planner.Parse("Build space office 512x512x224").At(2);
    var vmf = Vmf.Serialize(map);
    var moved = vmf.Replace("\"id\" \"2000\"", "\"id\" \"121\"").Replace("\"id\" \"3502\"", "\"id\" \"122\"");
    var keys = RoomInspection.CompareIds(moved, map);
    Check(keys.Single(o => o.Planned.Path == "office/floor").SavedId == 121);
    Check(keys.Single(o => o.Planned.Path == "office/light").SavedId == 122);
    Throws<InvalidDataException>(() => RoomInspection.CompareIds(moved.Replace("122\"", "121\""), map));
    Throws<InvalidDataException>(() => RoomInspection.CompareIds(moved.Replace("255 239", "255 230"), map));
});

Test("A legacy Studio 5 design upgrades on rename with identical VMF and updated dependencies", () =>
{
    var legacy = new Blueprint([new("foundry",896,640,384,Walls:"metal"),
        new("offices",512,448,256,new("foundry",Side.East),Light:"cool"),
        new("archive",384,384,224,new("offices",Side.East))], "offices").Plan();
    var first = Construction.Generate(legacy, default, _ => { });
    Check(first.DesignHash == "4A379559761DABF1E11A522100879E301BBAAF5559D20DAC6B2857AB30B0DF15");
    Check(first.Hash == "F345A7A30F81E0C8EA208A5A4B6E043220D211E67B9217719711C875EEBB52A5");
    var update = Planner.Parse("rename it to admin", BuildRecord.Read(first.Id).Plan);
    var patch = MapChange.Between(legacy, update);
    Check(patch.Renamed.Single() == new SpaceRename(2, "offices", "admin") && patch.Retained == 34);
    Check(patch.Result.Brushes.All(b => !b.Key!.Path.Contains("offices")));
    Check(update.Design!.Focus == "admin" && update.Design.Spaces[2].To!.Parent == "admin");
    var second = Construction.Revise(first, update, default, _ => { });
    Check(second.DesignHash != first.DesignHash && second.Hash == first.Hash && BuildRecord.Read(first.Id) == first);
    Check(File.ReadAllText(Path.Combine(second.Folder, "changes.json")).Contains("admin"));
    Check(MapChange.Between(update, Planner.Parse("give it warm lighting", BuildRecord.Read(second.Id).Plan)).Changed.Single() == "admin/light");
});
Test("Removing a leaf preserves later IDs, retires its slot and keeps the anchor", () =>
{
    const string prompt = "Build space hub 512x512x224 then attach shed 384x384x224 east of hub then attach lab 512x384x224 west of hub";
    var plan = Planner.Parse(prompt);
    var smaller = Planner.Parse("remove space shed", plan);
    var patch = MapChange.Between(plan, smaller);
    Check(smaller.Design!.Focus == "hub" && smaller.Design.Place()[1].Slot == 3);
    Check(patch.Changed.SequenceEqual(["hub/east/wall"]) && patch.Removed.Length == 12 && patch.Added.Length == 0);
    Check(!patch.Removed.Any(k => k.StartsWith("lab/")));
    var built = Construction.Generate(smaller, default, _ => { });
    var larger = Planner.Parse("attach shed 384x384x224 east of it", BuildRecord.Read(built.Id).Plan);
    Check(larger.Design!.Place()[2].Slot == 4);
    Check(MapChange.Between(plan, larger).Removed.Length == 12);
    Throws<ArgumentException>(() => MapChange.Between(plan, Planner.Parse(prompt)));
    Throws<ArgumentException>(() => MapChange.Between(smaller, plan));
    Throws<ArgumentException>(() => Planner.Parse("remove space hub", smaller));
    Throws<ArgumentException>(() => Planner.Parse("rename lab to hub", smaller));
    Throws<ArgumentException>(() => Planner.Parse("rename lab to it", smaller));
});
Test("Extra links cut only two shared walls, preserve identity on rename and support closure", () =>
{
    var open = Planner.Parse("Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store");
    var loop = Planner.Parse("connect workshop to yard with a 160-unit passage", open);
    var patch = MapChange.Between(open, loop);
    Check(patch.Added.Length == 4 && patch.Removed.Length == 0 && patch.Changed.Length == 2);
    Check(patch.Changed.ToHashSet().SetEquals(["yard/north/wall", "workshop/south/wall"]));
    Check(loop.Design!.Project(loop).Paths.Count == 12 && loop.Design.Passages!.Single() == new Passage(1, 4, 160));
    Check(AssistantTools.Import(AssistantTools.Submit(loop)) == loop);
    var built = Construction.Generate(loop, default, _ => { });
    var renamed = Planner.Parse("rename yard to hall then give it metal walls", BuildRecord.Read(built.Id).Plan);
    Check(DesignRequests.Inspect(renamed.Design!).Contains("hall ↔ workshop"));
    var wider = Planner.Parse("set passage between hall and workshop to 192", renamed);
    Check(MapChange.Between(renamed, wider).Changed.Length == 6);
    var closed = Planner.Parse("close the passage between yard and workshop", loop);
    Check(Vmf.Serialize(closed.At(3)) == Vmf.Serialize(open.At(3)));
    var reduced = Planner.Parse("remove space it", closed);
    Check(reduced.Design!.Focus == "store" && reduced.Design.Spaces.Count == 3);
});
Test("Invalid graph operations cannot strand branches or partially change the source", () =>
{
    var plan = Planner.Parse("Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting");
    foreach (string request in new[] { "remove space workshop", "remove space offices", "connect store to yard",
        "close passage between store and offices", "connect yard to workshop", "move workshop east of store",
        "connect yard to yard", "set passage between yard and workshop to 150", "rename yard to depot then connect depot to missing" })
        Throws<ArgumentException>(() => Planner.Parse(request, plan));
    Check(plan.Design!.Spaces[0].Name == "yard" && plan.Design.Passages!.Count == 1);
    Throws<ArgumentException>(() => new Blueprint(plan.Design.Spaces, family: plan.Design.Family, lastId: 3));
    Throws<ArgumentException>(() => new Blueprint(plan.Design.Spaces, family: plan.Design.Family, lastId: 4, passages: [new(4, 1)]));
    Throws<ArgumentException>(() => new Blueprint(plan.Design.Spaces, family: plan.Design.Family, lastId: 4, passages: [new(1, 4), new(1, 4)]));
});
Test("More than sixteen lifetime attachments never collide with legacy wall and face IDs", () =>
{
    var plan = Planner.Parse("Build space hall 512x512x224");
    for (int i = 0; i < 18; i++)
        plan = Planner.Parse("attach bay 512x512x224 north of hall then remove space bay", plan);
    var next = Planner.Parse("attach east 512x512x224 east of hall then attach wing 512x512x224 north of east then attach bay 512x512x224 west of wing then connect bay to hall", plan);
    Check(next.Design!.LastId == 22 && next.Design.Place()[1].Slot == 20);
    Check(RoomInspection.Verify(Vmf.Serialize(next.At(3)), next.At(3)).Solids == 44);
});

Test("Route inspection uses offset distances and changes direction after closing a shortcut", () =>
{
    var loop = Planner.Parse("Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting");
    var graph = loop.Design!.Project(loop).Routes;
    var shortcut = graph.Find("workshop", "yard");
    Check(shortcut.Length == 704 && shortcut.Narrowest == 160 && shortcut.Links.Count == 1);
    Check(shortcut.Links[0].Legs[0].A == new Point(0, 704, 0));
    var closed = Planner.Parse("close passage between workshop and yard", loop);
    var detour = closed.Design!.Project(closed).Routes.Find("workshop", "yard");
    Check(detour.Length == 2112 && detour.Narrowest == 128 && detour.Links.Count == 3);
    Check(detour.Summary.StartsWith("workshop → store → offices → yard"));
    Throws<ArgumentException>(() => graph.Find("yard", "unknown"));
    Throws<ArgumentException>(() => graph.Find("yard", "yard"));
    const string offset = "Build space hall 768x896x224 then attach office 512x448x224 east of hall offset ";
    Throws<ArgumentException>(() => Planner.Parse(offset + "160"));
    var bent = Planner.Parse(offset + "-160");
    Check(bent.Design!.Project(bent).Routes.Find("hall", "office").Length == 800);
});
Test("Static route sweeps require continuous support, standing clearance and tall obstruction controls", () =>
{
    var loop = Planner.Parse("Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting then give yard daylight then add terrain to yard");
    var graph = loop.Design!.Project(loop).Routes;
    var solids = loop.At(3).Brushes.Where(b => b.Terrain == null).ToArray();
    Check(graph.Check(solids) == new RouteCheck(4, 4, 6, 4));
    Throws<InvalidDataException>(() => graph.Check(solids.Where(b => b.Key!.Path != "store/floor").ToArray()));
    Throws<InvalidDataException>(() => graph.Check(solids.Where(b => b.Min.Z != 128).ToArray()));
    Throws<InvalidDataException>(() => graph.Check([.. solids, new(new(440, -8, 0), new(444, 8, 70), "BLOCK")]));
});

Test("Four tiled displacements share each interior edge and reproduce the original samples", () =>
{
    for (int rise = 8; rise <= 64; rise += 8)
    {
        var original = new TerrainPatch(rise);
        Dictionary<(int, int), int> grid = [];
        for (int row = 0; row < 2; row++)
            for (int col = 0; col < 2; col++)
            {
                var patch = new TerrainPatch(rise, 2, col, row);
                for (int j = 0; j < 9; j++)
                    for (int i = 0; i < 9; i++)
                    {
                        int x = col * 8 + i, y = row * 8 + j, h = patch.Height(i, j);
                        if (!grid.TryAdd((x, y), h)) Check(grid[(x, y)] == h);
                        if (x % 2 == 0 && y % 2 == 0) Check(h == original.Height(x / 2, y / 2));
                        if (x is 0 or 16 || y is 0 or 16) Check(h == 0);
                        Check(h >= 0 && h <= rise);
                    }
            }
        Check(grid.Count == 289 && grid[(8, 8)] == rise);
    }
});
Test("Terrain density and sun direction are separate reversible edits", () =>
{
    var initial = Planner.Parse("Build space garden 896x896x320 then give it daylight then add terrain to it");
    var tiled = Planner.Parse("subdivide terrain in garden", initial);
    var result = MapChange.Between(initial, tiled);
    Check(result.Added.Length == 3 && result.Changed.SequenceEqual(["garden/terrain/0-0"]));
    Check(result.Result.Brushes.Count(b => b.Terrain != null) == 4 && tiled.BackgroundOnly());
    var merged = Planner.Parse("merge terrain in it", tiled);
    Check(merged == initial && Vmf.Serialize(merged.At(2)) == Vmf.Serialize(initial.At(2)));
    var lit = Planner.Parse("set the sun to azimuth 225 elevation 35", tiled);
    Check(MapChange.Between(tiled, lit).Changed.SequenceEqual(["world/sun"]));
    Check(lit.Design!.Focus == "garden" && lit.Design.Sun == new SunDirection(225, 35));
    var built = Construction.Generate(lit, default, _ => { });
    Check(BuildRecord.Read(built.Id).Plan == lit);
    var bare = Planner.Parse("remove terrain from it then remove daylight from it", lit);
    Check(!bare.BackgroundOnly() && bare.Design!.Sun == null && !bare.Design.Spaces.Single().Tiled);
    Throws<ArgumentException>(() => Planner.Parse("subdivide terrain in garden", bare));
    Throws<ArgumentException>(() => Planner.Parse("set sun to azimuth 15 elevation 25", bare));
    Throws<ArgumentException>(() => Planner.Parse("set sun to azimuth 360 elevation 45", tiled));
    Throws<ArgumentException>(() => Planner.Parse("set sun to azimuth 180 elevation 9", tiled));
});
Test("Sunlight requires finite matching direction as well as positive sky and sun intensity", () =>
{
    byte[] lights = new byte[176];
    BitConverter.GetBytes(3).CopyTo(lights, 40);
    BitConverter.GetBytes(5).CopyTo(lights, 128);
    foreach (int offset in new[] { 12, 16, 20, 100, 104, 108 }) BitConverter.GetBytes(1f).CopyTo(lights, offset);
    BitConverter.GetBytes(-1f).CopyTo(lights, 32);
    CompiledGeometry.CheckSun(lights, new(0, 90));
    Throws<InvalidDataException>(() => CompiledGeometry.CheckSun(lights, new(135, 60)));
    BitConverter.GetBytes(float.NaN).CopyTo(lights, 24);
    Throws<InvalidDataException>(() => CompiledGeometry.CheckSun(lights, new(0, 90)));
});

Test("Assistant custom plans pass through the same graph checks", () =>
{
    var plan = PersonalAssistant.Read("""{"request":"Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting then give yard daylight then add terrain to yard"}""");
    Check(plan.BackgroundOnly() && plan.Design!.Passages!.Count == 1);
    Throws<ArgumentException>(() => PersonalAssistant.Read("""{"request":"Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting then connect store to yard"}"""));
    Throws<ArgumentException>(() => Planner.Parse("route from hall to workshop"));
    Throws<ArgumentException>(() => Planner.Parse("close the passage between hall and workshop"));
});

Test("Agent scene preserves unrelated objects and rejects overlapping or invalid batches atomically", () =>
{
    var floor = new Edit("box", Label: "base", At: new(-64, -64, -8), Size: new(128, 128, 8), Finish: "slab");
    var lamp = new Edit("light", Label: "worklight", At: new(0, 0, 64), Finish: "cool", Power: 400);
    var scene = Scene.Empty.Apply([floor, lamp]);
    var changed = scene.Apply([new("relight", 2, Finish: "warm", Power: 420)]);
    Check(ReferenceEquals(scene.Objects[0], changed.Objects[0]) && scene.Objects[1].Finish == "cool");
    Throws<ArgumentException>(() => scene.Apply([new("remove", 2), floor with { Label = "collision" }]));
    Throws<ArgumentException>(() => scene.Apply([new("move", 2, At: new(0, 0, 0))]));
    Throws<ArgumentException>(() => scene.Apply([new("resize", 1, Size: new(1, 1, int.MaxValue))]));
    Throws<ArgumentException>(() => scene.Apply([new("material", 1, Finish: "../unsafe")]));
    Throws<ArgumentException>(() => scene.Apply([new("remove", 1, Power: 1)]));
    var moved = scene.Apply([new("remove", 2), lamp with { Label = "other" }]);
    Check(moved.Objects[1].Id == 3 && scene.Objects.Length == 2);
    Check(RoomInspection.Verify(Vmf.Serialize(moved.Project()), moved.Project()).Entities == 1);
});
Test("A turn-bound MCP client cannot accept changes, issue stale writes or resume a stopped grant", () =>
{
    var session = MapSession.Create();
    var ask = session.Ask(0, "An ordinary request with Unicode — 3 × 4");
    var tools = new SceneTools(session, ask.Revision);
    JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);
    var stage = Args(new { revision = 1, plan = "Add one object", edits = new[] { new { op = "box", label = "A", at = new[] { 0, 0, 0 }, size = new[] { 32, 32, 12 }, finish = "metal" } } });
    Check(tools.Invoke("accept", stage).Error && tools.Invoke("inspect_map", Args(new { path = "." })).Error);
    Check(!tools.Invoke("stage_changes", stage).Error && tools.Invoke("stage_changes", stage).Error);
    Check(session.Current().Scene.Objects.Length == 1);
    session.Stop(1);
    Check(tools.Invoke("inspect_map", Args(new { })).Error);
    session.Ask(3, "Continue");
    Check(tools.Invoke("finish_turn", Args(new { revision = 4, report = "old" })).Error);
    var fresh = new SceneTools(session, 4);
    Check(!fresh.Invoke("finish_turn", Args(new { revision = 4, report = "ready" })).Error);
    Throws<InvalidOperationException>(() => session.Accept(4));
    session.Accept(5);
    session.Ask(6, "Remove the object");
    var next = new SceneTools(session, 7);
    Check(!next.Invoke("stage_changes", Args(new { revision = 7, plan = "Clear object", edits = new[] { new { op = "remove", id = 1 } } })).Error);
    session.Stop(7);
    Check(session.Discard(9).Scene.Objects.Single().Label == "A");
    Check(session.Restore(10, 0).Scene.Objects.Length == 0);
    Check(session.Discard(11).Scene.Objects.Single().Id == 1);
    File.AppendAllText(session.VmfPath(12), "tampered");
    Throws<InvalidDataException>(() => session.Ask(12, "again"));
});
Test("Three invalid mapping attempts end a turn and lost publication cannot revive it", () =>
{
    var session = MapSession.Create();
    session.Ask(0, "Inspect");
    var tool = new SceneTools(session, 1);
    for (int i = 1; i <= 3; i++)
    {
        var result = tool.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = i, plan = "test", edits = new[] { new { op = "shell", cmd = "anything" } } }));
        Check(result.Error && session.Current().Failures == i);
    }
    Check(session.Current().Phase == "Stopped" && session.Current().Scene.Objects.Length == 0);
    var file = session.VmfPath(4);
    Directory.Move(Path.GetDirectoryName(file)!, Path.Combine(Path.GetDirectoryName(file)!, "..", "quarantined"));
    Throws<IOException>(() => session.Current());
});

Test("One preview object can be granted for a turn without permitting other edits or creation", () =>
{
    var map = MapSession.Create();
    map.Ask(0, "Two blocks");
    var t = new SceneTools(map, 1);
    var blocks = new[] { 0, 64 }.Select(x => new { op = "box", label = $"Block {x}", at = new[] { x, 0, 0 }, size = new[] { 32, 32, 32 }, finish = "metal" });
    Check(!t.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 1, plan = "place", edits = blocks })).Error);
    Check(!t.Invoke("finish_turn", JsonSerializer.SerializeToElement(new { revision = 2, report = "done" })).Error);
    var before = map.Accept(3);
    map.Ask(4, "Change its finish", 2);
    var locked = new SceneTools(map, 5);
    Check(locked.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 5, plan = "both", edits = new[] { new { op = "remove", id = 1 } } })).Error);
    Check(locked.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 6, plan = "extra", edits = blocks })).Error);
    Check(!locked.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 7, plan = "selected", edits = new[] { new { op = "material", id = 2, finish = "tile" } } })).Error);
    var after = map.Stop(5);
    Check(after.Scene.Objects[0] == before.Scene.Objects[0] && after.Scene.Objects[1].Finish == "tile");
    Throws<InvalidOperationException>(() => map.Stop(5));
});
Test("Agent operation budget and stale grant stay bounded across process reloads", () =>
{
    var map = MapSession.Create();
    map.Ask(0, "budget");
    for (int i = 0; i < 17; i++)
    {
        var tools = new SceneTools(new MapSession(map.Id), 1);
        var proposal = JsonSerializer.SerializeToElement(new { revision = i + 1, plan = "create", edits = new[] { new { op = "box", label = $"B{i}", at = new[] { 32 * i, 0, 0 }, size = new[] { 32, 32, 32 }, finish = "metal" } } });
        Check(tools.Invoke("stage_changes", proposal).Error == (i == 16));
    }
    Check(map.Current().Phase == "Stopped" && map.Current().Scene.Objects.Length == 16);
});

Test("A repeatedly polling MCP connection stops and preserves a recoverable draft", () =>
{
    var map = MapSession.Create();
    var ask = map.Ask(0, "A bounded session");
    Check(!ask.Expired() && (ask with { Expires = DateTimeOffset.UtcNow.AddMinutes(-1) }).Expired());
    var client = new SceneTools(map, 1);
    var args = JsonSerializer.SerializeToElement(new { });
    for (int i = 0; i < 80; i++) Check(!client.Invoke("inspect_map", args).Error);
    Check(client.Invoke("inspect_map", args).Error && map.Current().Phase == "Stopped");
    Check(map.Ask(map.Latest, "Return to the same work").Active);
    Check(client.Invoke("inspect_map", args).Error);
});

Test("Codex only opens HTTPS sign-in destinations on expected hosts", () =>
{
    Check(CodexAgent.Destination("https://auth.openai.com/authorize").IsDefaultPort);
    foreach (var url in new[] { "http://chatgpt.com", "https://auth.openai.com.attacker.invalid", "https://user@chatgpt.com", "https://chatgpt.com:8000", "file:///C:/", "nonsense" })
        Throws<InvalidOperationException>(() => CodexAgent.Destination(url));
});
Test("API key validation rejects pasted instructions and whitespace without echoing input", () =>
{
    CodexAgent.ValidateKey("sk-proj-" + new string('x', 36));
    foreach (var key in new[] { "abc", new string('x', 90), "sk-" + new string('x', 36) + "\n" })
        Throws<ArgumentException>(() => CodexAgent.ValidateKey(key));
});
Test("Codex events bind to thread and turn and errors omit provider payloads", () =>
{
    var delta = JsonSerializer.SerializeToElement(new { method = "item/agentMessage/delta", @params = new { threadId = "a", turnId = "b" } });
    Check(!CodexAgent.Event(delta, "z", "b", out _, out _));
    Check(!CodexAgent.Event(delta, "a", "z", out _, out _));
    Check(CodexAgent.Event(delta, "a", "b", out _, out _));
    var done = JsonSerializer.SerializeToElement(new { method = "turn/completed", @params = new { threadId = "a", turn = new { id = "b" } } });
    Check(CodexAgent.Event(done, "a", "b", out _, out _));
    var limit = CodexAgent.Failure(JsonSerializer.SerializeToElement(new { error = new { codexErrorInfo = "usageLimitExceeded", message = "private" } }));
    Check(limit.Contains("limit") && !limit.Contains("private"));
});

Test("A likely API key in chat never enters map history", () =>
{
    var session = MapSession.Create();
    Throws<ArgumentException>(() => session.Ask(0, "Try sk-proj-" + new string('a', 64)));
    Check(session.Latest == 0);
});

Test("Hammer preview accepts only current, intact review or saved geometry", () =>
{
    var map = MapSession.Create();
    Throws<InvalidOperationException>(() => map.Preview(0));
    var ask = map.Ask(0, "Isolated preview");
    var tool = new SceneTools(map, ask.Revision);
    Check(!tool.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 1, plan = "sample", edits = new[] { new { op = "box", label = "Floor", at = new[] { 0, 0, 0 }, size = new[] { 64, 64, 16 }, finish = "tile" } } })).Error);
    Throws<InvalidOperationException>(() => map.Preview(2));
    Check(!tool.Invoke("finish_turn", JsonSerializer.SerializeToElement(new { revision = 2, report = "inspect" })).Error);
    Check(map.Preview(3).Scene.Objects.Length == 1);
    map.Accept(3);
    Throws<InvalidOperationException>(() => map.Preview(3));
    Check(map.Preview(4).Phase == "Ready");
    map.Stop(map.Ask(4, "Next").Revision);
    Throws<InvalidOperationException>(() => map.Preview(6));
    File.AppendAllText(map.VmfPath(6), "damage");
    Throws<InvalidDataException>(() => map.Preview(6));
});

Test("A wider roof does not hide objects on a raised floor in plan view", () =>
{
    var scene = Scene.Empty.Apply([
        new("box", Label:"roof", At:new(-80,-80,232), Size:new(160,160,8), Finish:"metal"),
        new("box", Label:"base", At:new(-64,-64,112), Size:new(128,128,8), Finish:"slab"),
        new("box", Label:"post", At:new(32,32,120), Size:new(8,8,112), Finish:"metal")]);
    Check(scene.PlanLevel() == 120 && Scene.Empty.PlanLevel() == 0);
});

Test("Contextual group edits preserve other objects and undo just one follow-up", () =>
{
    var m = MapSession.Create();
    SceneTools Ask(string request, int? scope = null) => new(m, m.Ask(m.Latest, request, scope).Revision);
    bool Stage(SceneTools tools, params object[] edits) => !tools.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = m.Latest, plan = "test", edits })).Error;
    void Finish(SceneTools tools) => Check(!tools.Invoke("finish_turn", JsonSerializer.SerializeToElement(new { revision = m.Latest, report = "done" })).Error);
    var t = Ask("Build");
    object Box(string label, int x) => new { op = "box", label, at = new[] { x, 0, 0 }, size = new[] { 16, 16, 16 }, finish = "tile" };
    Check(Stage(t, Box("A", 0), Box("B", 16), Box("C", 64)));
    Finish(t);
    var prior = m.Current();
    Throws<InvalidOperationException>(() => m.UndoRequest(prior.Revision));
    object Group(params int[] ids) => new { op = "translate", ids, offset = new[] { 16, 0, 0 } };
    t = Ask("Move them east", 1);
    Check(!Stage(t, Group(1, 2)) && m.Current().Scene.Objects.SequenceEqual(prior.Scene.Objects));
    m.Stop(prior.Revision + 1);
    Check(m.UndoRequest(m.Latest).Phase == "Review");
    t = Ask("Shift the first pair");
    Check(!Stage(t, Group(1, 1)));
    Check(Stage(t, Group(1, 2), Box("extra", -48)));
    var next = m.Current();
    Check(next.Used == 3 && next.Scene.Objects[1].At.X == 32 && prior.Scene.Objects[2] == next.Scene.Objects[2]);
    var data = JsonSerializer.Deserialize<JsonElement>(t.Invoke("inspect_map", JsonSerializer.SerializeToElement(new { })).Text);
    Check(data.GetProperty("thisRequest").GetProperty("changed").GetArrayLength() == 2);
    Check(data.GetProperty("context").EnumerateArray().Last().GetProperty("changes").GetProperty("added")[0].GetInt32() == 4);
    Finish(t);
    Throws<InvalidOperationException>(() => m.UndoRequest(next.Revision));
    var back = m.UndoRequest(m.Latest);
    Check(back.Scene.Objects.SequenceEqual(prior.Scene.Objects) && back.Scene.High == 4);
    Throws<InvalidOperationException>(() => m.UndoRequest(back.Revision));
    Check(Stage(Ask("Another"), Box("new", -32)) && m.Current().Scene.Objects.Last().Id == 5);
});

Test("Read-only grants allow inspection and reports but reject all writes", () =>
{
    var map = MapSession.Create();
    var ask = map.Ask(0, "Look only", readOnly: true);
    var tools = new SceneTools(map, ask.Revision);
    Check(JsonSerializer.Deserialize<JsonElement>(tools.Invoke("inspect_map", JsonSerializer.SerializeToElement(new { })).Text)
        .GetProperty("inspectionOnly").GetBoolean());
    Check(tools.Invoke("stage_changes", JsonSerializer.SerializeToElement(new
    {
        revision = 1,
        plan = "create",
        edits = new[]{
        new{op="box",label="floor",at=new[]{0,0,0},size=new[]{32,32,8},finish="metal"}}
    })).Error);
    Check(map.Current().Scene.Objects.Length == 0);
    Check(!tools.Invoke("finish_turn", JsonSerializer.SerializeToElement(new { revision = 2, report = "Inspected" })).Error);
});
Test("Disposable playtest shell retains geometry and rejects blocked, short or unsupported spawns", () =>
{
    var scene = Scene.Empty.Apply([
       new("box",Label:"platform",At:new(-100,-100,32),Size:new(200,200,8),Finish:"slab"),
       new("light",Label:"fixture",At:new(0,0,132),Finish:"warm",Power:250)]);
    Point a = new(-72, 0, 40), b = new(72, 0, 40);
    var trial = TrialWorld.Create(scene, a, b);
    Check(trial.Map.Brushes.Count == 7 && trial.Map.Entities.Count == 2 && trial.Map.Entities[0].Origin.Z == 48);
    Check(trial.Map.Brushes.Last().Min == scene.Objects[0].At);
    RoomInspection.Verify(Vmf.Serialize(trial.Map), trial.Map);
    Throws<ArgumentException>(() => TrialWorld.Create(scene, a, new(-40, 0, 40)));
    Throws<ArgumentException>(() => TrialWorld.Create(scene, a, new(99, 0, 40)));
    var blocked = scene.Apply([new("box", Label: "ceiling", At: new(-96, -24, 114), Size: new(48, 48, 8), Finish: "metal")]);
    Throws<ArgumentException>(() => TrialWorld.Create(blocked, a, b));
    Throws<ArgumentException>(() => TrialWorld.Create(scene, a, new(0, 10, 40)));
});

static Scene StandaloneScene()
{
    var edits = Room.Shell(256, 256, 128, 16).Select((b, i) => new Edit("box", Label: $"shell {i}", At: b.Min,
        Size: new(b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z), Finish: "brick")).ToList();
    edits.Add(new("spawn", Label: "spawn", At: new(-80, 0, 0), Finish: "east"));
    edits.Add(new("light", Label: "light", At: new(0, 0, 104), Finish: "cool", Power: 350));
    edits.Add(new("prop", Label: "package", At: new(-22, 50, 0), Finish: "crate"));
    return Scene.Empty.Apply(edits);
}
Test("Standalone source and compiled input are identical, including spawn and prop", () =>
{
    var scene = StandaloneScene();
    var check = scene.Diagnose();
    Check(check.ReadyForBuild && check.Min == new Point(-128, -128, 0) && check.Max == new Point(128, 128, 128));
    var trial = TrialWorld.Create(scene, new(-80, 0, 0), new(80, 0, 0));
    Check(Vmf.Serialize(trial.Map) == Vmf.Serialize(scene.Project()) && trial.Map.Brushes.Count == 6);
    Check(trial.Map.Entities[0].Origin == new Point(-80, 0, 8) && trial.Map.Entities[2].Origin == new Point(0, 72, 22));
    Throws<ArgumentException>(() => TrialWorld.Create(scene, new(-64, 0, 0), new(80, 0, 0)));
    var rotated = scene.Apply([new("face", 7, Finish: "south")]);
    Check(rotated.Project().Entities[0].Properties["angles"] == "0 270 0");
});
Test("One-unit slit yields a trace, fails direct build and can be closed by ID", () =>
{
    var scene = StandaloneScene();
    var open = scene.Apply([new("resize", 4, Size: new(16, 288, 127))]);
    var diagnosis = open.Diagnose();
    Check(!diagnosis.ReadyForBuild && diagnosis.LeakTrail.Last().X == 144 && diagnosis.LeakTrail.Last().Z == 127);
    Throws<ArgumentException>(() => TrialWorld.Create(open, new(-80, 0, 0), new(80, 0, 0)));
    var repaired = open.Apply([new("resize", 4, Size: new(16, 288, 128))]);
    Check(repaired.Diagnose().ReadyForBuild && repaired.Objects.SequenceEqual(scene.Objects));
    Check(!repaired.Apply([new("move", 8, At: new(200, 0, 90))]).Diagnose().ReadyForBuild);
});
Test("Spawn and prop diagnostics cover unsupported, duplicate and obstructed placements", () =>
{
    var scene = StandaloneScene();
    Check(!scene.Apply([new("spawn", Label: "extra", At: new(40, 0, 0), Finish: "west")]).Diagnose().ReadyForBuild);
    Check(!scene.Apply([new("move", 7, At: new(-80, 0, 1))]).Diagnose().ReadyForBuild);
    Check(!scene.Apply([new("move", 9, At: new(30, 0, 1))]).Diagnose().ReadyForBuild);
    Check(!scene.Apply([new("move", 9, At: new(-80, 0, 0))]).Diagnose().ReadyForBuild);
    Check(!scene.Apply([new("move", 9, At: new(110, 0, 0))]).Diagnose().ReadyForBuild);
    var blocked = scene.Apply([new("move", 9, At: new(-22, -22, 0))]);
    Check(blocked.Sweep(new(-80, 0, 0), new(80, 0, 0)).blockers.SequenceEqual([9]));
    Check(!blocked.Sweep(new(0, 0, 44), new(0, 0, 44)).supported);
    Throws<ArgumentException>(() => TrialWorld.Create(blocked, new(-80, 0, 0), new(80, 0, 0)));
    Throws<ArgumentException>(() => TrialWorld.Create(scene.Apply([new("remove", 7)]), new(-80, 0, 0), new(80, 0, 0)));
});
Test("Prop catalog and type boundaries reject injected paths or fabricated dimensions", () =>
{
    var scene = StandaloneScene();
    foreach (var key in SceneCatalog.Props)
    {
        var item = Scene.Empty.Apply([new("prop", Label: "object", At: default(Point), Finish: key)]);
        var projected = item.Project();
        Check(projected.Entities.Single().Properties["model"] == SceneCatalog.Prop(key).Model && projected.Brushes.Count == 0);
        RoomInspection.Verify(Vmf.Serialize(projected), projected);
    }
    Throws<ArgumentException>(() => scene.Apply([new("resize", 9, Size: new(1, 1, 1))]));
    Throws<ArgumentException>(() => scene.Apply([new("material", 9, Finish: "tile")]));
    Throws<ArgumentException>(() => scene.Apply([new("relight", 7, Finish: "warm", Power: 1)]));
    Throws<ArgumentException>(() => scene.Apply([new("prop", Label: "bad", At: default(Point), Finish: "../bad.mdl")]));
    Throws<ArgumentException>(() => scene.Apply([new("face", 7, Finish: "15")]));
    Throws<ArgumentException>(() => scene.Apply([new("paint", 1, Finish: "tools/sky", Face: "top")]));
});
Test("Individual face edits preserve other planes and reset on whole-brush refinish", () =>
{
    var scene = StandaloneScene();
    string[] names = ["west", "east", "south", "north", "bottom", "top"];
    for (int i = 0; i < 6; i++)
    {
        var painted = scene.Apply([new("paint", 1, Finish: "boards", Face: names[i])]);
        var map = painted.Project();
        var faces = map.Brushes.First().Faces;
        Check(faces[i].Material == SceneCatalog.Material("boards") && faces.Count(f => f.Material == SceneCatalog.Material("brick")) == 5);
        Check(painted.Objects.Skip(1).SequenceEqual(scene.Objects.Skip(1)));
        RoomInspection.Verify(Vmf.Serialize(map), map);
        Check(painted.Apply([new("material", 1, Finish: "brick")]).Objects.SequenceEqual(scene.Objects));
    }
});
Test("Oversized flood grids fail closed without preventing draft editing", () =>
{
    var scene = StandaloneScene();
    for (int i = 0; i < 2; i++) scene = scene.Apply(Enumerable.Range(i * 24, 24).Select(n => new Edit("box", Label: $"b{n}", At: new(200 + n * 2, 200 + n * 2, 200 + n * 2), Size: new(1, 1, 1), Finish: "slab")).ToArray());
    Check(scene.Diagnose().Issues.Any(issue => issue.Contains("complex")));
});
Test("Game feedback ties diagnostics to map, route light samples and physical prop IDs", () =>
{
    const string id = "gm_tower_000000000000";
    var scene = StandaloneScene();
    var client = JsonSerializer.SerializeToElement(new { map = id, light = Enumerable.Repeat(new[] { 1, 1, 1 }, 5) });
    var server = JsonSerializer.SerializeToElement(new
    {
        map = id,
        alive = true,
        grounded = true,
        spawn = new[] { -80, 0, 1 },
        distance = 1,
        mins = new[] { -16, -16, 0 },
        maxs = new[] { 16, 16, 72 },
        forward = true,
        reverse = true,
        supported = 9,
        props = new[] { new { model = Room.Crate, physics = true, at = new[] { 0, 72, 20 } } }
    });
    var check = GameCheck.Read(scene, new(-80, 0, 0), id, server, client);
    Check(check.Passed && check.VerifiedProps == 1 && check.RouteBrightness.Last() == 3);
    Throws<InvalidDataException>(() => GameCheck.Read(scene, new(-80, 0, 0), "different", server, client));
    var dark = JsonSerializer.SerializeToElement(new { map = id, light = Enumerable.Repeat(new[] { 0, 0, 0 }, 5) });
    var moved = scene.Apply([new("move", 9, At: new(70, 60, 0))]);
    var failure = GameCheck.Read(moved, new(-80, 0, 0), id, server, dark);
    Check(!failure.Passed && failure.VerifiedProps == 0 && failure.Issues.Any(x => x.Contains("#9")) && failure.Issues.Any(x => x.Contains("100%")));
});

Test("Automatic route follows spawn direction, finds a detour axis and reports a trapped player", () =>
{
    var scene = StandaloneScene();
    Check(scene.Diagnose().SuggestedEnd == new Point(104, 0, 0));
    var centered = scene.Apply([new("move", 7, At: default(Point)), new("remove", 9)]);
    Edit Wall(string name, int x, int y, int w, int d) => new("box", Label: name, At: new(x, y, 0), Size: new(w, d, 80), Finish: "metal");
    var east = centered.Apply([Wall("east", 48, -48, 8, 96)]);
    Check(east.Diagnose().SuggestedEnd == new Point(0, 104, 0));
    var trapped = east.Apply([Wall("west", -56, -48, 8, 96), Wall("north", -56, 48, 112, 8), Wall("south", -56, -56, 112, 8)]);
    Check(!trapped.Diagnose().ReadyForBuild && trapped.Diagnose().Issues.Single().Contains("64-unit"));
});
Test("Compiler filters and historical failure summaries do not forward log content", () =>
{
    Check(TrialCompiler.RejectLog("WARNING: secret file path") && !TrialCompiler.RejectLog("compiled 34 faces"));
    Check(TrialCompiler.FailureCode("a secret material not found", false, false) == "material");
    Check(TrialCompiler.FailureCode("arbitrary", true, true) == "leak");
    var session = MapSession.Create();
    var original = session.Current();
    var path = Path.Combine(MapSession.Root, session.Id, "failure-000000-20260101-000000-1234abcd-vbsp-leak.link");
    File.WriteAllText(path, original.Hash);
    var summary = JsonSerializer.Serialize(TrialFeedback.PastFailure(session, original));
    Check(summary.Contains("leak") && !summary.Contains(original.Hash) && !summary.Contains("1234abcd"));
    File.WriteAllText(path, new string('a', 64));
    Check(TrialFeedback.PastFailure(session, original) == null);
    Throws<OperationCanceledException>(() => TrialCompiler.Run(".", session, 0, true, null, null, _ => { }, new CancellationToken(true)).GetAwaiter().GetResult());
});
Test("Scoped agent face change survives reload and refuses a prop creation in the same batch", () =>
{
    var map = MapSession.Create();
    var init = new SceneTools(map, map.Ask(0, "Add one floor").Revision);
    var add = init.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 1, plan = "floor", edits = new[] { new { op = "box", label = "floor", at = new[] { 0, 0, 0 }, size = new[] { 64, 64, 8 }, finish = "slab" } } }));
    Check(!add.Error);
    Check(!init.Invoke("finish_turn", JsonSerializer.SerializeToElement(new { revision = 2, report = "done" })).Error);
    var scoped = new SceneTools(map, map.Ask(3, "Finish top", 1).Revision);
    var paint = new { op = "paint", id = 1, face = "top", finish = "boards" };
    Check(scoped.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 4, plan = "invalid", edits = new object[] { paint, new { op = "prop", at = new[] { 0, 0, 8 }, label = "cargo", finish = "crate" } } })).Error);
    Check(map.Current().Scene.Objects.Single().Paint == null);
    Check(!scoped.Invoke("stage_changes", JsonSerializer.SerializeToElement(new { revision = 5, plan = "finish", edits = new[] { paint } })).Error);
    Check(new MapSession(map.Id).Current().Scene.Objects.Single().Paint?.Top == "boards");
});

Test("Tiled hills retain their seam, support and identity across a flattened approach", () =>
{
    var s = Scene.Empty.Apply([
        new("terrain", Label:"ground", At:new(0,0,-16), Size:new(1024,512,16), Finish:"grass"),
        new("sculpt", 1, At:new(512,256,0), Size:new(448,256,48))]);
    var tiles = s.Project().Brushes;
    Check(tiles.Count == 2 && Enumerable.Range(0,9).All(y => tiles[0].Terrain!.Height(8,y) == tiles[1].Terrain!.Height(0,y)));
    Check(s.Surface(new(512,256,0)).Z == 48 && s.Sweep(new(64,256,0), new(960,256,0)) is {clear:true, supported:true});
    Check(s.Diagnose().Issues.Any(x => x.Contains("foundation")));
    var adjusted = s.Apply([new("flatten", 1, At:new(448,192,0), Size:new(128,128,0))]);
    Check(adjusted.Surface(new(512,256,0)).Z == 0 && adjusted.High == 1);
    Throws<ArgumentException>(() => adjusted.Apply([new("sculpt",1,At:new(0,0,0),Size:new(0,20,400))]));
    var steep = s.Apply([new("sculpt",1, At:new(512,256,0),Size:new(128,128,192))]);
    Check(steep.Sweep(new(64,256,0), new(960,256,0)).blockers.SequenceEqual([1]));
});
Test("Sky changes preserve geometry and require both real surfaces and installed aliases", () =>
{
    var s = StandaloneScene().Apply([new("material", 2, Finish:"sky")]);
    Check(!s.Diagnose().ReadyForBuild);
    s = s.Apply([new("environment",Label:"sun",At:new(80,0,96),Finish:"day")]);
    Check(s.Diagnose().ReadyForBuild);
    var changed = s.Apply([new("weather",10,Finish:"afternoon")]);
    Check(s.Objects.Take(9).SequenceEqual(changed.Objects.Take(9)) && changed.Project().Sky != s.Project().Sky);
    RoomInspection.Verify(Vmf.Serialize(changed.Project()), changed.Project());
    Throws<ArgumentException>(() => s.Apply([new("weather",10,Finish:"../external")]));
});
Test("Authored route reports the specific leg and prop, then accepts a targeted repair", () =>
{
    var s = StandaloneScene().Apply([new("waypoint",Label:"bend",At:new(0,0,0)),new("waypoint",Label:"goal",At:new(0,104,0))]);
    Check(s.Diagnose().Issues.Single().Contains("#10 → #11") && s.Diagnose().Issues.Single().Contains("#9"));
    var fixedScene = s.Apply([new("move",9,At:new(64,50,0))]);
    Check(fixedScene.Diagnose().ReadyForBuild);
    var w = TrialWorld.Create(fixedScene, new(-80,0,0), new(0,104,0));
    var walk = WalkPlan.Create(fixedScene,w.Start,w.End)!;
    Check(walk.Stops.Length == 3 && walk.Samples[walk.Corners[1]] == default);
    Throws<ArgumentException>(() => TrialWorld.Create(fixedScene, w.Start, new(0,0,0)));
});
Test("A walked route needs complete observations, safe transitions, sky and matching endpoints", () =>
{
    var scene = StandaloneScene().Apply([new("remove",9)]);
    const string map = "gm_tower_000000000001";
    var client = JsonSerializer.SerializeToElement(new {map, complete=true, light=Enumerable.Repeat(new[]{1,1,1},5)});
    var plan = new WalkPlan([new(-80,0,0), new(-48,0,0)], [new(-80,0,0), new(-64,0,4), new(-48,0,0)], [0,2],true);
    GameCheck Run(int visited = 3, int sky = 2, int height = 5, int end = -48)
    {
        var server = JsonSerializer.SerializeToElement(new
        {
            map, alive=true, grounded=true, spawn=new[]{-80,0,0}, distance=0, mins=new[]{-16,-16,0},
            maxs=new[]{16,16,72}, forward=true, reverse=true, supported=3, heights=new[]{0,height,0},
            visited, sky, peak=5, finish=new[]{end,0,0}
        });
        return GameCheck.Read(scene,plan.Stops[0],map,server,client,plan);
    }
    Check(Run().Passed && !Run(2).Passed && !Run(sky:0).Passed && !Run(height:24).Passed && !Run(end:0).Passed);
    Throws<InvalidDataException>(() => Run(4));
});
Test("Displacement carriers never close a missing foundation", () =>
{
    var s = Scene.Empty.Apply([
        new("terrain",Label:"ground",At:new(0,0,-16),Size:new(512,512,16),Finish:"grass"),
        new("box",Label:"lid",At:new(0,0,160),Size:new(512,512,16),Finish:"sky"),
        new("box",Label:"west",At:new(-16,0,-16),Size:new(16,512,176),Finish:"sky"),
        new("box",Label:"east",At:new(512,0,-16),Size:new(16,512,176),Finish:"sky"),
        new("box",Label:"south",At:new(0,-16,-16),Size:new(512,16,176),Finish:"sky"),
        new("box",Label:"north",At:new(0,512,-16),Size:new(512,16,176),Finish:"sky"),
        new("environment",Label:"sun",At:new(96,96,112),Finish:"cloud"),
        new("spawn",Label:"start",At:new(64,64,0),Finish:"east")]);
    Check(s.Diagnose().LeakTrail.Length>0);
    var sealedGround = s.Apply([new("box",Label:"base",At:new(0,0,-32),Size:new(512,512,16),Finish:"slab")]);
    Check(sealedGround.Diagnose().ReadyForBuild);
    var problem = sealedGround.Apply([new("sculpt",1,At:new(128,128,0),Size:new(320,320,48))]);
    Check(problem.Diagnose().Issues.Any(x => x.Contains("#8")));
    Check(problem.Apply([new("flatten",1,At:new(0,0,0),Size:new(128,128,0))]).Diagnose().ReadyForBuild);
});
Test("Agent can reshape an authorized hill without changing unrelated sky or props", () =>
{
    var s = MapSession.Create();
    var tools = new SceneTools(s,s.Ask(0,"Start a landscape").Revision);
    var add = tools.Invoke("stage_changes",JsonSerializer.Deserialize<JsonElement>("""
        {"revision":1,"plan":"ground and daylight","edits":[
        {"op":"terrain","label":"rise","at":[0,0,-16],"size":[1024,1024,16],"finish":"grass"},
        {"op":"environment","label":"sun","at":[24,24,256],"finish":"day"},
        {"op":"prop","label":"gear","at":[20,20,0],"finish":"bin"}]}
        """));
    Check(!add.Error);
    var before = s.Current().Scene;
    Check(!tools.Invoke("finish_turn",JsonSerializer.SerializeToElement(new{revision=2,report="Unfinished surroundings"})).Error);
    var scoped = new SceneTools(s,s.Ask(3,"Raise the hill",1).Revision);
    Check(scoped.Invoke("stage_changes",JsonSerializer.Deserialize<JsonElement>("""
        {"revision":4,"plan":"sky","edits":[{"op":"weather","id":2,"finish":"cloud"}]}
        """)).Error);
    Check(!scoped.Invoke("stage_changes",JsonSerializer.Deserialize<JsonElement>("""
        {"revision":5,"plan":"low rise","edits":[{"op":"sculpt","id":1,"at":[512,512,0],"size":[384,384,56]}]}
        """)).Error);
    var after = new MapSession(s.Id).Current().Scene;
    Check(after.Objects.Skip(1).SequenceEqual(before.Objects.Skip(1)) && after.Surface(new(512,512,0)).Z == 56);
});
Console.WriteLine($"{count - failed}/{count} checks passed.");
return failed == 0 ? 0 : 1;
