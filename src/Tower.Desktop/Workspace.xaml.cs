using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tower.Core;
using Tower.Hammer;
using Tower.Mapping;

namespace Tower.Desktop;

public partial class Workspace : Window
{
    private RoomPlan plan = new();
    private BuildRecord? source;
    private BuildRecord? revisionBase;
    private CancellationTokenSource? work;
    private bool ready, paused, closing, scanning;
    private bool exercise, pauseAtWalls;
    private const string History = ".local/chat.jsonl";
    private record Line(string Role, string Text);
    private record Choice(string Id, bool Inbox, string Title)
    {
        public override string ToString() => Title;
    }
    private Access Permission => Mode.SelectedItem is Access a ? a : Access.ReadOnly;
    private static SolidColorBrush ColorOf(string hex) => new((Color)ColorConverter.ConvertFromString("#" + hex));
    public Workspace()
    {
        InitializeComponent();
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Tower.slnx"))) folder = folder.Parent;
        Directory.SetCurrentDirectory(folder?.FullName ?? AppContext.BaseDirectory);
        Mode.ItemsSource = Enum.GetValues<Access>();
        Mode.SelectedItem = Access.Assisted;
    }

    private async void Load(object sender, RoutedEventArgs args)
    {
        var command = Environment.GetCommandLineArgs();
        bool render = command.Contains("--render") || command is [_, "--render-review", _];
        exercise = command is [_, "--exercise" or "--exercise-modes", _] or [_, "--exercise-offline"];
        if (exercise && command.Length == 2)
        {
            try { Preview(); await ExerciseOffline(); }
            catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
            finally { Close(); }
            return;
        }
        if (exercise) Offline.IsChecked = false;
        if (!render && !exercise && File.Exists(History))
        {
            try
            {
                foreach (var row in File.ReadLines(History).TakeLast(60))
                {
                    try
                    {
                        var line = JsonSerializer.Deserialize<Line>(row);
                        if (line?.Role == "Reset") Chat.Children.Clear();
                        else if (line is { Role: "You" or "Tower", Text: not null }) Say(line.Role, line.Text, false);
                    }
                    catch (JsonException) { }
                }
            }
            catch (IOException) { Activity.Text = "Conversation history unavailable."; }
        }
        Say("Tower", "Try Named spaces, then “Rename offices to admin” or “Route from foundry to store”. Send inspect to review the design.", false);
        if (render)
        {
            string sample = command.Length == 2 ? "Build space yard 896x896x384 then attach offices 512x896x256 east of yard then attach store 512x512x224 north of offices then attach workshop 896x512x320 west of store then connect workshop to yard with a 160-unit passage then give offices cool lighting then give yard daylight then add terrain to yard then subdivide terrain in yard then set sun to azimuth 225 elevation 35" :
                "Build a 768 by 640 by 320 hall with a central doorway, two windows, four pillars and stairs to a gallery.";
            Say("You", sample, false);
            plan = Planner.Parse(sample, plan);
            Offline.IsChecked = command.Length == 2;
            ready = true;
            Say("Tower", Planner.Describe(plan), false);
            Prompt.Clear();
            Editors.Text = "Choose a test editor";
            Link.Text = "Preview only";
            Preview();
            if (plan.Design != null)
            {
                Say("You", "Route from workshop to offices", false);
                ShowRoute("workshop", "offices", false);
            }
            if (command.Length == 3)
            {
                source = BuildRecord.Read(command[2]);
                plan = source.Plan;
                Preview();
                if (shots.Count < 2) throw new InvalidDataException("No staged capture to review.");
                PreviousShot(this, new RoutedEventArgs());
                NextShot(this, new RoutedEventArgs());
                ActionTitle.Text = "REVIEW   /   " + source.Id;
                Progress.Value = 100;
                Activity.Text = "Local capture history  /  " + source.Id;
                Link.Text = "Saved run";
            }
            UpdateLayout();
            var image = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(this);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            Directory.CreateDirectory("artifacts");
            using (var file = File.Create(command.Length == 3 ? "artifacts/studio6-review.png" : "artifacts/studio6-preview.png")) encoder.Save(file);
            Close();
            return;
        }
        Preview();
        await Scan();
        if (exercise)
        {
            try
            {
                Editors.SelectedItem = Editors.Items.Cast<LabEditor>().Single(x => x.Pid.ToString() == command[2]);
                if (Editors.SelectedItem == null) throw new InvalidOperationException("Dedicated lab unavailable.");
                if (command[1] == "--exercise-modes")
                {
                    await ExerciseModes();
                    return;
                }
                Provider.SelectedIndex = 1;
                Prompt.Text = "A 768 by 640 by 256 concrete room with four pillars";
                await SendRequest();
                if (!ready || plan != new RoomPlan(768, 640, 256, true)) throw new InvalidOperationException("Unexpected preview.");
                pauseAtWalls = true;
                await Construct(true, false);
                if (!paused || source?.Stage != 1 || source.Action != "Confirmed") throw new InvalidOperationException("No confirmed pause.");
                var prior = source;
                pauseAtWalls = false;
                await Construct(true, false);
                if (source?.Parent != prior.Id || source.Action != "Complete") throw new InvalidOperationException("Continuation did not finish.");
                File.WriteAllText(Path.Combine(source.Folder, "desktop-check.txt"), $"Paused {prior.Id}\nContinued {source.Id}\n{Planner.Describe(plan)}");
                Console.WriteLine($"Desktop pause {prior.Id} and continuation {source.Id} passed.");
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
            finally { Close(); }
        }
    }
    private void Say(string role, string message, bool save = true)
    {
        if (save && !exercise)
        {
            try
            {
                Directory.CreateDirectory(".local");
                File.AppendAllText(History, JsonSerializer.Serialize(new Line(role, message)) + "\n");
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { Activity.Text = "Could not save local chat."; }
        }
        if (role == "Reset") { Chat.Children.Clear(); return; }
        var block = new StackPanel();
        block.Children.Add(new TextBlock
        {
            Text = role.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = ColorOf(role == "Tower" ? "FFAA73" : "84DAC1"),
            Margin = new(0, 0, 0, 5)
        });
        block.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21, Foreground = ColorOf("E1E9EC") });
        Chat.Children.Add(new Border
        {
            Child = block,
            Background = ColorOf(role == "Tower" ? "1E292F" : "1A3332"),
            Padding = new(15, 11, 15, 13),
            Margin = role == "Tower" ? new(0, 0, 26, 10) : new(45, 0, 0, 10)
        });
        Scroll.ScrollToBottom();
    }
    private void Preview()
    {
        if (plan.BackgroundOnly()) Offline.IsChecked = true;
        ShowDiagram();
        var description = Planner.Describe(plan).Split('\n');
        Dimensions.Text = description[0]; Details.Text = description[1];
        Diagram.Show(plan);
        LabelProjection();
        Sequence.Text = string.Join("   →   ", plan.Batches().Select(x => x.Name));
        ActionTitle.Text = source == null ? "BUILD SEQUENCE" : $"RECOVER   /   {source.Id}";
        if (revisionBase != null)
        {
            ActionTitle.Text = "REVISION OF   /   " + revisionBase.Id;
            Sequence.Text = MapChange.Between(revisionBase.Plan, plan).Summary;
        }
        Progress.Value = 0;
        LoadShots();
        Buttons();
    }

