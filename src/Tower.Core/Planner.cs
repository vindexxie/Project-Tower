using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tower.Mapping;
using Tower.Hammer;

namespace Tower.Core;

public enum Access { ReadOnly, Assisted, Restricted, Autonomous }

public static class Planner
{
    private const string Engine = ".tools/inference/cpu/llama-completion.exe";
    private const string Model = ".tools/inference/qwen.gguf";
    public static bool LocalAvailable => File.Exists(Engine) && File.Exists(Model);

    public static string Describe(RoomPlan plan)
    {
        int count = plan.At(plan.Batches().Count - 1).Brushes.Count;
        string size = $"{plan.Width} × {plan.Depth} × {plan.Height}  ·  {count} brushes\n";
        string wall = plan.Metal ? "Metal" : "Concrete";
        if (plan.Design != null)
            return size + $"{plan.Design.Spaces.Count} named spaces · {plan.Design.Spaces.Count - 1 + (plan.Design.Passages?.Count ?? 0)} links · Focus on {plan.Design.Focus}." +
                (plan.Design.Spaces.Any(s => s.Sky) ? " Daylight." : "") +
                (plan.Design.Spaces.Any(s => s.Relief != 0) ? " Raised terrain." : "");
        string door = $"{plan.DoorWidth} × {plan.DoorHeight}";
        if (plan.Layout != null)
        {
            var floor = new FloorLayout(plan.Layout);
            return size + $"{floor.Rooms.Count} rooms · {floor.Links.Count} clear passages ({door})" +
                (plan.Windows ? " with windows" : "") + $". {wall} walls and {plan.Lighting} lighting. Layout {plan.Layout}.";
        }
        return size + $"{wall} walls, tiled floor, {plan.Lighting} lighting, spawn and crate" +
            (plan.Pillars ? ", four pillars" : "") + (plan.Partition ? $", {door} doorway" : "") +
            (plan.Windows ? ", two window openings" : "") + (plan.Gallery ? $", {plan.Steps} steps and gallery" : "") + ".";
    }

    public static void Authorize(RoomPlan plan, Access access, bool approved)
    {
        plan.At(plan.Batches().Count - 1);
        if (!Enum.IsDefined(access) || access == Access.ReadOnly) throw new InvalidOperationException("Read only. Choose an editing mode first.");
        if (!approved && access != Access.Autonomous) throw new InvalidOperationException("Review the plan before building.");
        if (access == Access.Restricted && (plan.Width > 512 || plan.Depth > 512 || plan.Height > 256))
            throw new InvalidOperationException("Restricted mode allows a maximum interior of 512 × 512 × 256.");
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    public static RoomPlan Parse(string text, RoomPlan? prior = null, RoomPlan? suggestion = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 600 || text.Any(c => char.IsControl(c) && !char.IsWhiteSpace(c)))
            throw new ArgumentException("Enter a room request of up to 600 characters.");
        bool Has(string pattern) => Regex.IsMatch(text, pattern, Options);
        if (Has(@"\b(delete|erase|remove all|overwrite|save|undo|compile|stop|pause|cancel|don't build|do not build|don't create|do not create)\b"))
            throw new ArgumentException("Use the task controls for that operation. Chat can only plan a new room.");
        if (Has(@"^\s*route\b")) throw new ArgumentException("Use Route from A to B in Studio on a named design.");
        if (Has(@"^\s*changes\s*$")) throw new ArgumentException("Inspect changes in Studio before saving a revision.");
        if (DesignRequests.Applies(text, prior)) return DesignRequests.Parse(text, prior?.Design);
        if (Has(@"\b(?:terrain|daylight|displacements?|attach(?:ed)?|selected|selection|walkways?|stor(?:ey|y|ies|eys)|floors|multi[- ]level|dilapidated)\b"))
            throw new ArgumentException("Use a named single-story design for attachments, terrain or daylight. Selection edits and upper stories are unavailable.");
        var baseline = prior ?? suggestion ?? new RoomPlan();
        var plan = baseline with { Marker = false };
        bool changed = false;
        plan = LayoutRequests.Apply(ref text, plan, ref changed);
        var dims = Regex.Match(text, @"(?<![\d.\-])(\d+)\s*(?:x|×|by)\s*(\d+)\s*(?:x|×|by)\s*(\d+)\b", Options);
        int Number(string value) => int.TryParse(value, out int n) ? n : throw new ArgumentException("Invalid dimension.");
        if (dims.Success)
        {
            plan = plan with { Width = Number(dims.Groups[1].Value), Depth = Number(dims.Groups[2].Value), Height = Number(dims.Groups[3].Value) };
            changed = true;
        }
        string remaining = dims.Success ? text.Remove(dims.Index, dims.Length) : text;
        foreach (Match m in Regex.Matches(remaining, @"(?<![\d.\-])(\d+)\s*(?:units?\s*)?(wide|deep|tall|high)\b", Options))
        {
            int n = Number(m.Groups[1].Value);
            plan = m.Groups[2].Value.ToLowerInvariant() switch
            {
                "wide" => plan with { Width = n },
                "deep" => plan with { Depth = n },
                _ => plan with { Height = n }
            };
            changed = true;
        }
        if (Regex.IsMatch(Regex.Replace(remaining, @"(?<![\d.\-])\b\d+\s*(?:units?\s*)?(?:wide|deep|tall|high)\b|\b4 (?:corner )?(?:pillars|columns)\b|\b2 (?:rooms|windows)\b", "", Options), @"\d"))
            throw new ArgumentException("Use width × depth × height, or a change such as 768 wide.");
        if (Has(@"\b(pillars?|columns?)\b"))
        {
            plan = plan with { Pillars = !Has(@"\b(no|without|remove|drop|omit)\s+(?:(?:any|the|four|4|corner|steel|metal)\s+)*(pillars?|columns?)\b") };
            changed = true;
        }
        string walls = Regex.Replace(text, @"\b(metal|steel)\s+(?:corner\s+)?(?:pillars?|columns?)\b", "", Options);
        if (walls != text) plan = plan with { Metal = prior?.Metal ?? false };
        if (Regex.IsMatch(walls, @"\b(metal|steel|concrete)\b", Options))
        {
            plan = plan with { Metal = Regex.IsMatch(walls, @"\b(metal|steel)\b", Options) && !Has(@"\b(concrete|no metal|without metal)\b") };
            changed = true;
        }
        bool Remove(string feature) => Has($@"\b(no|without|remove|drop|omit)\s+(?:(?:a|the|any|all|both|interior|central|two|2|eight|8)\s+)*(?:{feature})\b");
        const string divider = @"partitions?|divider|dividing wall|doorways?|archway";
        const string gallery = @"stairs?|staircases?|stairway|steps?|gallery|raised platform|mezzanine";
        if (Has($@"\b({divider}|(?:two|2) rooms|split|divide|single room|open plan)\b"))
        {
            bool enabled = !Remove(divider) && !Has(@"\b(single room|open plan)\b");
            plan = plan with
            {
                Partition = enabled,
                Windows = enabled && plan.Windows,
                DoorWidth = enabled ? plan.DoorWidth : 128,
                DoorHeight = enabled ? plan.DoorHeight : 128
            };
            changed = true;
        }
        if (Has(@"\bwindows?\b"))
        {
            bool enabled = !Remove("windows?");
            plan = plan with { Windows = enabled, Partition = enabled || plan.Partition };
            changed = true;
        }
        if (Has($@"\b({gallery})\b"))
        {
            bool enabled = !Remove(gallery);
            plan = plan with { Gallery = enabled, Steps = enabled ? plan.Steps : 8 };
            changed = true;
        }
        if (!changed && !Has(@"\b(room|chamber|hall|box|warehouse|garage|hangar|bunker|studio|workshop)\b"))
            throw new ArgumentException("Try “Create a 512 × 512 × 256 room” or “Add four pillars”.");
        if (Has(@"\b(doors?|ramps?|floors above|corridors?|arches?|archway|water|outside|skybox|exterior|glass|three rooms|four rooms|spiral)\b"))
            throw new ArgumentException("Try a central doorway, open interior windows or a straight staircase to a gallery.");
        plan.At(plan.Batches().Count - 1);
        return plan;
    }

