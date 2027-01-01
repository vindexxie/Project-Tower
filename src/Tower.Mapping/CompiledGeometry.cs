using static System.Buffers.Binary.BinaryPrimitives;

namespace Tower.Mapping;

// Verified stock v20 layout only. Six axial solid sides per generated box.
internal static class CompiledGeometry
{
    private static (int Axis, float Distance) Plane(ReadOnlySpan<byte> planes, int index)
    {
        if (planes.Length % 20 != 0 || index >= planes.Length / 20)
            throw new InvalidDataException("Invalid BSP plane reference.");
        var p = planes[(20 * index)..];
        float x = ReadSingleLittleEndian(p), y = ReadSingleLittleEndian(p[4..]), z = ReadSingleLittleEndian(p[8..]);
        int axis = (x, y, z) switch
        {
            (1, 0, 0) => 1,
            (-1, 0, 0) => -1,
            (0, 1, 0) => 2,
            (0, -1, 0) => -2,
            (0, 0, 1) => 3,
            (0, 0, -1) => -3,
            _ => throw new InvalidDataException("Unexpected non-axial plane in compiled room.")
        };
        return (axis, ReadSingleLittleEndian(p[12..]));
    }

    public static IReadOnlyList<Brush> CheckBoxes(Map map, ReadOnlySpan<byte> planes, ReadOnlySpan<byte> brushes, ReadOnlySpan<byte> sides)
    {
        List<Brush> boxes = [];
        var expected = map.Brushes.Where(b => b.Terrain == null).Select(b => (b.Min, b.Max)).ToHashSet();
        if (brushes.Length != expected.Count * 12 || sides.Length != expected.Count * 6 * 8)
            throw new InvalidDataException("Unexpected compiled brush or side count.");
        var used = new HashSet<int>();
        for (int i = 0; i < brushes.Length; i += 12)
        {
            var brush = brushes[i..];
            int first = ReadInt32LittleEndian(brush);
            if (first < 0 || first > sides.Length / 8 - 6 ||
                ReadInt32LittleEndian(brush[4..]) != 6 || ReadInt32LittleEndian(brush[8..]) != 1)
                throw new InvalidDataException("Expected a solid six-sided BSP brush.");
            var limits = new Dictionary<int, int>();
            for (int j = first; j < first + 6; j++)
            {
                var (axis, distance) = Plane(planes, ReadUInt16LittleEndian(sides[(8 * j)..]));
                if (!used.Add(j) || !float.IsInteger(distance) || Math.Abs(distance) > 16384 ||
                    !limits.TryAdd(axis, (int)distance))
                    throw new InvalidDataException("Invalid BSP box plane.");
            }
            var min = new Point(-limits[-1], -limits[-2], -limits[-3]);
            var max = new Point(limits[1], limits[2], limits[3]);
            if (!expected.Remove((min, max))) throw new InvalidDataException($"Unexpected compiled brush at {min}.");
            boxes.Add(new(min, max, "COMPILED"));
        }
        return boxes.AsReadOnly();
    }

    internal static void CheckSun(ReadOnlySpan<byte> lights, SunDirection direction)
    {
        if (lights.Length % 88 != 0) throw new InvalidDataException("Unknown world light format.");
        int sun = 0, ambient = 0;
        for (int i = 0; i < lights.Length; i += 88)
        {
            int kind = ReadInt32LittleEndian(lights[(i + 40)..]);
            if (kind is not (3 or 5)) continue;
            for (int channel = 12; channel < 24; channel += 4)
            {
                float value = ReadSingleLittleEndian(lights[(i + channel)..]);
                if (!float.IsFinite(value) || value <= 0) throw new InvalidDataException("Invalid sky intensity.");
            }
            if (kind == 3)
            {
                double yaw = direction.Azimuth * Math.PI / 180, elevation = direction.Elevation * Math.PI / 180;
                void Match(float value, double expected)
                {
                    if (!float.IsFinite(value) || Math.Abs(value - expected) > 0.00001)
                        throw new InvalidDataException("Compiled sun direction differs from the plan.");
                }
                Match(ReadSingleLittleEndian(lights[(i + 24)..]), Math.Cos(yaw) * Math.Cos(elevation));
                Match(ReadSingleLittleEndian(lights[(i + 28)..]), Math.Sin(yaw) * Math.Cos(elevation));
                Match(ReadSingleLittleEndian(lights[(i + 32)..]), -Math.Sin(elevation));
                sun++;
            }
            else ambient++;
        }
        if (sun != 1 || ambient != 1) throw new InvalidDataException("Expected a sun and sky ambient light.");
    }