    private void Buttons()
    {
        if (!IsInitialized || Policy == null) return;
        bool free = work == null && !scanning;
        Filmstrip.IsEnabled = free;
        bool mayEdit = free && !plan.BackgroundOnly() && Permission != Access.ReadOnly && Editors.SelectedItem is LabEditor;
        bool finished = source != null && source.Stage == plan.Batches().Count - 1;
        Editors.IsEnabled = Provider.IsEnabled = Mode.IsEnabled = Chips.IsEnabled = Prompt.IsEnabled = Send.IsEnabled =
            Records.IsEnabled = Refresh.IsEnabled = free;
        Review.IsEnabled = free && Records.Items.Count > 0;
        Resume.IsEnabled = mayEdit && source != null;
        Capture.IsEnabled = Camera.IsVisible && free || Resume.IsEnabled;
        bool staged = Offline.IsChecked == true;
        Offline.IsEnabled = free && !plan.BackgroundOnly();
        Reply.IsEnabled = Prompt.IsEnabled = free || staged;
        AssistantHelp.IsEnabled = free;
        Projection.IsEnabled = free && Camera.Visibility != Visibility.Visible;
        Build.IsEnabled = (mayEdit || staged && free && Permission != Access.ReadOnly && !plan.Marker) && ready && !finished;
        Build.Content = staged ? source != null ? "Continue on disk" : "Build in background" :
            source != null ? "Continue in copy" : "Approve and build";
        if (revisionBase != null)
        {
            Build.Content = "Save revision";
            Offline.IsEnabled = false;
        }
        RecordPanes.IsEnabled = Undo.IsEnabled = free && !finished && !staged;
        Pause.IsEnabled = work != null && ready;
        Stop.IsEnabled = work != null;
        Policy.Text = Permission switch
        {
            Access.ReadOnly => "Preview and inspect only. No Hammer commands.",
            _ when plan.BackgroundOnly() => "Terrain and daylight are available in background builds only.",
            _ when revisionBase != null => "Send “changes” for the object list. Saving this revision keeps the previous version intact.",
            _ when Personal => "Approval required. Borealis sends nothing. Your assistant’s privacy rules and costs apply if you share text.",
            Access.Autonomous when staged => "Sending a request starts a background build. Imported plans still need approval.",
            _ when staged => "Keyboard and mouse stay available. Open copy and Camera still require a hands-off live step.",
            Access.Restricted => "Limit of 512 × 512 × 256 inside a new test map. Approval required.",
            Access.Autonomous => "Sending a request starts a fresh build. Imported plans still need approval.",
            _ => "Only new test maps. Keep the mouse and keyboard still during construction."
        };
        Send.Content = Personal ? "Review reply" : plan.Design != null && (revisionBase ?? source) != null ?
            "Preview edit" : Permission == Access.Autonomous ? "Send and build" : "Send   ↗";
    }

