using System.Buffers.Binary;
using System.Text;

namespace Tower.Mapping;

// Smoke test for uncompressed VBSP v20 output of the GMod toolchain, not a playability test.
public sealed record BspInspection(int Revision, int VisibilityBytes, int LdrBytes, int HdrBytes,
    int SolidBoxes, FloorLighting LdrFloor, FloorLighting HdrFloor, int TerrainPatches, bool Daylight, RouteCheck? Routes = null)
{
    public static BspInspection Verify(byte[] bsp, int expectedRevision, RoomPlan? roomPlan = null)
    {
        var plan = roomPlan ?? new RoomPlan();
        var expected = plan.At(plan.Batches().Count - 1);
        return VerifyCore(bsp, expectedRevision, plan, expected, null);
    }

    public static BspInspection VerifyTrial(byte[] bsp, int revision, TrialWorld trial) =>
        VerifyCore(bsp, revision, null, trial.Map, trial);

    private static BspInspection VerifyCore(byte[] bsp, int expectedRevision, RoomPlan? plan, Map expected, TrialWorld? trial)
    {
        const int headerSize = 8 + 64 * 16 + 4;
        int Number(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bsp.AsSpan(offset, 4));

        if (bsp.Length < headerSize || !bsp.AsSpan(0, 4).SequenceEqual("VBSP"u8) ||
            Number(4) != 20 || Number(headerSize - 4) != expectedRevision)
            throw new InvalidDataException("Unexpected BSP format or map revision.");

        ReadOnlySpan<byte> Lump(int id)
        {
            int entry = 8 + id * 16;
            int offset = Number(entry), length = Number(entry + 4);
            if (offset < headerSize || length <= 0 || offset > bsp.Length - length || Number(entry + 12) != 0)
                throw new InvalidDataException($"BSP lump {id} is missing, compressed or out of range.");
            return bsp.AsSpan(offset, length);
        }

        var blocks = Encoding.ASCII.GetString(Lump(0)).TrimEnd('\0').Replace("\r", "")
            .Split("}\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (blocks.Length != expected.Entities.Count + 1)
            throw new InvalidDataException("Unexpected BSP entity count.");
        string EntityBlock(string className, Point? position = null)
        {
            var matches = blocks.Where(b => b.Split('\n').Contains($"\"classname\" \"{className}\"") &&
                (position == null || b.Split('\n').Contains($"\"origin\" \"{position}\""))).ToArray();
            if (matches.Length != 1) throw new InvalidDataException($"Expected one BSP {className}.");
            return matches[0];
        }

        string world = EntityBlock("worldspawn");
        if (expected.Sun != null && !world.Split('\n').Contains($"\"skyname\" \"{expected.Sky}\""))
            throw new InvalidDataException("Unexpected compiled sky.");
        int inset = plan?.Layout == null ? 0 : 16;
        int x = (plan?.Width ?? 0) / 2 - inset, y = (plan?.Depth ?? 0) / 2 - inset;
        var rooms = plan?.Design?.Place();
        var patches = expected.Brushes.Where(b => b.Terrain != null).ToArray();
        var min = trial?.Min ?? new Point(rooms?.Min(r => r.Left + 16) ?? -x, rooms?.Min(r => r.Bottom + 16) ?? -y, patches.Length == 0 ? 0 : -16);
        var max = trial?.Max ?? new Point(rooms?.Max(r => r.Right - 16) ?? x, rooms?.Max(r => r.Top - 16) ?? y, plan!.Height);
        if (!world.Contains($"\"world_mins\" \"{min}\"") ||
            !world.Contains($"\"world_maxs\" \"{max}\""))
            throw new InvalidDataException("Unexpected BSP bounds.");
        foreach (var entity in expected.Entities)
        {
            var lines = EntityBlock(entity.ClassName, entity.Origin).Split('\n');
            if (!lines.Contains($"\"origin\" \"{entity.Origin}\"") ||
                entity.Properties.Any(kv => !lines.Contains($"\"{kv.Key}\" \"{kv.Value}\"")))
                throw new InvalidDataException($"Unexpected properties for BSP {entity.ClassName}.");
        }
        bool daylight = expected.Entities.Any(e => e.ClassName == "light_environment");
        foreach (int id in new[] { 15, 54 })
        {
            var lights = Lump(id);
            if (daylight) CompiledGeometry.CheckSun(lights, expected.Sun ?? plan?.Design?.Sun ?? new());
        }
        if (patches.Length > 0)
        {
            CompiledGeometry.CheckTerrain(patches, Lump(26), Lump(33), Lump(48), Lump(7), Lump(13), Lump(12), Lump(3));
        }
        else if (new[] { 26, 33, 48 }.Any(id => Number(12 + id * 16) != 0))
            throw new InvalidDataException("Unexpected BSP terrain.");
        foreach (int id in new[] { 1, 7, 8, 18, 19, 53, 58 })
            if (Number(16 + id * 16) != (id is 1 or 18 or 19 ? 0 : 1))
                throw new InvalidDataException($"Unsupported BSP lump {id} version.");
        var boxes = CompiledGeometry.CheckBoxes(expected, Lump(1), Lump(18), Lump(19));
        return new(expectedRevision, Lump(4).Length, Lump(8).Length, Lump(53).Length, expected.Brushes.Count - patches.Length,
            CompiledGeometry.Measure(Lump(1), Lump(7), Lump(8), trial?.Start.Z ?? 0), CompiledGeometry.Measure(Lump(1), Lump(58), Lump(53), trial?.Start.Z ?? 0),
            patches.Length, daylight, plan?.Design?.Project(plan).Routes.Check(boxes));
    }
}