    public static async Task<RoomPlan> LocalAsync(string text, RoomPlan? prior, CancellationToken token)
    {
        if (DesignRequests.Applies(text, prior)) return Parse(text, prior);
        if (!LocalAvailable) throw new FileNotFoundException("Install the optional local provider with scripts/Install-LocalModel.ps1.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 600) throw new ArgumentException("Use 1–600 characters.");
        // Only a fixed local inference binary. No shell, networking, editor tools, chat files or system prompt extensions.
        var info = new ProcessStartInfo(Path.GetFullPath(Engine))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        const string grammar = """root ::= "{\"width\":" ("512"|"640"|"768"|"1024") ",\"depth\":" ("512"|"640"|"768"|"1024") ",\"height\":" ("192"|"256"|"320"|"384") ",\"metal\":" ("true"|"false") ",\"pillars\":" ("true"|"false") "}" """;
        foreach (string arg in new[]{"-m",Path.GetFullPath(Model),"-t","4","-c","1536","-n","80","--temp","0",
            "--no-warmup","--no-display-prompt","--simple-io","-cnv","-st","--grammar",grammar,
            "-sys","Design a Source room. Return JSON. Default width and depth 512, height 256. Industrial means metal. Pillars only when requested. Default material concrete.",
            "-p","Room request: "+text}) info.ArgumentList.Add(arg);
        using var proc = Process.Start(info) ?? throw new IOException("Local model did not start.");
        proc.StandardInput.Close();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromSeconds(45));
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var errors = proc.StandardError.ReadToEndAsync();
        try { await proc.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException) { if (!proc.HasExited) proc.Kill(); throw; }
        string output = await stdout;
        await errors;
        if (proc.ExitCode != 0 || output.IndexOf('{') < 0 || output.LastIndexOf('}') < output.IndexOf('{'))
            throw new InvalidDataException("Local model failed. Try the offline rules.");
        using var json = JsonDocument.Parse(output[output.IndexOf('{')..(output.LastIndexOf('}') + 1)]);
        var obj = json.RootElement;
        var suggestion = new RoomPlan(obj.GetProperty("width").GetInt32(), obj.GetProperty("depth").GetInt32(),
            obj.GetProperty("height").GetInt32(), obj.GetProperty("pillars").GetBoolean(), obj.GetProperty("metal").GetBoolean());
        return Parse(text, prior, suggestion);
    }
}
