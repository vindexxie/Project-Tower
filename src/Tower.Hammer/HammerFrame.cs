using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static Tower.Hammer.BrushCycle;
using static Tower.Hammer.Windows;

namespace Tower.Hammer;

// English stock GMod Hammer. All handles come from a single, explicitly identified process.
internal sealed class HammerFrame
{
    private const uint Command = 0x111, MdiActive = 0x229, MdiActivate = 0x222;
    private readonly Process process;
    private readonly nint frame, client, status;
    private readonly Dictionary<nint, string> documents = [];
    private readonly Action interrupted;
    private nint active;
    private readonly HashSet<nint> owned = [];

    private void RequireOwned()
    {
        Guard();
        Require(owned.Contains(active), "Only documents opened in this run can be edited.");
    }

    internal static bool Caption(string title, string path)
    {
        string name = Path.GetFileName(path);
        return title.Equals(name, StringComparison.OrdinalIgnoreCase) ||
               title.Equals(path, StringComparison.OrdinalIgnoreCase) ||
               (title.StartsWith(path + " - ", StringComparison.OrdinalIgnoreCase) &&
               title[(path.Length + 3)..] is "Front" or "Side" or "Right" or "Top" or "Textured" or "Textured Shaded" or "Camera");
    }

    // Existing documents never become write targets. At least one recognized lab run is
    // required for a nonempty process so even a similarly named Phase 0 map is excluded.
    internal static bool Eligible(IEnumerable<string> paths, string artifacts)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (path == "Messages") continue;
            var file = Path.GetFileName(path);
            if (!names.Add(file)) return false;
            var match = Regex.Match(file, @"\Atower_(?:base|lamp|marker|set[1-6])_([0-9a-f]{12})\.vmf\z");
            if (!match.Success) return false;
            if (path != file && !Path.GetFullPath(path).StartsWith(Path.GetFullPath(artifacts) +
                Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            string run = Path.Combine(artifacts, "live", match.Groups[1].Value);
            string expected = Path.GetFullPath(Path.Combine(run, file));
            if ((file != path && !string.Equals(path, expected, StringComparison.OrdinalIgnoreCase)) ||
                !File.Exists(expected) || !File.Exists(Path.Combine(run, "events.jsonl"))) return false;
        }
        return true;
    }

    internal HammerFrame(Process owner, Action check)
    {
        process = owner;
        interrupted = check;
        frame = TopLevel(owner.Id).Single(h => Class(h) == "VALVEWORLDCRAFT");
        Require(Title(frame).StartsWith("Hammer (Garry's Mod)", StringComparison.Ordinal), "Not stock GMod Hammer.");
        client = Children(frame).Single(h => Class(h) == "MDIClient");
        status = Children(frame).Single(h => Class(h) == "msctls_statusbar32");
        active = Send(client, MdiActive);
        foreach (var child in Children(client))
        {
            var label = Title(child);
            if (label != "Messages")
            {
                var match = Regex.Match(label, @"^(?<path>(?:[A-Za-z]:\\.*\\)?tower_(?:base|lamp|marker|set[1-6])_[0-9a-f]{12}\.vmf)(?: - .+)?$");
                Require(match.Success, "A non-lab document is open. Use an empty or dedicated test editor.");
                label = match.Groups["path"].Value;
            }
            documents.Add(child, label);
        }
        Require(Eligible(documents.Values, "artifacts"), "Use an empty editor or a dedicated Brush Lab instance.");
        Guard();
    }

    private void Bound(nint handle)
    {
        Require(!process.HasExited && handle != 0 && Pid(handle) == process.Id,
            "Editor disconnected or a window changed processes.");
    }

    private void CheckFrame()
    {
        interrupted();
        Bound(frame);
        Bound(client);
        Require(!IsIconic(frame), "Test editor is minimized.");
        Require(IsWindowVisible(frame) && GetParent(client) == frame, "Unavailable test editor.");
    }

