using System.Diagnostics;
using System.Text.RegularExpressions;
using Tower.Mapping;

namespace Tower.Core;

// Host only. The root comes from the trusted local operator, never a draft.
public static class TrialCompiler
{
    // Never forward free-form compiler text or local paths to a provider.
    internal static string FailureCode(string log, bool leak, bool missingPortal)
    {
        if (leak || log.Contains("leaked", StringComparison.OrdinalIgnoreCase)) return "leak";
        if (log.Contains("invalid solid", StringComparison.OrdinalIgnoreCase)) return "geometry";
        if (log.Contains("unknown light", StringComparison.OrdinalIgnoreCase)) return "light";
        if (log.Contains("material", StringComparison.OrdinalIgnoreCase) && log.Contains("not found", StringComparison.OrdinalIgnoreCase)) return "material";
        return missingPortal ? "portals" : "compiler";
    }
    internal static bool RejectLog(string log) => Regex.IsMatch(log, @"\bleaked\b|\berror\b|\bwarning\b|failed|could not|can.t load|unknown light|invalid solid|material .*not found",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static async Task<string> Run(string root, MapSession session, int revision, bool standalone,
        Point? start, Point? end, Action<string> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        var game = Path.Combine(root, "garrysmod");
        string Exe(string stage) => Path.Combine(root, "bin", stage + ".exe");
        string[] stages = ["vbsp", "vvis", "vrad"];
        if (!File.Exists(Path.Combine(game, "gameinfo.txt")) || !File.Exists(Path.Combine(root, "gmod.exe")) ||
            !stages.All(s => File.Exists(Exe(s)))) throw new ArgumentException("Choose the GarrysMod installation with the three stock compilers.");
        if (standalone && start == null && end == null)
        {
            var scene = session.Read(revision).Scene;
            var check = scene.Diagnose();
            if (!check.ReadyForBuild) throw new ArgumentException(string.Join(" ", check.Issues));
            start = scene.Objects.Single(p => p.Kind == "spawn").At;
            end = check.SuggestedEnd;
        }
        if (start == null || end == null) throw new ArgumentException("Choose both route endpoints.");
        string build = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
        var dir = Path.GetFullPath(TrialBuild.Folder(build));
        if (Directory.Exists(dir)) throw new IOException("Build folder exists.");
        Directory.CreateDirectory(dir);
        progress("Trial build " + build);
        var spec = TrialBuild.Prepare(build, session.Id, revision, start.Value, end.Value, standalone);
        var projection = session.Read(revision).Scene.Project();
        if (projection.Sun != null)
        {
            var sky = projection.Sky;
            if (sky == "sky_day01_06") throw new InvalidDataException("Change this unsupported sky to cloud.");
            {
                token.ThrowIfCancellationRequested();
                var listing = new ProcessStartInfo(Exe("vpk"))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    ArgumentList = { "l", Path.Combine(root, "sourceengine", "content_cstrike_dir.vpk") }
                };
                using var index = Process.Start(listing) ?? throw new IOException("Cannot verify sky assets.");
                var names = (await index.StandardOutput.ReadToEndAsync()).Replace('\\', '/').Split(['\r', '\n']).ToHashSet(StringComparer.OrdinalIgnoreCase);
                await index.WaitForExitAsync();
                foreach (string ext in new[] { "vmt", "vtf" })
                    if (index.ExitCode != 0 || new[] { "bk", "dn", "ft", "lf", "rt", "up" }.Any(face => !names.Contains($"materials/skybox/{sky}{face}.{ext}")))
                        throw new InvalidDataException("Incomplete installed sky. Check the Garry’s Mod installation.");
            }
        }
        void Failure(string stage, string code)
        {
            string path = Path.Combine(MapSession.Root, session.Id, $"failure-{revision:D6}-{build}-{stage}-{code}.link");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(System.Text.Encoding.ASCII.GetBytes(spec.Digest));
        }
        foreach (string stage in stages)
        {
            token.ThrowIfCancellationRequested();
            progress($"Compiling revision {revision} · {stage}");
            var info = new ProcessStartInfo(Exe(stage))
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (stage == "vrad") info.ArgumentList.Add("-both");
            info.ArgumentList.Add("-game"); info.ArgumentList.Add(game); info.ArgumentList.Add(Path.Combine(dir, "trial.vmf"));
            using var process = Process.Start(info) ?? throw new IOException("Compiler unavailable.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            // Cancellation stops the next stage. Never kill or adopt another process.
            await process.WaitForExitAsync();
            string log = await output + Environment.NewLine + await error;
            using (var file = new StreamWriter(new FileStream(Path.Combine(dir, stage + ".log"), FileMode.CreateNew)))
                file.Write(log);
            token.ThrowIfCancellationRequested();
            bool leak = File.Exists(Path.Combine(dir, "trial.lin")), missingPortal = stage == "vbsp" && !File.Exists(Path.Combine(dir, "trial.prt"));
            if (process.ExitCode != 0 || RejectLog(log) || leak || missingPortal)
            {
                Failure(stage, FailureCode(log, leak, missingPortal));
                throw new InvalidDataException($"{stage} failed. See artifacts/{build}/{stage}.log.");
            }
            progress(stage + " passed");
        }
        token.ThrowIfCancellationRequested();
        try { TrialBuild.Verify(build, true); }
        catch (InvalidDataException) { Failure("bsp", "inspection"); throw; }
        TrialFeedback.Record(build);
        return build;
    }
}
