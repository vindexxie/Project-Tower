using System.Text.Json;
using Tower.Mapping;

namespace Tower.Core;

// No clipboard reads, network, model process, history or editor handles.
public static class PersonalAssistant
{
    public const string Instructions = """
        Design a Tower map for the brief below. Reply with one JSON object only, no code fences.
        Keep the whole reply under 600 characters. For a custom single-story floor plan use {"request":"Build space hall 896x896x320 then attach lab 512x448x256 east of hall then give lab cool lighting"}. Chain up to 12 clauses with then. Use unique one-word names. Each size is width x depth x height, multiples of 32, width and depth 384–2048 and height 192–640. Attach north, south, east or west of an earlier space. Add an extra passage only across a shared wall with "connect A to B". Other clauses include "give A metal walls", "give A daylight" and "add terrain to A" (minimum 768x768). Substitute actual names.
        For a uniform grid use this format with all seven fields
        {"layout":"XX/X-","height":256,"windows":true,"doorWidth":128,"doorHeight":128,"walls":"concrete","lighting":"cool"}
        Layout has 2–9 edge-connected X cells, up to 3 × 3. Use - for gaps and / between equal rows. Height 192–512 by 32. Door width 80–192 and height 96–192 by 16. Leave 16 above. Walls metal or concrete. Lighting warm, neutral or cool.
        For one room or a split hall use only {"request":"Build a 768 by 640 by 320 concrete hall with pillars, a 128 by 128 doorway, windows and 10 steps"}. Room width and depth 512–1536 by 32. Optional gallery uses 5–12 steps. No tools or commands.
        """;

    public static RoomPlan Read(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply) || reply.Length > 600)
            throw new ArgumentException("Paste one JSON reply up to 600 characters.");
        try
        {
            using var doc = JsonDocument.Parse(reply, new JsonDocumentOptions { MaxDepth = 2 });
            var value = doc.RootElement;
            var keys = value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
            if (keys is ["request"]) return Planner.Parse(value.GetProperty("request").GetString() ?? "");
            if (keys is not ["doorHeight", "doorWidth", "height", "layout", "lighting", "walls", "windows"])
                throw new ArgumentException("Use exactly the fields from one example. Extra or repeated fields are refused.");
            var floor = new FloorLayout(value.GetProperty("layout").GetString() ?? "");
            var metal = value.GetProperty("walls").GetString() switch
            {
                "metal" => true,
                "concrete" => false,
                _ => throw new ArgumentException("Use metal or concrete walls.")
            };
            var plan = new RoomPlan(floor.Width, floor.Depth, value.GetProperty("height").GetInt32(),
                Metal: metal, Partition: true, Windows: value.GetProperty("windows").GetBoolean(),
                Layout: floor.Code, DoorWidth: value.GetProperty("doorWidth").GetInt32(),
                DoorHeight: value.GetProperty("doorHeight").GetInt32(), Lighting: value.GetProperty("lighting").GetString() ?? "");
            plan.At(plan.Batches().Count - 1);
            return plan;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw new ArgumentException("Paste the JSON object alone. Check numbers, text and true/false values.", ex);
        }
    }
}