    internal static void CheckHandles(IReadOnlyCollection<nint> known, IReadOnlyCollection<nint> actual, nint expected, nint active)
    {
        Require(known.Count == actual.Count && known.ToHashSet().SetEquals(actual), "Document set changed during the operation.");
        Require(expected == active && (active == 0 || known.Contains(active)), "The active Hammer document changed.");
    }

    private void CheckDocument(nint expected)
    {
        var current = Children(client);
        CheckHandles(documents.Keys, current, expected, Send(client, MdiActive));
        foreach (var (window, path) in documents)
        {
            Bound(window);
            Require(Caption(Title(window), path), "A document changed identity.");
        }
        Require(Send(client, MdiActive) == expected, "The active Hammer document changed.");
        if (expected != 0 && documents.TryGetValue(expected, out string? file) && file != "Messages")
        {
            const string prefix = "Hammer (Garry's Mod) - ";
            var title = Title(frame);
            Require(!IsIconic(expected) && IsWindowVisible(expected) && title.StartsWith(prefix, StringComparison.Ordinal) &&
                Caption(title[prefix.Length..], file), "Frame and active document disagree.");
        }
    }

    internal void Guard()
    {
        CheckFrame();
        var others = TopLevel(process.Id).Where(h => h != frame).ToList();
        if (others.Count > 0 || !IsWindowEnabled(frame))
        {
            var kind = others.Count == 1 && Class(others[0]) == "#32770" && Title(others[0]) is "Open" or "Paste Special" or "Map Information"
                ? Title(others[0]) : "unrecognized";
            throw new InvalidOperationException($"Editor busy. Extra windows: {others.Count}. Dialog: {kind}.");
        }
        CheckDocument(active);
        interrupted();
    }

    private sealed record Entry(int Id, string Label, bool Enabled);

    private List<Entry> Menu(string name)
    {
        Guard();
        nint menu = GetMenu(frame);
        var position = Items(menu).Single(i => MenuLabel(menu, i) == name);
        var sub = GetSubMenu(menu, position);
        // Let the MFC document update its dynamic labels and enable/disable states.
        Send(frame, 0x117, (nuint)sub, position);
        var entries = new List<Entry>();
        foreach (int i in Items(sub))
        {
            int id = GetMenuItemID(sub, i);
            if (id <= 0) continue;
            if (name == "File" && id >= 0xE110) continue; // Skip recent files.
            entries.Add(new(id, MenuLabel(sub, i), (GetMenuState(sub, i, 0x400) & 3) == 0));
        }
        return entries;
    }

    private int Resolve(string menu, string name)
    {
        if (name != "Open...") RequireOwned();
        var entry = Menu(menu).SingleOrDefault(e => e.Label == name);
        if (entry?.Enabled != true) throw new IOException($"Unavailable Hammer command {menu} / {name}.");
        Guard();
        return entry.Id;
    }

    internal History History()
    {
        var items = Menu("Edit");
        var undo = items.Single(e => e.Id == 0xE12B);
        var redo = items.Single(e => e.Id == 0xE12C);
        Require(items.Any(e => e.Label == "Disable Undo/Redo"), "Undo support is unavailable.");
        return new(undo.Label, undo.Enabled, redo.Label, redo.Enabled);
    }

