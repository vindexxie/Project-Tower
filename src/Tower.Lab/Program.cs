using System.Text.Json;
using Tower.Core;
using Tower.Hammer;
using Tower.Mapping;

if (Console.IsInputRedirected) Console.InputEncoding = new System.Text.UTF8Encoding(false);
if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false);

try
{
    switch (args)
    {
        case ["revise", var baseId, var instruction]:
            var basis = BuildRecord.Read(baseId);
            var revised = Planner.Parse(instruction, basis.Plan);
            Planner.Authorize(revised, Access.Assisted, true);
            Construction.Revise(basis, revised, default, u => Console.WriteLine($"{u.State.Id} from {baseId} · {u.Note}"));
            Console.WriteLine(DesignRequests.Inspect(revised.Design!));
            return 0;
        case ["route", var routeId, var fromRoom, var toRoom]:
            var checkpoint = BuildRecord.Read(routeId);
            if (checkpoint.Plan.Design == null || checkpoint.Stage != checkpoint.Plan.Batches().Count - 1)
                throw new ArgumentException("Choose a complete named plan.");
            var route = checkpoint.Plan.Design.Project(checkpoint.Plan).Routes.Find(fromRoom.ToLowerInvariant(), toRoom.ToLowerInvariant());
            Console.WriteLine("Planned path · " + route.Summary);
            foreach (var leg in route.Links.SelectMany(l => l.Legs).Where(l => l.A != l.B))
                Console.WriteLine($"{leg.A} → {leg.B}");
            return 0;
        case ["compare-ids", var savedId]:
            var record = BuildRecord.Read(savedId);
            if (record.Action != "Saved" || record.Plan.Design == null || record.Stage != record.Plan.Batches().Count - 1)
                throw new ArgumentException("Choose a complete Hammer-saved named design.");
            var savedText = File.ReadAllText(Path.Combine(record.Folder, "hammer.vmf"));
            var objects = RoomInspection.CompareIds(savedText, record.Plan.At(record.Stage));
            foreach (var item in objects)
                Console.WriteLine($"{item.Planned.Path} · {item.Planned.Number} → {item.SavedId}");
            Console.WriteLine($"Historical snapshot · {objects.Count} matched · {objects.Count(o => o.Planned.Number != o.SavedId)} renumbered");
            return 0;
        case ["inspect-design", var designId]:
            var run = BuildRecord.Read(designId);
            Console.WriteLine(DesignRequests.Inspect(run.Plan.Design ?? throw new ArgumentException("Choose a named design.")));
            Console.WriteLine($"Focus {run.Plan.Design.Focus} · {run.Action} · stage {run.Stage} · previous {run.RevisionOf ?? "none"}");
            return 0;
        case ["background", var roomPrompt]:
            var backgroundPlan = Planner.Parse(roomPrompt);
            Planner.Authorize(backgroundPlan, Access.Assisted, true);
            Construction.Generate(backgroundPlan, default, u => Console.WriteLine($"{u.State.Id} {u.Event} {u.Note}"));
            return 0;
        case ["verify-plan", _, _]:
        case ["verify-plan", _, _, _]:
            var job = JsonSerializer.Deserialize<BuildRecord>(File.ReadAllBytes(args[1])) ?? throw new InvalidDataException("Missing plan.");
            if (job.Plan == null || job.Plan.Marker || job.Stage != job.Plan.Batches().Count - 1 || job.Action is not ("Saved" or "Generated"))
                throw new InvalidDataException("A complete, saved or generated room is required.");
            var inspectionPlan = RoomInspection.Verify(File.ReadAllText(args[2]), job.Plan.At(job.Stage));
            Console.WriteLine(inspectionPlan);
            if (args.Length == 4) Console.WriteLine(BspInspection.Verify(File.ReadAllBytes(args[3]), inspectionPlan.MapVersion, job.Plan));
            return 0;
        case ["diagnose-versions", var targetId, var saved]:
            Diagnostics.Compare(LiveTrial.Available().Single(e => e.Pid.ToString() == targetId), saved, Console.WriteLine);
            return 0;
        case ["compile-trial", var installation, var draftId, var draftRevision, "standalone" or "enclosed", .. var points]:
            if (points.Length is not (0 or 6)) throw new ArgumentException("Expected zero or six coordinates.");
            Point? Foot(int i) => points.Length == 0 ? null : new(int.Parse(points[i]), int.Parse(points[i + 1]), int.Parse(points[i + 2]));
            var compiled = await TrialCompiler.Run(installation, new MapSession(draftId), int.Parse(draftRevision),
                args[4] == "standalone", Foot(0), Foot(3), Console.WriteLine, default);
            Console.WriteLine(File.ReadAllText(Path.Combine(TrialBuild.Folder(compiled), "trial.receipt")));
            return 0;
        case ["prepare-trial" or "prepare-standalone", var buildId, var sourceId, var sourceRevision, var sx, var sy, var sz, var ex, var ey, var ez]:
            Console.WriteLine(JsonSerializer.Serialize(TrialBuild.Prepare(buildId, sourceId, int.Parse(sourceRevision),
                new(int.Parse(sx), int.Parse(sy), int.Parse(sz)), new(int.Parse(ex), int.Parse(ey), int.Parse(ez)), args[0] == "prepare-standalone")));
            return 0;
        case ["verify-trial" or "seal-trial", var trialBuild]:
            TrialBuild.Verify(trialBuild, args[0] == "seal-trial");
            if (args[0] == "seal-trial") TrialFeedback.Record(trialBuild);
            Console.WriteLine(File.ReadAllText(Path.Combine(TrialBuild.Folder(trialBuild), "trial.receipt")));
            return 0;
        case ["record-trial", var completed]:
            Console.WriteLine(JsonSerializer.Serialize(TrialFeedback.Record(completed)));
            return 0;
        case ["record-game", var played, var mapName]:
            var feedback = TrialFeedback.Record(played, mapName);
            Console.WriteLine(JsonSerializer.Serialize(feedback));
            return feedback.Game?.Passed == true ? 0 : 2;
        case ["agent-status", "chatgpt" or "api"]:
            using (var statusTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                var profile = args[1] == "chatgpt" ? CodexProfile.ChatGpt : CodexProfile.ApiKey;
                bool connected = await CodexAgent.ConnectedAsync(profile, statusTimeout.Token);
                Console.WriteLine(connected ? "Selected profile connected." : "Selected profile signed out.");
                return connected ? 0 : 2;
            }
        case ["agent-preview", var previewSession, var previewNumber, var previewPid]:
            var sourceScene = new MapSession(previewSession);
            var snapshot = sourceScene.Preview(int.Parse(previewNumber));
            var previewEditor = LiveTrial.Available().Single(e => e.Pid.ToString() == previewPid);
            using (var stopPreview = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
            {
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopPreview.Cancel(); };
                ScenePreview.Open(previewEditor, snapshot.Scene, snapshot.Hash, () =>
                {
                    if (sourceScene.Preview(snapshot.Revision).Hash != snapshot.Hash)
                        throw new InvalidDataException("Preview source changed.");
                }, stopPreview.Token);
            }
            return 0;
        case ["agent-tool", var sessionId, var grant, var tool]:
            var payload = JsonSerializer.Deserialize<JsonElement>(Console.ReadLine() ?? "{}");
            var response = await CodexAgent.LocalTool(new MapSession(sessionId), int.Parse(grant), tool, payload);
            Console.WriteLine(response.GetRawText());
            return 0;
        case ["agent-new", var goal]:
            var created = MapSession.Create();
            var first = created.Ask(0, goal);
            Console.WriteLine($"{created.Id} {first.Revision}");
            return 0;
        case ["agent-ask", var mapId, var rev, var goal]:
            var asked = new MapSession(mapId).Ask(int.Parse(rev), goal);
            Console.WriteLine($"{mapId} {asked.Revision}");
            return 0;
        case ["agent-mcp", _, _]:
        case ["mcp"]:
            var checkout = new DirectoryInfo(AppContext.BaseDirectory);
            while (checkout != null && !File.Exists(Path.Combine(checkout.FullName, "Tower.slnx"))) checkout = checkout.Parent;
            if (checkout == null) throw new InvalidOperationException("Run the MCP server from the Tower checkout.");
            Directory.SetCurrentDirectory(checkout.FullName);
            AssistantTools.Serve(Console.In, Console.Out, args.Length == 3 ? new SceneTools(new MapSession(args[1]), int.Parse(args[2])) : null);
            return 0;
        case ["plan", _]:
        case ["plan", _, "--local"]:
            var prompt = args[1];
            var draft = args.Length == 3 ? await Planner.LocalAsync(prompt, null, default) : Planner.Parse(prompt);
            Console.WriteLine(Planner.Describe(draft));
            if (draft.Design != null) Console.WriteLine(DesignRequests.Inspect(draft.Design));
            return 0;
        case ["editors"]:
            Console.WriteLine(JsonSerializer.Serialize(LiveTrial.Available((pid, reason) => Console.Error.WriteLine($"{pid} • {reason}"))));
            return 0;
        case ["build-room", var editorId, var taskName, .. var flags]:
            var editor = LiveTrial.Available().Single(e => e.Pid.ToString() == editorId);
            var parent = flags.FirstOrDefault(f => f.StartsWith("from=")) is string source ?
                BuildRecord.Read(source[5..]) : null;
            if (flags.Any(f => f is not ("pillars" or "marker" or "stop-test" or "disconnect-test" or "local" or "capture-stages") &&
                !f.StartsWith("from=") && !f.StartsWith("request=") && !f.StartsWith("redirect=")))
                throw new ArgumentException("Unknown build-room option.");
            var request = flags.SingleOrDefault(f => f.StartsWith("request="))?[8..];
            var redirect = flags.SingleOrDefault(f => f.StartsWith("redirect="))?[9..];
            if (parent != null && flags.Length != 1 || request == null && (redirect != null || flags.Contains("local")))
                throw new ArgumentException("Use a separate prompt to redirect. Checkpoint recovery always uses its stored plan.");
            var plan = parent?.Plan ?? new RoomPlan(Pillars: flags.Contains("pillars"), Marker: flags.Contains("marker"));
            if (request != null)
            {
                plan = flags.Contains("local") ? await Planner.LocalAsync(request, null, default) : Planner.Parse(request);
                if (redirect != null) plan = Planner.Parse(redirect, plan);
                Console.WriteLine(Planner.Describe(plan));
            }
            Planner.Authorize(plan, Access.Assisted, true);
            if (!Enum.GetNames<Finish>().Contains(taskName)) throw new ArgumentException("Choose Keep, UndoLast, Save, OpenOnly or CaptureCopy.");
            var finish = Enum.Parse<Finish>(taskName);
            using (var stop = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
                Construction.Run(editor, plan, finish, stop.Token, update =>
                {
                    Console.WriteLine($"{update.State.Id} {update.State.Stage} {update.Event} {update.Note}");
                    if (flags.Contains("disconnect-test") && update.Event == "Paste returned" && update.State.Stage == 1)
                        Environment.Exit(86); // Deliberate loss of this CLI alone before the confirmation.
                    if (flags.Contains("stop-test") && update.Event == "Confirmed") stop.Cancel();
                }, parent, 350, flags.Contains("capture-stages"));
            }
            return 0;
        case ["review-trial", var trialId]:
            var review = TrialReview.Read(trialId);
            Console.WriteLine($"Recorded outcome: {review.Outcome}. Last event: {review.LastStep}.");
            Console.WriteLine($"Last recorded solids: {review.LastSolids?.ToString() ?? "unknown"}. Undo: {review.Undo}.");
            if (review.Pending != null) Console.WriteLine($"Unconfirmed operation: {review.Pending}.");
            Console.WriteLine($"Disk: {review.Disk}. Last snapshot: {review.LastSnapshot ?? "none"}.");
            Console.WriteLine("Historical evidence only. Inspect Hammer for unsaved changes. Never replay a partial operation.");
            return review.Consistent ? 0 : 4;
        case ["brush-cycle", _, _]:
        case ["brush-cycle", _, _, _]:
            var mode = args.Length == 3 ? TrialMode.InMemory : args[3] switch
            {
                "--checkpoints" => TrialMode.Checkpoints,
                "--preserve" => TrialMode.PreservePriorEdit,
                _ => throw new ArgumentException("Use --checkpoints or --preserve.")
            };
            if (!int.TryParse(args[2], out var pid) || pid <= 0) throw new ArgumentException("Select a lab Hammer PID.");
            using (var cancellation = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
                LiveTrial.Run(args[1], pid, mode, cancellation.Token);
            }
            return 0;
        case ["probe"]:
            var editors = StockHammer.Inspect();
            Console.WriteLine(JsonSerializer.Serialize(new { editors }, new JsonSerializerOptions { WriteIndented = true }));
            return editors.Count == 1 && editors[0].Responding ? 0 : 2;
        case ["generate", var directory]:
            Directory.CreateDirectory(directory);
            Vmf.Create(Path.Combine(directory, "gm_tower_room.vmf"), Room.Demo());
            Console.WriteLine(Path.GetFullPath(Path.Combine(directory, "gm_tower_room.vmf")));
            return 0;
        case ["fixtures", var directory]:
            Directory.CreateDirectory(directory);
            var tag = Guid.NewGuid().ToString("N")[..12];
            Vmf.Create(Path.Combine(directory, $"tower_base_{tag}.vmf"), Room.Demo(false));
            Vmf.Create(Path.Combine(directory, $"tower_lamp_{tag}.vmf"), new Map([Room.Fixture()], []));
            Console.WriteLine(tag);
            return 0;
        case ["handshake", var gmod, var file]:
            var path = Path.GetFullPath(file);
            var exe = Path.GetFullPath(Path.Combine(gmod, "bin", "hammer.exe"));
            var expected = System.Text.Encoding.ASCII.GetBytes(Vmf.Serialize(Room.Demo(false)));
            if (!File.Exists(exe) || new FileInfo(path).Length != expected.Length ||
                !File.ReadAllBytes(path).SequenceEqual(expected))
                throw new ArgumentException("Use the configured game root and an untouched base fixture.");
            var result = StockHammer.CheckFixture(exe, path);
            Console.WriteLine(result);
            if (result.Begin == Reply.Unknown || (result.Begin == Reply.Accepted && result.End != Reply.Accepted))
                Console.Error.WriteLine("Session state uncertain. Inspect Hammer before continuing. Do not retry automatically.");
            return result.Completed ? 0 : 3;
        case ["verify", _]:
        case ["verify", _, _]:
            var inspection = RoomInspection.Verify(File.ReadAllText(args[1]));
            Console.WriteLine(inspection);
            if (args.Length == 3)
                Console.WriteLine(BspInspection.Verify(File.ReadAllBytes(args[2]), inspection.MapVersion));
            return 0;
        default:
            Console.Error.WriteLine("Tower.Lab agent-status chatgpt|api | agent-preview <session> <current-revision> <dedicated-hammer-pid>");
            Console.Error.WriteLine("Tower.Lab background <request> | inspect-design <id> | compare-ids <id> | route <id> <from> <to> | revise <id> <instruction>");
            Console.Error.WriteLine("Tower.Lab editors | plan <request> [--local] | build-room <lab-pid> Keep|Save|UndoLast|OpenOnly|CaptureCopy [from=<id>] | mcp | diagnose-versions <lab-pid> <saved-run>");
            Console.Error.WriteLine("Tower.Lab brush-cycle <gmod-root> <lab-pid> [--checkpoints|--preserve] | review-trial <id> | probe | verify <vmf> [bsp] | generate <output-directory> | fixtures <output-directory> | handshake <gmod-root> <base-vmf>");
            return 64;
    }
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException
    or OperationCanceledException or FormatException or TimeoutException or System.Runtime.InteropServices.COMException
    or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