    private bool Personal => Provider.SelectedIndex == 2;
    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Reply.Visibility = AssistantHelp.Visibility = Personal ? Visibility.Visible : Visibility.Collapsed;
        Prompt.Visibility = Chips.Visibility = Personal ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = Personal ? "Paste your assistant’s JSON here   ·   Local review only" : "Enter to send   ·   Shift + Enter for a new line";
        if (Personal) ShowInstructions(sender, e);
        Buttons();
    }
    private void ShowInstructions(object sender, RoutedEventArgs e)
    {
        Say("Tower", "Copy the instructions below into your chatbot and add your brief. Review what you share and any charges first. Paste only its JSON reply below. For a connected MCP client, use Refresh and Review instead.", false);
        Chat.Children.Add(new TextBox
        {
            Text = PersonalAssistant.Instructions,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = ColorOf("172F31"),
            Foreground = ColorOf("C6EEE1"),
            Padding = new(12),
            FontSize = 13,
            BorderThickness = new(0),
            Margin = new(0, 0, 10, 10),
            MaxHeight = 145,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        Scroll.ScrollToBottom();
    }
    private void LabelProjection()
    {
        Projection.Content = Diagram.Overhead ? "Cutaway" : "Floor plan";
        Badge.Text = Diagram.Overhead ? "TOP VIEW" : "CUTAWAY";
    }
    private void ChangeProjection(object sender, RoutedEventArgs e)
    {
        Diagram.Toggle();
        LabelProjection();
    }
    private void ContextChanged(object sender, SelectionChangedEventArgs e) => Buttons();
    private void ChangeBuild(object sender, RoutedEventArgs e) => Buttons();
    private readonly List<(string Path, string Label)> shots = [];
    private int shot;
    private void LoadShots()
    {
        shots.Clear();
        Filmstrip.Visibility = Visibility.Collapsed;
        if (source == null) return;
        var batches = source.Plan.Batches();
        void Add(string name, string title)
        {
            var path = Path.Combine(source.Folder, name);
            if (File.Exists(path)) shots.Add((path, title));
        }
        for (int i = 0; i < batches.Count; i++)
        {
            var title = batches[i].Name;
            if (source.Action == "Undone" && i > source.Stage) title += " (before Undo)";
            Add($"stage-{i}.bmp", title);
        }
        Add("undo.bmp", "After Undo");
        if (source.Action == "Captured") Add("pane.bmp", "Checkpoint copy");
        if (shots.Count > 0) ShowShot(-1);
    }
    private void ShowShot(int index)
    {
        if (shots.Count == 0) return;
        try
        {
            shot = (index + shots.Count) % shots.Count;
            ShowCamera(shots[shot].Path);
            Filmstrip.Visibility = Visibility.Visible;
            ShotLabel.Text = $"{shot + 1} / {shots.Count}    ·    {shots[shot].Label}";
            Badge.Text = "SAVED CAMERA";
        }
        catch (Exception e) { ShowDiagram(); Activity.Text = "Image unavailable. " + e.Message; }
    }
    private void PreviousShot(object sender, RoutedEventArgs e) => ShowShot(shot - 1);
    private void NextShot(object sender, RoutedEventArgs e) => ShowShot(shot + 1);
    private void ShowCamera(string file)
    {
        var img = new BitmapImage();
        img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(Path.GetFullPath(file));
        img.EndInit(); img.Freeze();
        Camera.Source = img;
        Diagram.Visibility = Visibility.Collapsed;
        Camera.Visibility = Visibility.Visible;
        Badge.Text = "HAMMER   /   CAPTURE";
        Capture.Content = "Plan";
    }
    private void ShowDiagram()
    {
        Camera.Visibility = Visibility.Collapsed;
        Diagram.Visibility = Visibility.Visible;
        Filmstrip.Visibility = Visibility.Collapsed;
        Capture.Content = "Camera";
    }
    private async void CaptureCopy(object sender, RoutedEventArgs e)
    {
        if (Camera.IsVisible) { ShowDiagram(); LabelProjection(); Buttons(); return; }
        await Construct(true, true, true);
    }
    private void ReloadRecords()
    {
        var choices = new List<(DateTime, Choice)>();
        if (Directory.Exists("artifacts/live"))
            foreach (string folder in Directory.EnumerateDirectories("artifacts/live"))
            {
                var file = Path.Combine(folder, "state.json");
                if (!File.Exists(file)) continue;
                var id = Path.GetFileName(folder);
                try
                {
                    var r = BuildRecord.Read(id);
                    choices.Add((File.GetLastWriteTimeUtc(file), new(id, false, $"{r.Action}  ·  {id}  /  {r.Stage + 1} of {r.Plan.Batches().Count}")));
                }
                catch (Exception) { choices.Add((File.GetLastWriteTimeUtc(file), new(id, false, "Check failed  ·  " + id))); }
            }
        if (Directory.Exists(AssistantTools.Inbox))
            foreach (string file in Directory.EnumerateFiles(AssistantTools.Inbox, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                choices.Add((File.GetLastWriteTimeUtc(file), new(id, true, $"Assistant request  ·  {id}")));
            }
        Records.ItemsSource = choices.OrderByDescending(x => x.Item1).Select(x => x.Item2).ToArray();
        Records.SelectedIndex = choices.Count == 0 ? -1 : 0;
    }
    private async Task Scan()
    {
        scanning = true; Buttons();
        try
        {
            ReloadRecords();
            var notes = new List<string>();
            var editors = await Task.Run(() => LiveTrial.Available((id, reason) => notes.Add($"{id} • {reason}")).ToArray());
            Editors.ItemsSource = editors;
            if (editors.Length == 1) Editors.SelectedIndex = 0;
            Link.Text = editors.Length == 0 ? "No eligible editor" : editors.Length == 1 ? "●  Connected" : "Select test editor";
            Activity.Text = editors.Length > 0 ? "Fresh maps only   /   Press Refresh to load new assistant requests." : notes.FirstOrDefault() ?? "Open an empty, restored stock Garry’s Mod Hammer and refresh.";
        }
        catch (Exception e) { Editors.ItemsSource = null; Activity.Text = e.Message; }
        finally { scanning = false; Buttons(); }
    }
    private async void Rescan(object sender, RoutedEventArgs args) => await Scan();
    private void NewChat(object sender, RoutedEventArgs args)
    {
        Say("Reset", ""); plan = new(); source = revisionBase = null; ready = false; Prompt.Clear(); Reply.Clear(); Preview();
        Say("Tower", "New plan. Start with a room size or choose Starter room.", false);
    }
    private void Example(object sender, RoutedEventArgs args)
    {
        Prompt.Text = (string)((Button)sender).Tag;
        Prompt.Focus(); Prompt.CaretIndex = Prompt.Text.Length;
    }
    private void Key(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        Submit(sender, e);
    }
    private async void Submit(object sender, RoutedEventArgs args) => await SendRequest();
    private void ShowRoute(string from, string to, bool remember)
    {
        if (plan.Design == null || source != null && (BuildRecord.Read(source.Id) != source ||
            source.Stage != plan.Batches().Count - 1))
            throw new ArgumentException("Choose a complete named plan to check a route.");
        var route = plan.Design.Project(plan).Routes.Find(from, to);
        ShowDiagram();
        Diagram.Trace(route);
        LabelProjection();
        Say("Tower", $"Planned route in gold\n{route.Summary}\nMeasured along the room centerlines. Gameplay remains untested.", remember);
        Activity.Text = "Route preview   /   No edits";
    }
    private async Task SendRequest()
    {
        if (work != null || scanning) return;
        if (Personal)
        {
            ready = false;
            source = revisionBase = null;
            try
            {
                plan = PersonalAssistant.Read(Reply.Text.Trim());
                ready = true;
                Preview();
                Reply.Clear();
                Say("Tower", "Assistant proposal · approval required\n" + Planner.Describe(plan));
                Activity.Text = "Proposal checked locally. Review the plan before building.";
            }
            catch (Exception e)
            {
                Say("Tower", "Reply refused. " + e.Message, false);
                Activity.Text = "No changes made. Correct the reply and try again.";
            }
            Buttons();
            return;
        }
        string text = Prompt.Text.Trim();
        if (text.Length == 0) return;
        Say("You", text); Prompt.Clear();
        bool hadPlan = ready;
        ready = false;
        using var cancel = new CancellationTokenSource();
        work = cancel; Buttons();
        bool start = false;
        try
        {
            if (text.ToLowerInvariant().TrimEnd('.', '?').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                is ["route", "from", var from, "to", var to])
            {
                ready = hadPlan;
                try { ShowRoute(from, to, true); }
                catch (ArgumentException e) { Say("Tower", e.Message); }
                return;
            }
            if (text.Equals("changes", StringComparison.OrdinalIgnoreCase))
            {
                ready = hadPlan;
                if (revisionBase == null) Say("Tower", "Propose an edit to a completed background design first.");
                else
                {
                    if (BuildRecord.Read(revisionBase.Id) != revisionBase) throw new InvalidDataException("Checkpoint changed. Review again.");
                    var diff = MapChange.Between(revisionBase.Plan, plan);
                    var lines = new List<string> { $"Compared with {revisionBase.Id}", diff.Summary };
                    lines.AddRange(diff.Renamed.Select(r => $"Rename #{r.Id} · {r.Before} → {r.After}"));
                    lines.AddRange(diff.Removed.Select(p => "Remove · " + p));
                    lines.AddRange(diff.Added.Select(p => "Add · " + p));
                    lines.AddRange(diff.Changed.Select(p => "Change · " + p));
                    Say("Tower", string.Join("\n", lines), false);
                }
                return;
            }
            if (text.Equals("inspect", StringComparison.OrdinalIgnoreCase))
            {
                ready = hadPlan;
                var current = source == null ? plan.At(plan.Batches().Count - 1) : BuildRecord.Read(source.Id).Plan.At(source.Stage);
                var camera = RoomInspection.SavedCamera(Vmf.Serialize(current));
                Say("Tower", $"{(source == null ? "Plan" : "Checkpoint " + source.Id)} • {current.Brushes.Count} brushes, {current.Brushes.Count * 6} faces and {current.Entities.Count} entities.\nSaved camera {camera.Position} toward {camera.Look}. The live view may differ.");
                if (plan.Design != null) Say("Tower", DesignRequests.Inspect(plan.Design));
                return;
            }
            bool local = Provider.SelectedIndex == 1;
            Activity.Text = local ? "Planning on this computer…" : "Validating the plan…";
            var prior = hadPlan || plan.Design != null ? plan : null;
            var proposal = local ? await Planner.LocalAsync(text, prior, cancel.Token) : Planner.Parse(text, prior);
            cancel.Token.ThrowIfCancellationRequested();
            if (proposal.Design != null && source != null)
            {
                if (source.Action != "Generated" || source.Plan.Design == null)
                    throw new InvalidOperationException("For named revisions, review a completed background design or start a new chat.");
                if (BuildRecord.Read(source.Id) != source) throw new InvalidDataException("Checkpoint changed. Review again.");
                revisionBase = source;
                Offline.IsChecked = true;
            }
            plan = proposal;
            source = null;
            ready = true;
            Preview();
            Say("Tower", Planner.Describe(plan) + (plan.Layout == null ? "" : "\nDashed paths are clear in the plan. Green marks spawn and orange marks the crate.") +
                (plan.Design != null ? "\n" + DesignRequests.Inspect(plan.Design) :
                hadPlan ? "\nThe revised plan starts in a new map." : ""));
            start = revisionBase == null && Permission == Access.Autonomous && (Editors.SelectedItem != null || Offline.IsChecked == true);
            Activity.Text = start ? "Starting a new build…" : "Plan ready   /   No editor changes yet";
        }
        catch (Exception e) { ready = false; Say("Tower", e.Message); Activity.Text = "Planning stopped. Previous plan retained."; }
        finally { work = null; Buttons(); if (closing) Close(); }
        if (start && !closing) await Construct(false, false);
    }

    private void ReviewRecord(object sender, RoutedEventArgs args)
    {
        if (Records.SelectedItem is not Choice c) return;
        ready = false; source = revisionBase = null;
        try
        {
            if (c.Inbox)
            {
                plan = AssistantTools.Import(c.Id);
                Say("Tower", "Assistant request ready for review. Approval is required.\n" + Planner.Describe(plan));
            }
            else
            {
                source = BuildRecord.Read(c.Id);
                plan = source.Plan;
                var note = plan.Design != null && source.Action == "Generated"
                    ? $"Focus on {plan.Design.Focus}. Send inspect or describe the next edit." +
                        (source.RevisionOf == null ? "" : $"\nPrevious revision · {source.RevisionOf}")
                    : plan.BackgroundOnly() ? "Continue on disk in a new run." :
                        "Open a copy to inspect it or continue in a fresh map. Any unconfirmed edits stay in the original editor.";
                Say("Tower", $"Last recorded action • {source.Action}\nCheckpoint • {plan.Batches()[source.Stage].Name}, {plan.At(source.Stage).Brushes.Count} brushes.\n{note}");
            }
            ready = true;
            Preview();
        }
        catch (Exception e) { Say("Tower", "Review refused. " + e.Message); Buttons(); }
    }

    private async void Approve(object sender, RoutedEventArgs args) => await Construct(true, false);
    private async void Copy(object sender, RoutedEventArgs args) => await Construct(true, true);
    private void Interrupt(object sender, RoutedEventArgs args) { paused = sender == Pause; work?.Cancel(); }
    private void OnClose(object? sender, CancelEventArgs e)
    {
        if (work == null) return;
        closing = true; e.Cancel = true; work.Cancel();
    }
    private async Task Construct(bool approved, bool copy, bool capture = false)
    {
        bool background = !copy && Offline.IsChecked == true;
        var target = Editors.SelectedItem as LabEditor;
        if (work != null || !ready || (!background && target == null)) return;
        ShowDiagram();
        using var cancel = new CancellationTokenSource();
        paused = false; work = cancel; Buttons();
        BuildRecord? active = null;
        try
        {
            Planner.Authorize(plan, Permission, approved);
            if (revisionBase != null && (!background || !approved))
                throw new InvalidOperationException("Review the background revision before saving.");
            var finish = capture ? Finish.CaptureCopy : copy ? Finish.OpenOnly : Undo.IsChecked == true ? Finish.UndoLast : Finish.Keep;
            if (!background)
            {
                Activity.Text = "Starting in 3 seconds   /   Keep mouse and keyboard still.";
                await Task.Delay(3000, cancel.Token);
            }
            var parent = source;
            var batches = plan.Batches();
            var recordPanes = !copy && !background && RecordPanes.IsChecked == true;
            void Update(BuildUpdate u) => Dispatcher.Invoke(() =>
            {
                active = u.State;
                var stage = u.State.Stage;
                ActionTitle.Text = $"{u.Event.ToUpperInvariant()}   /   {stage + 1} OF {batches.Count}";
                Activity.Text = $"{u.State.Id}   /   {u.Event}   /   {u.Note}";
                Progress.Value = 100d * (stage + 1) / batches.Count;
                if (u.Event == "Pane") ShowCamera(Path.Combine(u.State.Folder, u.Note));
                else if (Camera.Visibility != Visibility.Visible) Badge.Text = "CHECKPOINT   /   " + (stage + 1).ToString("00");
                Diagram.Show(plan, stage);
                if (pauseAtWalls && stage == 1 && u.Event == "Confirmed") Interrupt(Pause, new RoutedEventArgs());
            });
            var result = await Task.Run(() => revisionBase != null
                ? Construction.Revise(revisionBase, plan, cancel.Token, Update)
                : background
                ? Construction.Generate(plan, cancel.Token, Update, parent, 400)
                : Construction.Run(target!, plan, finish, cancel.Token, Update, parent, exercise ? 300 : 2200, recordPanes));
            source = result;
            revisionBase = null;
            if (background)
            {
                Say("Tower", $"Verified {plan.At(result.Stage).Brushes.Count} brushes on disk. Hammer was left alone.\nRun {result.Id}" +
                    (result.RevisionOf == null ? "" : $" · Revision of {result.RevisionOf}"));
                return;
            }
            if (capture)
            {
                Say("Tower", $"Camera pane captured from a new copy of checkpoint {parent!.Id}. Saved locally in run {result.Id}.");
                return;
            }
            string action = result.Action switch { "Undone" => "Final batch undone in Hammer.", "Opened" => "Checkpoint opened in a new document.", _ => "Room built in Hammer." };
            var map = plan.At(result.Stage);
            Say("Tower", $"{action} {map.Brushes.Count} brushes and {map.Entities.Count} entities verified. The live document is unsaved.\nRun {result.Id}");
        }
        catch (Exception e)
        {
            if (active != null) source = active;
            Activity.Text = paused ? "Paused   /   Original map left open" : "Stopped   /   No automatic replay";
            Say("Tower", (paused ? "Paused. " : e.Message + " ") + (active == null ? "No new checkpoint selected." : "Review " + active.Id + ". Continue in a new copy from the last confirmed stage. Check Hammer for any unconfirmed changes."));
        }
        finally
        {
            work = null;
            try { ReloadRecords(); LoadShots(); } catch (Exception e) { Activity.Text = e.Message; }
            Buttons(); if (closing) Close();
        }
    }
}
