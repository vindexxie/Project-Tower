using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Core;

// Parse whole clauses. Never drop an unsupported tail or apply part of a turn.
public static class DesignRequests
{
    private const string Name = @"(?<name>[a-z][a-z0-9_-]{0,23})";
    private const string Other = @"(?<other>[a-z][a-z0-9_-]{0,23})";
    private const string Size = @"(?<width>[0-9]{3,4})\s*(?:x|×|by)\s*(?<depth>[0-9]{3,4})\s*(?:x|×|by)\s*(?<height>[0-9]{3})";
    private const string Where = @"(?<side>north|south|east|west) of (?:the )?(?<parent>[a-z][a-z0-9_-]{0,23})(?: offset (?<offset>-?[0-9]{1,4}))?";
    private const string Start = @"(?:build|create|start) (?:a )?(?:space|room named) ";
    private const string Tone = @"(?<tone>warm|neutral|cool)";
    private const string Finish = @"(?<finish>metal|concrete)";
    private static string Clean(string text) => Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");

    public static bool Applies(string text, RoomPlan? prior) => prior?.Design != null ||
        text.Length <= 600 && Regex.IsMatch(Clean(text), "^" + Start + @"|^(attach|move|resize|rename|connect|remove space|close (?:the )?passage|(?:set|widen) (?:the )?passage between|set (?:the )?sun) ");