    private static ReadOnlySpan<byte> Entry(ReadOnlySpan<byte> data, int index, int size)
    {
        if (data.Length % size != 0 || index < 0 || index >= data.Length / size)
            throw new InvalidDataException("Invalid compiled terrain reference.");
        return data.Slice(index * size, size);
    }

    internal static void CheckTerrain(Brush[] expected, ReadOnlySpan<byte> info, ReadOnlySpan<byte> samples,
        ReadOnlySpan<byte> triangles, ReadOnlySpan<byte> faces, ReadOnlySpan<byte> surfaceEdges,
        ReadOnlySpan<byte> edges, ReadOnlySpan<byte> vertices)
    {
        if (info.Length != 176 * expected.Length || samples.Length != 81 * 20 * expected.Length ||
            triangles.Length != 128 * 2 * expected.Length)
            throw new InvalidDataException("Unexpected terrain record counts.");
        var remaining = expected.ToDictionary(b => b.Min with { Z = b.Max.Z });
        var shared = new Dictionary<(int X, int Y, int Z), int>();
        var indices = new Dictionary<Point, int>();
        for (int i = 0; i < expected.Length; i++)
            if (!indices.TryAdd(Vertex(Entry(info, i, 176)), i))
                throw new InvalidDataException("Duplicate compiled terrain position.");
        static Point Vertex(ReadOnlySpan<byte> data)
        {
            static int Coordinate(float v) => float.IsInteger(v) && Math.Abs(v) <= 16384 ? (int)v :
                throw new InvalidDataException("Invalid terrain corner.");
            return new(Coordinate(ReadSingleLittleEndian(data)), Coordinate(ReadSingleLittleEndian(data[4..])),
                Coordinate(ReadSingleLittleEndian(data[8..])));
        }
        for (int i = 0; i < expected.Length; i++)
        {
            var patch = Entry(info, i, 176);
            var start = Vertex(patch);
            if (!remaining.Remove(start, out var brush) || ReadInt32LittleEndian(patch[12..]) != 81 * i ||
                ReadInt32LittleEndian(patch[16..]) != 128 * i || ReadInt32LittleEndian(patch[20..]) != 3)
                throw new InvalidDataException("Unexpected terrain location, power or index.");
            int size = brush.Max.X - start.X;
            if (size != brush.Max.Y - start.Y || size % 8 != 0)
                throw new InvalidDataException("Expected square tiles on an integer sample grid.");
            // Full, aligned neighbors only. Edge order is west, north, east, south.
            var adjacent = new Point[] { start with { X = start.X - size }, start with { Y = start.Y + size },
                start with { X = start.X + size }, start with { Y = start.Y - size } };
            for (int edge = 0; edge < 4; edge++)
            {
                var neighbor = patch[(48 + edge * 12)..];
                int wanted = indices.GetValueOrDefault(adjacent[edge], ushort.MaxValue);
                if (ReadUInt16LittleEndian(neighbor) != wanted || ReadUInt16LittleEndian(neighbor[6..]) != ushort.MaxValue ||
                    wanted != ushort.MaxValue && (neighbor[2] != 0 || neighbor[3] != 0 || neighbor[4] != 0))
                    throw new InvalidDataException($"Broken terrain adjacency at {start}, edge {edge}.");
            }
            var face = Entry(faces, ReadUInt16LittleEndian(patch[36..]), 56);
            if (ReadInt16LittleEndian(face[12..]) != i || ReadInt16LittleEndian(face[8..]) != 4)
                throw new InvalidDataException("Expected a quadrilateral terrain base.");
            var corners = new HashSet<Point> { start, brush.Max, start with { X = brush.Max.X }, start with { Y = brush.Max.Y } };
            for (int j = 0; j < 4; j++)
            {
                int edge = ReadInt32LittleEndian(Entry(surfaceEdges, ReadInt32LittleEndian(face[4..]) + j, 4));
                if (edge == int.MinValue) throw new InvalidDataException("Invalid terrain edge.");
                var pair = Entry(edges, Math.Abs(edge), 4);
                int v = ReadUInt16LittleEndian(edge < 0 ? pair[2..] : pair);
                if (!corners.Remove(Vertex(Entry(vertices, v, 12)))) throw new InvalidDataException("Terrain footprint changed.");
            }
            for (int j = 0; j < 81; j++)
            {
                var v = Entry(samples, 81 * i + j, 20);
                int h = brush.Terrain!.Height(j % 9, j / 9);
                var position = (start.X + (j % 9) * size / 8, start.Y + (j / 9) * size / 8, start.Z);
                if (!shared.TryAdd(position, h) && shared[position] != h)
                    throw new InvalidDataException($"Inconsistent terrain seam at {position}.");
                float z = ReadSingleLittleEndian(v[8..]), distance = ReadSingleLittleEndian(v[12..]);
                // VRAD/VBSP normalization may round a vertical unit vector by a float ULP.
                if (ReadSingleLittleEndian(v) != 0 || ReadSingleLittleEndian(v[4..]) != 0 ||
                    !float.IsFinite(z) || Math.Abs(z - (h == 0 ? 0 : 1)) > 0.000001f ||
                    !float.IsFinite(distance) || Math.Abs(distance - h) > 0.00001f || ReadSingleLittleEndian(v[16..]) != 0)
                    throw new InvalidDataException("Compiled terrain height or direction changed.");
            }
        }
    }

