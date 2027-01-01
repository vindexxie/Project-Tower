using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Core;

internal static class LayoutRequests
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Search the complete bounded grid. Prefer short footprints and fewer
    // dead ends for compact plans. Never substitute a different topology.
    private static readonly Lazy<FloorLayout[]> Candidates = new(() =>
    {
        var plans = new List<FloorLayout>();
        for (int rows = 1; rows <= 3; rows++)
            for (int cols = 1; cols <= 3; cols++)
                for (int mask = 1; mask < (1 << (rows * cols)); mask++)
                {
                    string code = string.Join('/', Enumerable.Range(0, rows).Select(y =>
                        new string(Enumerable.Range(0, cols).Select(x =>
                            (mask & (1 << (y * cols + x))) == 0 ? '-' : 'X').ToArray())));
                    try { plans.Add(new FloorLayout(code)); }
                    catch (ArgumentException) { } // Empty margins or unreachable cells
                }
        return plans.ToArray();
    });

    private static string Design(int count, string text)
    {
        bool Wants(string shape) => Regex.IsMatch(text, $@"\b{shape}\b", Options);
        bool loop = Wants("loop"), chain = Wants("chain"), branch = Wants("branching");
        var ranked = from f in Candidates.Value
                     where f.Rooms.Count == count
                     let degrees = f.Rooms.Select(r => f.Links.Count(link => link.A == r || link.B == r)).ToArray()
                     where !loop || degrees.All(d => d == 2)
                     where !chain || degrees.Max() <= 2 && degrees.Count(d => d == 1) == 2
                     where !branch || degrees.Max() >= 3 && f.Links.Count == count - 1
                     orderby (branch ? degrees.Max() : f.Links.Count) descending,
                         degrees.Count(d => d == 1), f.Width * f.Depth, f.Width descending
                     select f.Code;
        return ranked.FirstOrDefault() ?? throw new ArgumentException("No connected layout fits. Try four or eight rooms for a loop, or five for branching.");
    }

    public static RoomPlan Apply(ref string text, RoomPlan plan, ref bool changed)
    {
        var layout = Regex.Match(text, @"\blayout\s+([X/-]+)(?=$|[\s,.!])", Options);
        var count = Regex.Match(text, @"(?<![.\-])\b(two|three|four|five|six|seven|eight|nine|[0-9]+)\s+(?:connected|interconnected)\s+rooms\b", Options);
        if (layout.Success && count.Success)
            throw new ArgumentException("Specify a layout or a room count, one at a time.");
        string? code = null;
        if (layout.Success)
        {
            code = layout.Groups[1].Value.ToUpperInvariant();
            text = text.Remove(layout.Index, layout.Length);
        }
        else if (Regex.IsMatch(text, @"\blayout\b", Options))
            throw new ArgumentException("Use a layout like XX/X- or ask for five connected rooms.");
        else if (count.Success)
        {
            string[] words = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
            string value = count.Groups[1].Value.ToLowerInvariant();
            code = Design(int.TryParse(value, out int n) ? n : Array.IndexOf(words, value), text);
            text = text.Remove(count.Index, count.Length);
        }
        else if (Regex.IsMatch(text, @"\bL[- ]shaped\b", Options)) code = "XX/X-";
        else if (Regex.IsMatch(text, @"\bU[- ]shaped\b", Options)) code = "XXX/X-X/X-X";
        else if (Regex.IsMatch(text, @"\bT[- ]shaped\b", Options)) code = "XXX/-X-";
        if (code != null)
        {
            var floor = new FloorLayout(code);
            plan = plan with
            {
                Layout = code,
                Width = floor.Width,
                Depth = floor.Depth,
                Partition = true,
                Gallery = false,
                Steps = 8,
                Pillars = false
            };
            changed = true;
        }
        else if (plan.Layout != null && Regex.IsMatch(text, @"\b(single room|open plan|split hall)\b", Options))
            plan = new RoomPlan(Height: plan.Height, Metal: plan.Metal, Lighting: plan.Lighting);

        var lighting = Regex.Match(text, @"\b(warm|neutral|cool)\s+(?:lights?|lighting)\b", Options);
        if (lighting.Success)
        {
            plan = plan with { Lighting = lighting.Groups[1].Value.ToLowerInvariant() };
            changed = true;
        }
        var door = Regex.Match(text, @"(?<![\d.\-])([0-9]{1,3})\s*(?:x|×|by)\s*([0-9]{1,3})\s+doorways?\b", Options);
        if (door.Success)
        {
            plan = plan with { Partition = true, DoorWidth = int.Parse(door.Groups[1].Value), DoorHeight = int.Parse(door.Groups[2].Value) };
            text = text.Remove(door.Index, door.Length);
            changed = true;
        }
        var steps = Regex.Match(text, @"(?<![\d.\-])([0-9]{1,2})\s+(?:steps|stairs)\b", Options);
        if (steps.Success)
        {
            plan = plan with { Steps = int.Parse(steps.Groups[1].Value) };
            text = text.Remove(steps.Index, steps.Groups[1].Length).Trim();
        }
        return plan;
    }
}
