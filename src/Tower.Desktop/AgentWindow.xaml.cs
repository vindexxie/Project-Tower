using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tower.Core;
using Tower.Mapping;
using Brush = System.Windows.Media.Brush;

namespace Tower.Desktop;

public partial class AgentWindow : Window
{
    private readonly string[] args;
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private MapSession? session;
    private Snapshot? state;
    private int? ownGrant;
    private string? sharingSession;
    private int remaining;
    private long shareUntil;
    private bool CanShare => Cloud.IsChecked == true && session != null && sharingSession == session.Id &&
        remaining > 0 && Environment.TickCount64 < shareUntil;
    private void SharingStatus()
    {
        Share.Visibility = When(Cloud.IsChecked == true && session != null && !CanShare);
        Share.IsEnabled = !Busy;
        Revoke.Visibility = When(CanShare);
        if (CanShare) Revoke.Content = $"ChatGPT · {remaining} sends left · {Math.Ceiling((shareUntil - Environment.TickCount64) / 60000d)} min · Revoke";
    }
    private void RevokeSharing(object sender, RoutedEventArgs e)
    {
        remaining = 0; sharingSession = null; SharingStatus();
    }
    private void ApproveSharing(object sender, RoutedEventArgs e)
    {
        if (Busy || session == null || Cloud.IsChecked != true) return;
        if (MessageBox.Show(this, "Allow the next three ChatGPT sends in this chat for up to 15 minutes without another sharing prompt? Each send shares the instruction, draft objects, recent messages, map test summaries and tool feedback with OpenAI. Plan limits, credits and any enabled charges apply. No API fallback. Only Send starts a turn. You can revoke from the composer.",
            "Approve limited sharing?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        sharingSession = session.Id; remaining = 3; shareUntil = Environment.TickCount64 + 900000;
        SharingStatus(); Dismiss(this, new());
    }
    private void InspectChoice(object sender, RoutedEventArgs e)
    {
        if (InspectOnly.IsChecked == true) Limit.IsChecked = false;
        Limit.IsEnabled = InspectOnly.IsChecked != true;
    }
    private CancellationTokenSource? running;
    private readonly TextBlock stream = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray };
    private bool navOpen, mapOpen, closing, render;
    private bool Online => External.IsChecked != true;
    private CodexProfile Profile => Api.IsChecked == true ? CodexProfile.ApiKey : CodexProfile.ChatGpt;
    private bool Busy => running != null || state?.Active == true;
    private static Brush Ink(string rgb) => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + rgb));
    private static Visibility When(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public AgentWindow(string[] arguments)
    {
        args = arguments;
        render = args.FirstOrDefault() is "--agent-render" or "--agent-test" or "--agent-queue";
        InitializeComponent();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Tower.slnx"))) root = root.Parent;
        Directory.SetCurrentDirectory(root?.FullName ?? AppContext.BaseDirectory);
        View.Picked = p =>
        {
            Limit.IsChecked = false;
            Limit.Tag = p?.Id;
            Limit.Visibility = When(p != null && !Busy);
            Limit.Content = $"Only edit preview object #{p?.Id}";
            Selected.Text = p == null ? "Select an object   ·   Scroll to zoom" :
            $"#{p.Id}  {p.Label}  ·  {p.Kind}  ·  {p.Finish}" + (p.Size is { } size ? $"  ·  {size.X} × {size.Y} × {size.Z}" : p.Kind == "light" ? $"  ·  {p.Power}" : "");
        };
        poll.Tick += (_, _) => Guard(() =>
        {
            if (sharingSession != null) SharingStatus();
            if (session != null && session.Latest != state?.Revision) ShowState(session.Current());
            if (state?.Active == true && state.Expired()) StopDraft();
        });
    }

    private async void Load(object sender, RoutedEventArgs e)
    {
        try
        {
            NewChat(this, new()); Choose(this, new());
            if (render)
            {
                if (args[0] == "--agent-test")
                {
                    Directory.SetCurrentDirectory(Directory.CreateTempSubdirectory("Tower-Checks-").FullName);
                    Exercise(); Close(); return;
                }
                var mode = args[0] == "--agent-queue" ? "external" : args.Last();
                if (mode == "external" && args[0] == "--agent-queue")
                {
                    // UI harness: real external client supplies every design decision.
                    // No model, map operations or approval are scripted here.
                    External.IsChecked = true; Choose(this, new());
                    poll.Start();
                    foreach (var prompt in args.Skip(1))
                    {
                        Input.Text = prompt; Submit(this, new());
                        if (session == null || state?.Active != true) throw new InvalidOperationException("Queue refused.");
                        Console.WriteLine($"{session.Id} {state.Revision}");
                        Console.Out.Flush();
                        var deadline = DateTime.UtcNow.AddMinutes(4);
                        while (state.Active && DateTime.UtcNow < deadline && !closing) await Task.Delay(200);
                        if (state.Phase != "Review" || closing) throw new InvalidOperationException("Missing review.");
                    }
                    poll.Stop();
                }
                else if (mode is not ("empty" or "wide" or "compact" or "plan" or "settings" or "api" or "narrow" or "final" or "first")) throw new ArgumentException("Invalid view.");
                else if (mode != "empty")
                {
                    session = new MapSession(args[1]);
                    ShowState(session.Read(int.Parse(args[2])));
                    LoadRecent();
                }
                if (mode == "compact") { Width = 960; Height = 700; }
                if (mode == "narrow") { Width = 540; Height = 700; }
                if (mode == "plan") ToggleProjection(this, new());
                if (mode == "api") { Api.IsChecked = true; Choose(this, new()); }
                if (mode is "settings" or "api") Settings(this, new());
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                Feed.ScrollToBottom();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var image = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(this);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                Directory.CreateDirectory("artifacts");
                using (var file = File.Create($"artifacts/tower11-{mode}.png")) encoder.Save(file);
                Close();
            }
            else
            {
                poll.Start();
                if (args is ["--session", var id])
                {
                    var existing = new MapSession(id);
                    var current = existing.Current();
                    session = existing;
                    ShowState(current);
                    LoadRecent();
                    ToggleProjection(this, new());
                }
                Input.Focus();
            }
        }
        catch (Exception ex)
        {
            if (render) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; Close(); }
            else Notice.Text = ex.Message;
        }
    }

    private void Exercise()
    {
        External.IsChecked = true; Choose(this, new());
        Input.Text = "A small place to sit and rest";
        Submit(this, new());
        if (session == null || state?.Active != true || !Stop.IsVisible) throw new InvalidOperationException("Failed to queue.");
        Cancel(this, new());
        if (state.Phase != "Stopped") throw new InvalidOperationException("Cancellation failed.");
        Input.Text = "Continue";
        Submit(this, new());
        var current = session.Current();
        var t = new SceneTools(session, current.Revision);
        var batch = t.Invoke("stage_changes", System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            revision = current.Revision,
            plan = "test",
            edits = new[] { new { op = "box", label = "Seat", at = new[] { 0, 0, 0 }, size = new[] { 64, 24, 16 }, finish = "concrete" } }
        }));
        if (batch.Error) throw new InvalidOperationException(batch.Text);
        t.Invoke("finish_turn", System.Text.Json.JsonSerializer.SerializeToElement(new { revision = session.Latest, report = "draft" }));
        ShowState(session.Current());
        if (!Accept.IsEnabled || state.Phase != "Review") throw new InvalidOperationException("Missing approval.");
        Input.Text = "Try a follow-up";
        Submit(this, new());
        Cancel(this, new());
        if (!UndoRequest.IsVisible) throw new InvalidOperationException("No follow-up recovery.");
        UndoFollowUp(this, new());
        if (state.Phase != "Review" || state.Scene.Objects.Length != 1) throw new InvalidOperationException("Earlier draft lost.");
        Approve(this, new());
        Revert(this, new());
        if (state.Scene.Objects.Length != 0) throw new InvalidOperationException("Restore failed.");
        Discard(this, new());
        if (session.Current().Scene.Objects.Length != 1 || state.Phase != "Ready") throw new InvalidOperationException("Recovery failed.");
        Cloud.IsChecked = true; Choose(this, new());
        if (CanShare) throw new InvalidOperationException("Unexpected prior consent.");
        sharingSession = session.Id; remaining = 3; shareUntil = Environment.TickCount64 + 900000;
        SharingStatus();
        if (!CanShare || !Revoke.IsVisible) throw new InvalidOperationException("Missing sharing controls.");
        remaining = 0;
        if (CanShare) throw new InvalidOperationException("Exhausted consent.");
        remaining = 2; shareUntil = 0;
        if (CanShare) throw new InvalidOperationException("Expired consent.");
        shareUntil = Environment.TickCount64 + 900000;
        Api.IsChecked = true; Choose(this, new());
        if (CanShare || remaining != 0) throw new InvalidOperationException("Switched profile retained consent.");
        InspectOnly.IsChecked = true; InspectChoice(this, new());
        if (Limit.IsEnabled) throw new InvalidOperationException("Inspection and edit scopes conflict.");
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void Resized(object sender, SizeChangedEventArgs e) => LayoutPanes();
    private void LayoutPanes()
    {
        if (ChatPane == null) return;
        bool compact = ActualWidth < 910;
        bool nav = (ActualWidth >= 1130) ^ navOpen;
        bool right = !compact || mapOpen;
        NavColumn.Width = new GridLength(nav ? 206 : 0);
        ChatColumn.Width = new GridLength(compact && right ? 0 : 1, GridUnitType.Star);
        MapColumn.Width = compact ? new GridLength(right ? 1 : 0, GridUnitType.Star) : new GridLength(Math.Clamp((ActualWidth - (nav ? 206 : 0)) * 0.44, 368, 680));
        ChatPane.Visibility = When(!compact || !right);
        Sidebar.Visibility = When(nav);
        MapPane.Visibility = When(right);
        OpenMap.Visibility = Back.Visibility = When(compact);
        if (compact && nav && !right)
        {
            MapPane.Visibility = Visibility.Collapsed;
            ChatPane.Margin = new Thickness(10, 16, 10, 16);
        }
        else ChatPane.Margin = new Thickness(ActualWidth < 1100 ? 16 : 26, 18, ActualWidth < 1100 ? 16 : 26, 20);
    }
    private void ToggleNav(object sender, RoutedEventArgs e) { navOpen = !navOpen; LayoutPanes(); }
    private void ToggleMap(object sender, RoutedEventArgs e) { mapOpen = !mapOpen; navOpen = false; LayoutPanes(); }
    private void ToggleProjection(object sender, RoutedEventArgs e)
    {
        View.Toggle();
        ViewToggle.Content = View.Plan ? "3D view" : "Floor plan";
        Source.Text = View.Plan ? "Floor plan  ·  North up" : "Generated view";
    }
    private void Settings(object sender, RoutedEventArgs e)
    {
        AccountButtons(false);
        SharingStatus();
        Overlay.Visibility = Visibility.Visible;
        Sidebar.IsEnabled = ChatPane.IsEnabled = MapPane.IsEnabled = false;
    }
    private void Dismiss(object sender, RoutedEventArgs e)
    {
        KeyInput.Clear();
        Overlay.Visibility = Visibility.Collapsed;
        Sidebar.IsEnabled = ChatPane.IsEnabled = MapPane.IsEnabled = true;
        Input.Focus();
    }
    private void Choose(object sender, RoutedEventArgs e)
    {
        RevokeSharing(this, new());
        Account.Text = "";
        KeyInput.Clear();
        bool api = Profile == CodexProfile.ApiKey;
        Provider.Content = !Online ? "External MCP  ⌄" : api ? "API · paid  ⌄" : "ChatGPT  ⌄";
        SignIn.Content = api ? "Save key" : "Sign in with ChatGPT";
        SignOut.Content = api ? "Remove key" : "Sign out";
        AccountControls.Visibility = When(Online);
        KeyPanel.Visibility = When(api);
    }
    private void OpenLegacy(object sender, RoutedEventArgs e) { Dismiss(sender, e); new Workspace().Show(); }
    private void Typing(object sender, TextChangedEventArgs e) => Placeholder.Visibility = When(Input.Text.Length == 0);
    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Submit(this, new()); }
    }
    private void LoadRecent()
    {
        Recent.Children.Clear();
        IEnumerable<MapSession> sessions = render ? (session == null ? [] : [session]) : MapSession.Recent().Take(40);
        foreach (var item in sessions)
        {
            try
            {
                if (item.Latest == 0) continue;
                var label = item.Read(1).Message;
                var text = new TextBlock { Text = label.ReplaceLineEndings(" "), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
                var b = new Button
                {
                    Content = text,
                    ToolTip = label,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = item.Id == session?.Id ? Ink("203B42") : Brushes.Transparent,
                    FontWeight = FontWeights.Normal,
                    Padding = new(9, 9, 9, 9)
                };
                b.Click += (_, _) => Guard(() =>
                {
                    if (running != null) return;
                    var snapshot = item.Current();
                    RevokeSharing(this, new());
                    ownGrant = null; session = item; Notice.Text = ""; Input.Clear(); navOpen = false; LayoutPanes();
                    stream.Text = ""; ShowState(snapshot);
                    if (!View.Plan && snapshot.Scene.Objects.Any(o => o.Kind == "spawn")) ToggleProjection(this, new());
                    LoadRecent();
                });
                Recent.Children.Add(b);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
            { Recent.Children.Add(new TextBlock { Text = "Unavailable session", Foreground = Ink("FFBA8C") }); }
        }
    }

    private void NewChat(object sender, RoutedEventArgs e)
    {
        if (running != null) return;
        RevokeSharing(this, new());
        ownGrant = null; session = null; state = null; Input.Clear(); Notice.Text = "";
        navOpen = mapOpen = false; LayoutPanes();
        TitleText.Text = "New chat"; Welcome.Visibility = Visibility.Visible;
        Dialogue.Children.Clear(); View.Set(Scene.Empty); Status.Text = "No map yet";
        Play.Visibility = Compile.Visibility = Diagnosis.Visibility = Evidence.Visibility = Visibility.Collapsed;
        Counts.Text = "New local session  ·  Hammer disconnected"; Diff.Text = TurnDiff.Text = "";
        LoadRecent(); Buttons();
    }
    private void Buttons()
    {
        SharingStatus();
        InspectOnly.IsEnabled = !Busy;
        if (state == null) UndoRequest.Visibility = Visibility.Collapsed;
        NewSession.IsEnabled = Recent.IsEnabled = !Busy;
        Send.Visibility = When(!Busy);
        Stop.Visibility = When(Busy && !testing);
        Play.IsEnabled = !Busy;
        Stop.IsEnabled = Busy && running?.IsCancellationRequested != true;
        Provider.IsEnabled = !Busy;
        Compile.IsEnabled = !Busy;
        UndoRequest.IsEnabled = !Busy;
        Accept.Visibility = When(state?.Phase == "Review");
        Accept.IsEnabled = running == null;
        Reject.Visibility = When(state?.Phase is "Stopped" or "Review");
        Reject.IsEnabled = running == null;
        Restore.Visibility = When(state is { Phase: "Ready", Revision: > 0 });
        Restore.IsEnabled = running == null;
        Empty.Visibility = When((state?.Scene.Objects.Length ?? 0) == 0);
        Selected.Visibility = When(Empty.Visibility == Visibility.Collapsed);
        ObjectPanel.Visibility = When(state != null);
        Placeholder.Text = state == null ? "Describe what you’d like to build…" : Busy ? "Draft your next instruction…" : "Ask for a change or an inspection…";
    }
    private static TextBlock Text(string s, string color, int size = 14) => new() { Text = s, Foreground = Ink(color), FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size + 7 };
    private void ShowState(Snapshot next)
    {
        var map = session!;
        var history = map.History(next, 48).Reverse().ToArray();
        var old = map.Read(next.Basis).Scene.Objects;
        var now = next.Scene.Objects;
        var turn = history.LastOrDefault(h => h.Event == "User");
        TurnDiff.Text = "";
        bool followUp = next.Pending && next.Event is not ("Restored" or "UndoRequest") && turn != null && turn.Revision > next.Basis + 1;
        UndoRequest.Visibility = When(followUp && !next.Active);
        UndoRequest.IsEnabled = running == null;
        if (followUp && turn != null)
        {
            var earlier = turn.Scene.Objects;
            int same = earlier.Intersect(now).Count();
            int updated = now.Count(p => earlier.Any(o => o.Id == p.Id && p != o));
            TurnDiff.Text = $"Last request   ·   {now.Length - same - updated} added   ·   {updated} changed   ·   {earlier.Length - same - updated} removed   ·   {same} kept";
        }
        var added = now.Where(p => !old.Any(o => o.Id == p.Id)).ToArray();
        var changed = now.Where(p => old.Any(o => o.Id == p.Id && p != o)).ToArray();
        var removed = old.Where(p => !now.Any(o => o.Id == p.Id)).ToArray();
        state = next;
        Welcome.Visibility = Visibility.Collapsed;
        TitleText.Text = map.Read(1).Message.ReplaceLineEndings(" ");
        TitleText.ToolTip = TitleText.Text;
        var trial = TrialFeedback.Latest(map, next);
        Play.Visibility = When(trial is { SameScene: true, Standalone: true } && next.Phase is "Review" or "Ready");
        View.Set(next.Scene, trial);
        Dialogue.Children.Clear();
        StackPanel? steps = null;
        foreach (var h in history.Where(h => h.Event != "Created"))
        {
            if (h.Event == "Batch")
            {
                if (steps == null)
                {
                    steps = new StackPanel { Margin = new(14, 8, 0, 0) };
                    Dialogue.Children.Add(new Expander
                    {
                        Header = "Construction steps",
                        Content = steps,
                        IsExpanded = next.Active,
                        Foreground = Ink("97E5ED"),
                        Margin = new(0, 0, 0, 18)
                    });
                }
                var step = Text("✓   " + h.Message, "B6C3CA", 13);
                step.Margin = new(0, 3, 0, 7); steps.Children.Add(step); continue;
            }
            steps = null;
            if (h.Event == "User")
                Dialogue.Children.Add(new Border
                {
                    Padding = new(16, 12, 16, 12),
                    Background = Ink("25363C"), BorderBrush = Ink("51E5F5"), BorderThickness = new(0,0,2,0),
                    Margin = new(34, 0, 0, 22),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Child = Text(h.Message, "F4F4F5", 15)
                });
            else
            {
                bool report = h.Event == "Report";
                var title = Text(report ? "Borealis" : h.Event, h.Event == "Rejected" ? "FFAC79" : report ? "51E5F5" : "97E5ED", 13);
                title.FontWeight = FontWeights.SemiBold;
                Dialogue.Children.Add(title);
                var body = Text(h.Message, report ? "E3E7EA" : "B2BBC4", report ? 15 : 13);
                body.Margin = new(0, 4, 10, 22);
                Dialogue.Children.Add(body);
            }
        }
        if (next.Active || running != null && ownGrant != null)
        {
            Dialogue.Children.Add(stream);
            if (running == null)
            {
                Dialogue.Children.Add(Text("Waiting for an assistant. Share these details only with a trusted local MCP client. Stop ends access.", "83DDE6"));
                var cmd = Path.GetFullPath("artifacts/CLI/Tower.Lab.exe");
                var parameters = System.Text.Json.JsonSerializer.Serialize(new { command = cmd, args = new[] { "agent-mcp", map.Id, (next.Revision - next.Attempts).ToString() } });
                Dialogue.Children.Add(new TextBox { Text = parameters, IsReadOnly = true, Foreground = Ink("BFCAD2"), Margin = new(0, 10, 0, 16) });
            }
        }
        Feed.ScrollToBottom();
        Status.Text = next.Phase switch { "Working" => "Building a draft", "Review" => "Ready for review", "Stopped" => "Draft paused", _ => "Saved locally" };
        Counts.Text = $"Rev {next.Revision}   ·   {now.Length} objects   ·   {now.Count(p => p.Kind == "prop")} props" +
            (now.FirstOrDefault(p => p.Kind == "environment") is { } env ? $"   ·   {env.Finish} sky" : "");
        var check = next.Scene.Diagnose();
        Compile.Visibility = When(check.ReadyForBuild && next.Phase is "Review" or "Ready");
        Diagnosis.Visibility = When(now.Length > 0);
        Diagnosis.Foreground = Ink(check.ReadyForBuild ? "91E0C9" : "FFC18D");
        Diagnosis.Text = check.ReadyForBuild ? $"Draft checks passed   ·   {Math.Max(1, now.Count(p => p.Kind == "waypoint"))} route segments   ·   {(next.Active ? "In progress" : next.Phase == "Stopped" ? "Paused" : trial?.SameScene == true ? "Review results" : "Ready to compile")}" :
            !now.Any(p => p.Kind == "spawn") ? "Open study   ·   No player start" : check.Issues.FirstOrDefault();
        Diagnosis.ToolTip = string.Join("\n", check.Issues);
        Evidence.Visibility = When(trial != null);
        if (trial != null)
        {
            string result = trial.Game == null ? "Compiled" : trial.Game.Passed ? "Game route passed" : "Game check failed";
            Evidence.Text = $"{result}   ·   Rev {trial.Revision}   ·   {(trial.SameScene ? trial.Standalone ? "Standalone" : "Test enclosure" : "Draft since changed")}";
            if (trial.Game is { Issues.Length: > 0 } failed) Evidence.Text += "\n" + failed.Issues[0];
            if (trial.Game is { Visited: > 0 } walk)
                Evidence.Text += $"\n{walk.Visited} stations reached   ·   {walk.SkySamples} under sky   ·   {walk.VerifiedProps} props";
            Evidence.ToolTip = string.Join(" → ", (trial.Route ?? [trial.From, trial.To]).Select(p => p.ToString())) + "\n" + (trial.Game == null ? "No game report" :
                $"{trial.Game.VerifiedProps} physics props verified\nRoute light (RGB sum)   " +
                string.Join("  ·  ", trial.Game.RouteBrightness.Select(n => n.ToString("F2"))) + "\n" + string.Join("\n", trial.Game.Issues));
        }
        Diff.Text = next.Pending ? $"Draft   ·   {added.Length} added   ·   {changed.Length} changed   ·   {removed.Length} removed" : "No pending changes";
        ObjectList.Text = string.Join("\n", now.Concat(removed).Select(p =>
            $"{(removed.Contains(p) ? "−" : added.Contains(p) ? "+" : changed.Contains(p) ? "~" : "·")}  #{p.Id}  {p.Label}  ·  {p.Kind}  ·  {p.Finish}  ·  {p.At} " +
            (p.Size is { } size ? $" / {size.X} × {size.Y} × {size.Z}" : p.Kind == "light" ? $" / {p.Power}" : "") +
            (p.Ground is { } g ? $"   ·   Rise {g.Radii.Z}   ·   {g.Width / 512 * (g.Depth / 512)} tiles" : "") +
            (p.Paint == null ? "" : "\n    " + string.Join(" · ", new[] { ("west", p.Paint.West), ("east", p.Paint.East), ("south", p.Paint.South), ("north", p.Paint.North), ("top", p.Paint.Top), ("bottom", p.Paint.Bottom) }.Where(f => f.Item2 != null).Select(f => f.Item1 + " " + f.Item2)))));
        Buttons();
    }
    private bool testing;
    private async void PlayDraft(object sender, RoutedEventArgs e)
    {
        if (Busy || session == null || state == null || !Play.IsVisible) return;
        var map = session;
        var revision = state.Revision;
        try
        {
            var trial = TrialFeedback.Latest(map, state);
            if (trial is not { Standalone: true, SameScene: true, LocalBuild: string build })
                throw new InvalidOperationException("Compile this draft again before testing.");
            var root = gameRoot ?? File.ReadAllText(".local/gmod-root.txt").Trim();
            var hint = Path.Combine(AppContext.BaseDirectory, "pwsh.txt");
            var shell = File.Exists(hint) ? File.ReadAllText(hint).Trim() :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            var script = Path.GetFullPath("scripts/Playtest-Trial.ps1");
            if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(shell) || !File.Exists(shell) ||
                Path.GetFileName(shell) != "pwsh.exe" || !File.Exists(Path.Combine(root, "gmod.exe")))
                throw new InvalidOperationException("Check the game installation and package.");
            if (System.Diagnostics.Process.GetProcessesByName("gmod").Length > 0 || System.Diagnostics.Process.GetProcessesByName("hl2").Length > 0)
                throw new InvalidOperationException("A game is already running. Finish it yourself before testing.");
            string detail = trial.Route != null ?
                "Borealis will walk the player along the route and save up to four local game views. Leave controls idle. Movement input interrupts the walk." :
                "Borealis will sample light and collision at the start and along the route.";
            if (MessageBox.Show(this, $"Test compiled revision {trial.Revision} in single-player Sandbox?\n\n{root}\n\n" +
                $"A new local map stays installed. A temporary map-specific script records test results. {detail} The game stays open for you to explore. No online send.\n\nLocal runner\n{shell}\n{script}",
                "Start local game test?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (map.Current().Revision != revision || TrialFeedback.Latest(map, state)?.LocalBuild != build)
                throw new InvalidOperationException("The draft or build changed. Review it again.");
            var info = new System.Diagnostics.ProcessStartInfo(shell)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-NoProfile", "-File", script, "-GameRoot", root, "-Build", build }
            };
            testing = true;
            running = new CancellationTokenSource();
            Buttons();
            Notice.Text = "Starting the game test. Keep controls idle while Borealis checks the route. Allow several minutes.";
            using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(output, error);
            Notice.Text = process.ExitCode == 0 ? "Game test passed. Explore the installed map in Garry’s Mod." :
                "Game test incomplete. Review the result and any open game before trying again.";
        }
        catch (Exception ex) { Notice.Text = ex is InvalidOperationException ? ex.Message : "Game test unavailable. Check the package and game folder."; }
        finally
        {
            testing = false;
            running?.Dispose(); running = null;
            Guard(() => { ShowState(map.Current()); Buttons(); });
        }
    }

    private string? gameRoot;
    private async void CompileDraft(object sender, RoutedEventArgs e)
    {
        if (Busy || session == null || state == null || !Compile.IsVisible) return;
        var map = session;
        var revision = state.Revision;
        try
        {
            const string local = ".local/gmod-root.txt";
            if (gameRoot == null && File.Exists(local) && new FileInfo(local).Length < 1024)
                gameRoot = File.ReadAllText(local).Trim();
            if (gameRoot == null || !File.Exists(Path.Combine(gameRoot, "gmod.exe")))
            {
                var select = new Microsoft.Win32.OpenFolderDialog { Title = "Choose your trusted GarrysMod installation containing gmod.exe" };
                if (select.ShowDialog(this) != true) return;
                gameRoot = select.FolderName;
            }
            if (MessageBox.Show(this, $"Compile a separate local copy of revision {revision} with VBSP, VVIS and VRAD from this trusted game installation?\n\n{gameRoot}\n\nNo game launch, changes in Hammer or online request.",
                "Compile standalone map?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (map.Current().Revision != revision) throw new InvalidOperationException("The draft changed. Review it again.");
            running = new CancellationTokenSource();
            var token = running.Token;
            Buttons();
            var result = await Task.Run(() => TrialCompiler.Run(gameRoot, map, revision, true, null, null,
                message => Dispatcher.InvokeAsync(() => { if (!closing && !token.IsCancellationRequested) Notice.Text = message; }), token));
            Notice.Text = $"Compiled revision {revision} in artifacts/{result}.";
        }
        catch (OperationCanceledException) { Notice.Text = "Compilation stopped. Draft preserved."; }
        catch (Exception ex) { gameRoot = null; Notice.Text = ex is ArgumentException or InvalidOperationException or InvalidDataException ? ex.Message : "Compile failed. Check the game installation and build logs."; }
        finally
        {
            running?.Dispose(); running = null;
            if (closing) Close();
            else Guard(() => { ShowState(map.Current()); Buttons(); });
        }
    }
    private void UndoFollowUp(object sender, RoutedEventArgs e) => Guard(() => ShowState(session!.UndoRequest(state!.Revision)));
    private void Approve(object sender, RoutedEventArgs e) => Guard(() => ShowState(session!.Accept(state!.Revision)));
    private void Discard(object sender, RoutedEventArgs e) => Guard(() => ShowState(session!.Discard(state!.Revision)));
    private void Revert(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var prev = session!.History(state!, 1001).Skip(1).First(p => p.Phase == "Ready" && !p.Scene.Objects.SequenceEqual(state!.Scene.Objects));
        ShowState(session.Restore(state!.Revision, prev.Revision));
    });

    private void AccountButtons(bool working)
    {
        SharingStatus();
        SignIn.IsEnabled = CheckAccount.IsEnabled = SignOut.IsEnabled = Cloud.IsEnabled = External.IsEnabled = Api.IsEnabled = KeyInput.IsEnabled = !Busy;
        Done.IsEnabled = Legacy.IsEnabled = !working;
        CancelLogin.Visibility = When(working);
    }
    private async void Login(object sender, RoutedEventArgs e)
    {
        if (Busy || !Online) return;
        var profile = Profile;
        bool api = profile == CodexProfile.ApiKey;
        bool logout = sender == SignOut, check = sender == CheckAccount;
        if (!check) RevokeSharing(this, new());
        using var cts = running = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        AccountButtons(true);
        Account.Text = logout ? "Disconnecting…" : check ? "Checking the selected profile…" :
            api ? "Saving key with Codex…" : "Complete sign-in in your browser.";
        Buttons();
        try
        {
            if (logout)
            {
                await Task.Run(() => CodexAgent.LogoutAsync(profile, cts.Token));
                Account.Text = api ? "Key removed." : "Signed out of Borealis’s ChatGPT profile.";
            }
            else
            {
                if (!check)
                {
                    if (api)
                    {
                        var key = KeyInput.Password;
                        KeyInput.Clear();
                        await Task.Run(() => CodexAgent.ConnectKeyAsync(key, cts.Token));
                    }
                    else await Task.Run(() => CodexAgent.LoginAsync(cts.Token));
                }
                bool connected = await Task.Run(() => CodexAgent.ConnectedAsync(profile, cts.Token));
                Account.Text = connected ? api ? "Key stored. API access is untested until you send." : "Signed in with ChatGPT." :
                    api ? "No key stored." : "Signed out. Sign in with ChatGPT to continue.";
            }
        }
        catch (OperationCanceledException) { Account.Text = "Account action stopped. Check status before continuing."; }
        catch (ArgumentException) { Account.Text = "Enter an OpenAI API key in the masked field."; }
        catch (Exception) { Account.Text = "Could not connect. Check your Codex installation, sign-in method and Windows credential store."; }
        finally
        {
            KeyInput.Clear(); running = null; AccountButtons(false); Buttons();
            if (closing) Close();
        }
    }
    private async void Submit(object sender, RoutedEventArgs e)
    {
        if (Busy || string.IsNullOrWhiteSpace(Input.Text) || Overlay.IsVisible) return;
        bool online = Online;
        var profile = Profile;
        bool api = profile == CodexProfile.ApiKey;
        bool shared = online && !api && CanShare;
        if (online && !shared && MessageBox.Show(this,
            "Send this instruction, draft objects, recent messages, map test summaries and tool feedback to OpenAI through Codex? No Hammer files or screenshots are attached.\n\n" +
            (api ? "Your API key will be used. API usage is billed separately from ChatGPT." :
            "Uses your ChatGPT allowance and any enabled credits or charges. Borealis cannot guarantee a zero cost. No API key will be used."),
            api ? "Approve API usage?" : "Share this turn with ChatGPT?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Notice.Text = ""; stream.Text = "";
        var prompt = Input.Text;
        bool readOnly = InspectOnly.IsChecked == true;
        var selection = Limit.IsChecked == true ? (int?)Limit.Tag : null;
        var revision = state?.Revision ?? 0;
        try
        {
            if (online)
            {
                running = new CancellationTokenSource();
                var check = running.Token;
                Input.IsReadOnly = true;
                Notice.Text = "Checking your Codex connection…";
                Buttons();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(check);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                if (!await Task.Run(() => CodexAgent.ConnectedAsync(profile, timeout.Token)))
                {
                    Notice.Text = api ? "Add your API key in Settings first." : "Sign in with ChatGPT in Settings first.";
                    Settings(this, new());
                    Account.Text = Notice.Text;
                    return;
                }
                check.ThrowIfCancellationRequested();
            }
            session ??= MapSession.Create();
            if (shared)
            {
                if (!CanShare) throw new InvalidOperationException("Sharing expired. Please send again to confirm.");
                remaining--; SharingStatus();
            }
            var ask = session.Ask(revision, prompt, selection, readOnly);
            ownGrant = ask.Revision;
            Input.Clear(); Input.IsReadOnly = false;
            ShowState(ask); LoadRecent();
            if (!online) return;
            var token = running!.Token;
            IMapAgent agent = new CodexAgent(profile);
            await Task.Run(() => agent.RunAsync(session, ask.Revision, part => Dispatcher.InvokeAsync(() =>
            {
                if (closing || token.IsCancellationRequested || running?.Token != token) return;
                if (part.Status != null) Notice.Text = part.Status;
                if (part.Text != null && stream.Text.Length < 16000) { stream.Text += part.Text; Feed.ScrollToBottom(); }
            }), token));
            Notice.Text = "";
        }
        catch (Exception ex)
        {
            RevokeSharing(this, new());
            if (!closing) Notice.Text = ex is OperationCanceledException ? running?.IsCancellationRequested == true ?
                "Stopped. Your draft is preserved." : "Connection timed out. Check your account in Settings." :
                ex is InvalidOperationException or ArgumentException or TimeoutException ? ex.Message : "Could not complete the turn. Check your local session and provider.";
            if (running != null) StopDraft();
        }
        finally
        {
            Input.IsReadOnly = false;
            running?.Dispose(); running = null;
            if (online) ownGrant = null;
            if (closing) Close();
            else Guard(() => { if (session != null && session.Latest > 0) ShowState(session.Current()); Buttons(); AccountButtons(false); });
        }
    }
    private void StopDraft()
    {
        if (session == null || state?.Active != true) return;
        Guard(() =>
        {
            var current = session.Current();
            if (current.Active && current.Revision - current.Attempts == state.Revision - state.Attempts)
                ShowState(session.Stop(current.Revision - current.Attempts));
        });
    }
    private void Cancel(object sender, RoutedEventArgs e)
    {
        RevokeSharing(this, new());
        running?.Cancel();
        if (running != null) { Stop.IsEnabled = false; Notice.Text = "Stopping…"; }
        if (running == null || ownGrant != null && ownGrant == state?.Revision - state?.Attempts) StopDraft();
    }
    private void ClosingAgent(object? sender, CancelEventArgs e)
    {
        if (testing) { e.Cancel = true; Notice.Text = "Waiting for the game report and temporary script cleanup."; return; }
        closing = true; poll.Stop();
        if (running != null) { e.Cancel = true; Cancel(this, new()); return; }
        if (ownGrant != null && ownGrant == state?.Revision - state?.Attempts) Cancel(this, new());
    }
}