    public static FloorLighting Measure(ReadOnlySpan<byte> planes, ReadOnlySpan<byte> faces, ReadOnlySpan<byte> lighting, int elevation = 0)
    {
        if (faces.Length % 56 != 0 || lighting.Length % 4 != 0) throw new InvalidDataException("Invalid face or lighting length.");
        var samples = new List<double>();
        for (int i = 0; i < faces.Length; i += 56)
        {
            var face = faces[i..];
            var (axis, distance) = Plane(planes, ReadUInt16LittleEndian(face));
            if (distance != (axis < 0 ? -elevation : elevation) || (face[2] == 0 ? axis : -axis) != 3) continue;
            int offset = ReadInt32LittleEndian(face[20..]);
            int w = ReadInt32LittleEndian(face[36..]), h = ReadInt32LittleEndian(face[40..]);
            if (face[16] != 0 || offset < 0 || offset % 4 != 0 || w is < 0 or > 256 || h is < 0 or > 256)
                throw new InvalidDataException("Unexpected base floor lightmap.");
            int count = (w + 1) * (h + 1);
            if (offset > lighting.Length - 4 * count || count > 1000000 - samples.Count)
                throw new InvalidDataException("Invalid floor lightmap extent.");
            for (int j = 0; j < count; j++)
            {
                var rgb = lighting[(offset + 4 * j)..];
                // Relative intensity only. Ignore additional bump directions and styles.
                double intensity = 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
                samples.Add(Math.ScaleB(intensity, unchecked((sbyte)rgb[3])));
            }
        }
        samples.Sort();
        if (samples.Count == 0 || samples[^1] == 0) throw new InvalidDataException("Missing or completely dark base floor lightmap.");
        double p90 = samples[(samples.Count - 1) * 9 / 10];
        double p10 = samples[(samples.Count - 1) / 10];
        return new(samples.Count, samples.Count(v => v == 0), p90 == 0 ? 0 : Math.Round(p10 / p90, 3));
    }
}

public sealed record FloorLighting(int Samples, int Black, double P10ToP90);