    private void Wait(Func<bool> predicate, string description, int ms = 5000, Func<string>? detail = null)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            CheckFrame();
            if (predicate()) return;
            Thread.Sleep(35);
        } while (clock.ElapsedMilliseconds < ms);
        throw new IOException($"Timed out waiting for {description}. {detail?.Invoke()} Inspect the editor before another trial.");
    }

    private nint Dialog(string menu, string item, string caption)
    {
        var id = Resolve(menu, item);
        interrupted();
        Require(PostMessageW(frame, Command, (nuint)id, 0), "Dialog request failed.");
        nint dialog = 0;
        Wait(() =>
        {
            var others = TopLevel(process.Id).Where(w => w != frame).ToList();
            if (others.Count == 0) return false;
            Require(others.Count == 1 && Class(others[0]) == "#32770" && Title(others[0]) == caption,
                $"Unexpected window while waiting for {caption}.");
            dialog = others[0];
            return IsWindowEnabled(dialog) && !IsWindowEnabled(frame);
        }, caption);
        CheckModal(dialog, caption);
        return dialog;
    }

    private void CheckModal(nint dialog, string caption)
    {
        CheckFrame();
        Bound(dialog);
        Require(IsWindowEnabled(dialog) && !IsWindowEnabled(frame) && GetParent(dialog) == frame &&
            Title(dialog) == caption && TopLevel(process.Id).Where(w => w != frame).SequenceEqual([dialog]),
            $"Unexpected modal state for {caption}.");
        CheckDocument(active);
    }

    private nint Field(nint dialog, int id, string kind)
    {
        nint field = Children(dialog, true).Single(h => IsWindowVisible(h) && GetDlgCtrlID(h) == id && Class(h) == kind);
        Bound(field);
        return field;
    }

    private void Accept(nint dialog, string caption, string button)
    {
        nint ok = Field(dialog, 1, "Button");
        Require(Text(ok).Replace("&", "") == button && IsWindowEnabled(ok), $"Unexpected {caption} confirmation.");
        CheckModal(dialog, caption);
        interrupted();
        Send(dialog, Command, 1, 0, 10000);
        Wait(() => !IsWindowVisible(dialog) && IsWindowEnabled(frame), $"{caption} to finish", 10000);
    }

    internal nint Open(string path)
    {
        var dialog = Dialog("File", "Open...", "Open");
        var field = Field(dialog, 1148, "Edit");
        Require(Text(field).Length == 0, "Unexpected text in Open dialog.");
        TypePath(field, path);
        Accept(dialog, "Open", "Open");
        nint created = 0;
        Wait(() =>
        {
            var added = Children(client).Except(documents.Keys).ToArray();
            if (added.Length == 0) return false;
            Require(added.Length == 1, "Ambiguous new document.");
            created = added[0];
            return Send(client, MdiActive) == created && Caption(Title(created), path);
        }, "a fresh VMF document", 10000);
        documents.Add(created, path);
        owned.Add(created);
        active = created;
        Guard();
        return created;
    }

    internal void Activate(nint window)
    {
        Guard();
        Require(owned.Contains(window), "Target was not opened by this trial.");
        Send(client, MdiActivate, (nuint)window);
        active = window;
        Guard();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadState
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, Menu, Move, Caret;
        internal int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadState info);
    private nint FocusedView()
    {
        RequireOwned();
        var context = new ThreadState { Size = (uint)Marshal.SizeOf<ThreadState>() };
        uint thread = Native.GetWindowThreadProcessId(frame, out _);
        if (thread == 0 || !GetGUIThreadInfo(thread, ref context) || context.Focus == 0 ||
           !Children(active, true).Contains(context.Focus)) return 0;
        Bound(context.Focus);
        Guard();
        return context.Focus;
    }
    internal string ActiveView()
    {
        var view = FocusedView();
        return view == 0 ? "No independently confirmed viewport focus" : $"MDI {active} / focused child {view} / {Class(view)} / control {GetDlgCtrlID(view)}";
    }
    internal (byte[] Pixels, int Pane) Capture()
    {
        var view = FocusedView();
        Require(view != 0 && Class(view).StartsWith("Afx:", StringComparison.Ordinal) &&
            IsWindowVisible(view), "No matching focused test pane. Capture refused.");
        var splitter = GetParent(view);
        Bound(splitter);
        int[] paneIds = [59648, 59649, 59664, 59665];
        var panes = Children(splitter).Where(c => IsWindowVisible(c) && paneIds.Contains(GetDlgCtrlID(c))).ToList();
        Require(panes.Contains(view) && panes.All(c => Class(c).StartsWith("Afx:", StringComparison.Ordinal) &&
            Pid(c) == process.Id) && panes.Select(GetDlgCtrlID).Order().SequenceEqual(paneIds),
            "Expected the four map panes under one splitter. Capture refused.");
        var camera = panes.Single(p => GetDlgCtrlID(p) == 59648);
        var originalPanes = panes.OrderBy(GetDlgCtrlID).ToArray();
        void VerifyCamera()
        {
            var current = Children(splitter).Where(c => IsWindowVisible(c) && paneIds.Contains(GetDlgCtrlID(c)));
            Require(FocusedView() == view && GetParent(camera) == splitter && IsWindowVisible(camera) &&
                GetDlgCtrlID(camera) == 59648 && current.OrderBy(GetDlgCtrlID).SequenceEqual(originalPanes) &&
                originalPanes.Select(GetDlgCtrlID).SequenceEqual(paneIds), "Pane changed.");
            Bound(camera);
        }
        var bytes = WindowCapture.Read(frame, camera, VerifyCamera);
        return (bytes, GetDlgCtrlID(camera));
    }

    internal MapStats Statistics()
    {
        nint dialog = Dialog("Map", "Show Information", "Map Information");
        int Value(int id) => int.Parse(Text(Field(dialog, id, "Static")), System.Globalization.CultureInfo.InvariantCulture);
        nint materials = Field(dialog, 1421, "ListBox");
        var result = new MapStats(Value(1164), Value(1009), Value(1165), Value(1166), Value(1419),
            ContainsMaterial(materials, MarkerMaterial), ContainsMaterial(materials, LampMaterial));
        Accept(dialog, "Map Information", "Close");
        Guard();
        return result;
    }

    internal void SelectAll() => Send(frame, Command, (nuint)Resolve("Edit", "Select All"));
    internal void Copy() => Send(frame, Command, (nuint)Resolve("Edit", "Copy"));
    internal void Save() => Send(frame, Command, (nuint)Resolve("File", "Save"), 0, 10000);

    internal void Paste()
    {
        nint dialog = Dialog("Edit", "Paste Special...", "Paste Special");
        bool Toggle(int id) => Send(Field(dialog, id, "Button"), 0xF0) == 1;
        string Value(int id) => Text(Field(dialog, id, "Edit"));
        Require(Value(1172) == "1" && Toggle(1183) && !Toggle(1179) && !Toggle(1646) && !Toggle(1647) &&
            new[] { 1173, 1174, 1175, 1180, 1181, 1182 }.All(id => Value(id) == "0"),
            "Paste Special must use one centered copy without offsets, rotations, groups or renaming.");
        Accept(dialog, "Paste Special", "OK");
        Guard();
    }

    internal void Undo()
    {
        RequireOwned();
        var h = History();
        Require(h.CanUndo && !h.CanRedo && h.Undo is "Undo Paste" or "Undo Paste Special", "Undo target changed.");
        Guard();
        interrupted();
        Send(frame, Command, 0xE12B);
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint obj, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out object result);

    internal Selection Selection(Part part, bool source = false)
        => StableSelection(s => s.Object.StartsWith("solid with", StringComparison.Ordinal) &&
            s.Bounds == (part == Part.Marker ? MarkerSize : LampSize) && s.Object.Contains("(#2)") == source);

    internal Selection StableSelection(Func<Selection, bool> accept)
    {
        Guard();
        Bound(status);
        Guid iid = new("618736E0-3C3D-11CF-810C-00AA00389B71"); // IAccessible, OBJID_CLIENT
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(status, 0xFFFFFFFC, ref iid, out object value));
        dynamic bar = value;
        // MFC updates the status bar on idle. Two consecutive samples must agree.
        Selection result = new("", "");
        Wait(() =>
        {
            string name = bar.accName[2] ?? "";
            string bounds = bar.accName[4] ?? "";
            var previous = result;
            result = new(name.Trim(), bounds.Trim());
            return previous == result && accept(result);
        }, "stable selection and coordinates", 2000, () => result.ToString());
        Guard();
        return result;
    }
}