    public static RoomPlan Parse(string text, Blueprint? prior)
    {
        var clauses = Regex.Split(Clean(text).TrimEnd('.'), @"\s*(?:,? (?:and )?then |[.;])\s*");
        if (clauses.Length > 12) throw new ArgumentException("Use up to 12 design instructions per request.");
        var spaces = prior?.Place().Select(r => r.Spec with { Id = r.Slot }).ToList() ?? [];
        int lastId = Math.Max(spaces.Count, prior?.LastId ?? 0);
        var passages = prior?.Passages?.ToList() ?? [];
        var sun = prior?.Sun;
        string? focus = prior?.Focus;
        foreach (string clause in clauses)
        {
            Match match = Match.Empty;
            bool Is(string pattern) => (match = Regex.Match(clause, @"\A" + pattern + @"\z")).Success;
            string Value(string key) => match.Groups[key].Value;
            int N(string key) => int.Parse(Value(key), System.Globalization.CultureInfo.InvariantCulture);
            string Resolve(string name) => name == "it" ? focus ?? throw new ArgumentException("Name the space first.") : name;
            int Index(string field = "name")
            {
                string name = Resolve(Value(field));
                int index = spaces.FindIndex(s => s.Name == name);
                if (index < 0) throw new ArgumentException($"Unknown space {name}. Choose from {string.Join(", ", spaces.Select(s => s.Name))}.");
                return index;
            }
            Attachment Link(int width) => new(Resolve(Value("parent")), Enum.Parse<Side>(Value("side"), true),
                Value("offset") == "" ? 0 : N("offset"), width);

            if (Is(Start + Name + " " + Size) || Is(@"attach (?:space )?" + Name + " " + Size + " " + Where))
            {
                bool first = Value("parent") == "";
                if (first != (spaces.Count == 0)) throw new ArgumentException("Start with one named space. Attach subsequent spaces to it.");
                if (spaces.Count == 16 || spaces.Any(s => s.Name == Value("name")) || Value("name") is "it" or "there")
                    throw new ArgumentException("Use a unique name other than it or there, with up to 16 spaces.");
                spaces.Add(new(Value("name"), N("width"), N("depth"), N("height"), first ? null : Link(128), Id: ++lastId));
                focus = spaces[^1].Name;
                continue;
            }

            if (spaces.Count == 0) throw new ArgumentException("Begin with “Build space hall 768x640x320”.");
            if (Is(@"set (?:the )?sun to azimuth (?<azimuth>[0-9]{1,3}) elevation (?<elevation>[0-9]{1,2})"))
            {
                if (!spaces.Any(s => s.Sky)) throw new ArgumentException("Give a space daylight before setting the sun.");
                sun = new(N("azimuth"), N("elevation"));
                continue;
            }
            if (Is("rename (?:space )?" + Name + " to " + Other))
            {
                int index = Index();
                var old = spaces[index];
                string name = Value("other");
                if (name is "it" or "there" || spaces.Any(s => s.Name == name))
                    throw new ArgumentException("Choose a new unique space name.");
                spaces[index] = old with { Name = name };
                for (int i = 0; i < spaces.Count; i++)
                    if (spaces[i].To is { } to && to.Parent == old.Name)
                        spaces[i] = spaces[i] with { To = to with { Parent = name } };
                focus = name;
                continue;
            }
            if (Is("remove space " + Name))
            {
                var space = spaces[Index()];
                if (space.To == null) throw new ArgumentException("The anchor cannot be removed.");
                if (spaces.Any(s => s.To?.Parent == space.Name) || passages.Any(p => p.A == space.Id || p.B == space.Id))
                    throw new ArgumentException("Move or remove dependent spaces and close extra passages first.");
                spaces.Remove(space);
                if (!spaces.Any(s => s.Sky)) sun = null;
                focus = space.To.Parent;
                continue;
            }
            if (Is("connect " + Name + " to " + Other + @"(?: with (?:a )?(?<width>[0-9]{2,3})(?:-unit| unit)? passage)?") ||
                Is("(?<close>close) (?:the )?passage between " + Name + " and " + Other) ||
                Is("(?<set>set|widen) (?:the )?passage between " + Name + " and " + Other + @" to (?<width>[0-9]{2,3})(?: units)?"))
            {
                var a = spaces[Index()];
                var b = spaces[Index("other")];
                if (a == b) throw new ArgumentException("Choose two different spaces.");
                int lo = Math.Min(a.Id, b.Id), hi = Math.Max(a.Id, b.Id);
                int index = passages.FindIndex(p => p.A == lo && p.B == hi);
                var attached = a.To?.Parent == b.Name ? a : b.To?.Parent == a.Name ? b : null;
                int width = Value("width") == "" ? 128 : N("width");
                if (Value("close") != "")
                {
                    if (index < 0) throw new ArgumentException("Only an existing extra passage can be closed.");
                    passages.RemoveAt(index);
                }
                else if (Value("set") != "")
                {
                    if (attached != null)
                        spaces[spaces.IndexOf(attached)] = attached with { To = attached.To! with { Width = width } };
                    else if (index >= 0) passages[index] = new(lo, hi, width);
                    else throw new ArgumentException("Connect these spaces first.");
                }
                else
                {
                    if (index >= 0 || attached != null) throw new ArgumentException("These spaces are already connected.");
                    passages.Add(new(lo, hi, width));
                }
                focus = b.Name;
                continue;
            }
            Space next;
            if (Is(@"move (?:the )?" + Name + @" (?:to )?(?:(?:the )?(?:opposite|other) side|" + Where + ")"))
            {
                var space = spaces[Index()];
                var old = space.To ?? throw new ArgumentException("The first space anchors the design.");
                if (Value("side") == "")
                {
                    // Reflect the entire branch through the anchor's centerline.
                    // Perpendicular links retain their side but reverse their lateral offset.
                    var branch = new HashSet<string> { space.Name };
                    for (int i = Index() + 1; i < spaces.Count; i++)
                    {
                        var child = spaces[i];
                        if (child.To is not { } to || !branch.Contains(to.Parent)) continue;
                        branch.Add(child.Name);
                        bool parallel = to.Side == old.Side || to.Side == Blueprint.Opposite(old.Side);
                        spaces[i] = child with
                        {
                            To = parallel ? to with { Side = Blueprint.Opposite(to.Side) } : to with { Offset = -to.Offset }
                        };
                    }
                    next = space with { To = old with { Side = Blueprint.Opposite(old.Side) } };
                }
                else next = space with { To = Link(old.Width) };
            }
            else if (Is(@"(?:add|give) daylight to " + Name) || Is("give " + Name + " daylight"))
                next = spaces[Index()] with { Sky = true };
            else if (Is(@"remove daylight from " + Name))
                next = spaces[Index()] with { Sky = false };
            else if (Is(@"(?<operation>subdivide|merge) terrain in " + Name))
            {
                var space = spaces[Index()];
                if (space.Relief == 0) throw new ArgumentException("Add terrain to that space first.");
                next = space with { Tiled = Value("operation") == "subdivide" };
            }
            else if (Is(@"add terrain to " + Name))
                next = spaces[Index()] with { Relief = 40 };
            else if (Is(@"(?:set|raise) terrain in " + Name + " to (?<rise>[0-9]{1,2})"))
                next = spaces[Index()] with { Relief = N("rise") != 0 ? N("rise") : throw new ArgumentException("Use remove terrain to flatten a space.") };
            else if (Is(@"remove terrain from " + Name))
                next = spaces[Index()] with { Relief = 0, Tiled = false };
            else if (Is(@"resize (?:the )?" + Name + " to " + Size))
                next = spaces[Index()] with { Width = N("width"), Depth = N("depth"), Height = N("height") };
            else if (Is(@"(?:set )?(?:the )?(?:lighting|lights) in (?:the )?" + Name + " to " + Tone) ||
                Is("give " + Name + " " + Tone + " lighting"))
                next = spaces[Index()] with { Light = Value("tone") };
            else if (Is(@"(?:set )?(?:the )?walls in (?:the )?" + Name + " to " + Finish) ||
                Is("give " + Name + " " + Finish + " walls"))
                next = spaces[Index()] with { Walls = Value("finish") };
            else if (Is(@"(?:set|widen) (?:the )?passage to " + Name + @" to (?<width>[0-9]{2,3})(?: units)?"))
            {
                var space = spaces[Index()];
                var old = space.To ?? throw new ArgumentException("Name the attached space for the passage.");
                next = space with { To = old with { Width = N("width") } };
            }
            else throw new ArgumentException($"Unrecognized instruction “{clause}”. Try “Attach office 512x448x224 east of hall” or “Give office cool lighting”.");
            spaces[Index()] = next;
            if (!spaces.Any(s => s.Sky)) sun = null;
            focus = next.Name;
        }
        var plan = new Blueprint(spaces, focus, prior?.FamilyId() ?? Guid.NewGuid(), lastId,
            passages.Count == 0 ? null : passages, sun).Plan();
        plan.Batches();
        return plan;
    }

    public static string Inspect(Blueprint design) => string.Join("\n", design.Place().Select(r =>
    {
        var s = r.Spec;
        var link = s.To is { } to ? $"{to.Side} of {to.Parent}, offset {to.Offset}, passage {to.Width}" : "Anchor";
        return $"#{r.Slot} {s.Name} · {s.Width} × {s.Depth} × {s.Height} at ({r.X}, {r.Y}) · {link} · {s.Walls} walls, {s.Light} light" +
            (s.Sky ? " + daylight" : "") + (s.Relief == 0 ? "" : $" · terrain rise {s.Relief}" + (s.Tiled ? " over 4 tiles" : ""));
    }).Concat((design.Passages ?? []).Select(p =>
        $"Extra passage · {design.Spaces.Single(s => s.Id == p.A).Name} ↔ {design.Spaces.Single(s => s.Id == p.B).Name} · width {p.Width}"))) +
        (design.Spaces.Any(s => s.Sky) ? $"\nShared sun · azimuth {design.Sun?.Azimuth ?? 135}° · elevation {design.Sun?.Elevation ?? 60}°" : "");
}
