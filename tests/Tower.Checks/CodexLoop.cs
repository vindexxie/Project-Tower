using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tower.Core;

namespace Tower.Checks;

// Optional integration check. A scripted Responses peer drives the installed
// Codex app server and the packaged Tower MCP process, without cloud inference.
internal static class CodexLoop
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task<int> Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token = deadline.Token;
        using (var auth = new CodexConnection(null, 0, CodexProfile.ChatGpt, ephemeral: true))
        {
            await auth.Start(token);
            Require(!await auth.SignedIn(CodexProfile.ChatGpt, token), "Unexpected existing account");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool opened = false;
            try
            {
                await CodexAgent.BrowserLogin(auth, _ => { opened = true; stop.CancelAfter(200); }, stop.Token);
                throw new Exception("Unexpected sign-in");
            }
            catch (OperationCanceledException) when (opened && stop.IsCancellationRequested && !token.IsCancellationRequested) { }
            Require(!await auth.SignedIn(CodexProfile.ChatGpt, token), "Pending login remained");
            Console.WriteLine("PASS login start, destination and cancellation without opening browser");
        }
        using (var api = new CodexConnection(null, 0, CodexProfile.ApiKey, ephemeral: true))
        {
            await api.Start(token);
            Require(!await api.SignedIn(CodexProfile.ApiKey, token), "Unexpected existing key");
            await CodexAgent.StoreKey(api, "sk-test-" + Guid.NewGuid().ToString("N"), token);
            Require(!await api.SignedIn(CodexProfile.ChatGpt, token), "API credentials confused with ChatGPT");
            await api.Call("account/logout", new { }, token);
            Require(!await api.SignedIn(CodexProfile.ApiKey, token), "API profile did not disconnect");
            Console.WriteLine("PASS in-memory dummy key login, identity separation and logout");
        }
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var map = MapSession.Create();
        File.WriteAllText(Path.Combine(MapSession.Root, map.Id, "integration.test"), "Loopback only");
        Console.WriteLine("Synthetic session " + map.Id);
        foreach (var scenario in new[] { "review", "cancel", "missing-report", "continue" })
        {
            bool cancel = scenario == "cancel", incomplete = scenario == "missing-report";
            var before = map.Current().Scene.Objects;
            var ask = map.Ask(map.Latest, "Local protocol exercise");
            using var server = new CodexConnection(map, ask.Revision, null, port);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            List<string> states = [];
            string text = "";
            var task = CodexAgent.Execute(server, map, ask.Revision, part =>
            {
                if (part.Status != null) { states.Add(part.Status); Console.WriteLine(part.Status); }
                text += part.Text;
            }, stop.Token, null);
            try
            {
                var peer = Respond(listener, ask.Revision, stop, cancel, incomplete, token);
                if (await Task.WhenAny(task, peer) == task) await task;
                await peer;
                await task;
                Require(!cancel && !incomplete && map.Current().Phase == "Review", "Expected review");
            }
            catch (InvalidOperationException e) when (incomplete && e.Message.Contains("without submitting"))
            {
                Require(map.Current().Phase == "Stopped", "Missing report left an active grant");
            }
            catch (OperationCanceledException) when (cancel && stop.IsCancellationRequested && !token.IsCancellationRequested)
            {
                Require(map.Current().Phase == "Stopped", "Expected revocation");
            }
            Require(states.Contains("Inspecting the draft…") && text.Contains("Café ✓"), "Missing MCP or streamed UTF-8");
            var after = map.Current().Scene.Objects;
            Require(after.Length == before.Length + 1 && before.SequenceEqual(after.Take(before.Length)), "Unexpected draft");
            Require(new SceneTools(map, ask.Revision).Invoke("inspect_map", JsonSerializer.SerializeToElement(new { })).Error, "Stale grant");
            Require(cancel || states.Contains("Checking clearance…"), "Missing sweep");
            var evidence = File.ReadAllText(Path.Combine(MapSession.Root, map.Id, $"turn-{ask.Revision:D6}.json"));
            var summary = JsonSerializer.Deserialize<JsonElement>(evidence);
            Require(summary.GetProperty("outcome").GetString() == (cancel ? "interrupted" : incomplete ? "failed" : "completed")
                && summary.GetProperty("deltas").GetInt32() >= 2
                && summary.GetProperty("tools").EnumerateArray().Any(t => t.GetString() == "stage_changes")
                && !evidence.Contains("Caf") && !evidence.Contains("Local protocol"), "Unexpected turn metadata");
            Console.WriteLine(cancel ? "PASS confirmed interrupt and stopped grant" :
                incomplete ? "PASS incomplete turn preserved the draft and denied approval" : "PASS streamed text, MCP tools and review");
        }
        return 0;
    }

    private static async Task Respond(TcpListener listener, int revision, CancellationTokenSource stop, bool cancel, bool incomplete, CancellationToken token)
    {
        int steps = incomplete ? 3 : 4;
        for (int n = 0; n <= steps; n++)
        {
            using var client = await listener.AcceptTcpClientAsync(token);

            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
            int length = 0;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header[15..]);
            Require(length is > 0 and < 2000000, "Missing length");

            var buffer = new char[length];
            int count = 0, bytes = 0;
            while (bytes < length)
            {
                int read = await reader.ReadAsync(buffer.AsMemory(count, length - bytes), token);
                Require(read > 0, "Short request");
                bytes += Encoding.UTF8.GetByteCount(buffer, count, read);
                count += read;
            }
            var request = JsonSerializer.Deserialize<JsonElement>(new string(buffer, 0, count));
            var manifest = request.TryGetProperty("tools", out var direct) ? direct : request.GetProperty("input")[0].GetProperty("tools");

            bool nested = manifest.EnumerateArray().Any(t => t.GetProperty("name").GetString() == "functions");
            if (n > 0)
            {
                var output = request.GetProperty("input").EnumerateArray().Last(i => i.GetProperty("type").GetString() is "function_call_output" or "custom_tool_call_output");

                Require(output.GetProperty("output").ToString().Contains(n == 1 ? "revision" : n == 3 ? "supported" : "ok"), "Missing tool output");
            }
            if (cancel && n == 2) { stop.Cancel(); return; }
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
            void Emit(object data) => writer.WriteLine("data: " + JsonSerializer.Serialize(data) + "\n");
            var response = new { id = "resp_" + n, status = "completed", output = Array.Empty<object>() };
            Emit(new { type = "response.created", response });
            if (n == 0)
            {
                var message = new { type = "message", id = "msg_0", role = "assistant", content = Array.Empty<object>(), phase = "commentary" };
                Emit(new { type = "response.output_item.added", item = message });
                foreach (var delta in new[] { "Café ", "✓" }) Emit(new { type = "response.output_text.delta", delta });
                Emit(new
                {
                    type = "response.output_item.done",
                    item = new
                    {
                        message.type,
                        message.id,
                        message.role,
                        message.phase,
                        content = new[] { new { type = "output_text", text = "Café ✓" } }
                    }
                });
            }
            if (n < steps)
            {
                string tool = new[] { "inspect_map", "stage_changes", "check_path", "finish_turn" }[n];
                object args = n switch
                {
                    0 => new { },
                    1 => new
                    {
                        revision,
                        plan = "Integration fixture",
                        edits = new[] { new { op = "box", label = "block " + revision,
                        at = new[] { revision * 100, 0, 0 }, size = new[] { 64, 64, 16 }, finish = "tile" } }
                    },
                    2 => new { revision = revision + 1, from = new[] { revision * 100 + 16, 32, 16 }, to = new[] { revision * 100 + 48, 32, 16 } },
                    _ => new { revision = revision + 1, report = "Local integration test" }
                };
                object call = nested ? new { type = "custom_tool_call", id = "ct_" + n, call_id = "call_" + n, @namespace = "functions", name = "exec", input = "text(await tools.mcp__tower__" + tool + "(" + JsonSerializer.Serialize(args) + "))" } : new
                {
                    type = "function_call",
                    id = "fc_" + n,
                    call_id = "call_" + n,
                    @namespace = "mcp__tower",
                    name = tool,
                    arguments = JsonSerializer.Serialize(args)
                };
                Emit(new { type = "response.output_item.done", item = call });
            }
            Emit(new { type = "response.completed", response });
        }
    }
}
