using System.Globalization;
using System.Text.RegularExpressions;

namespace Tower.Mapping;

public sealed record SavedObject(ObjectKey Planned, int SavedId);

public sealed record RoomInspection(int MapVersion, int Solids, int Faces, int Entities)
{
    public static (string Position, string Look) SavedCamera(string vmf)
    {
        var cameras = ReadBlocks(vmf).One("cameras");
        if (cameras.Get("activecamera") != "0") throw new InvalidDataException("No known active saved camera.");
        var camera = cameras.One("camera");
        return (camera.Get("position"), camera.Get("look"));
    }

    // A fixture assertion for Tower's line-oriented VMF and stock Hammer's saved equivalent.
    // The reader never writes back and deliberately does not accept all KeyValues dialects.
    public static RoomInspection Verify(string vmf, bool includeFixture = true) => Verify(vmf, Room.Demo(includeFixture));

    public static RoomInspection Verify(string vmf, Map expected) => Verify(vmf, expected, null);

    // Historical evidence only. Never bind live objects using these numbers.
    public static IReadOnlyList<SavedObject> CompareIds(string vmf, Map expected)
    {
        var matches = new List<SavedObject>();
        Verify(vmf, expected, matches);
        if (matches.Count != expected.Brushes.Count + expected.Entities.Count)
            throw new ArgumentException("Choose a named design with keyed objects.");
        return matches.AsReadOnly();
    }

    private static RoomInspection Verify(string vmf, Map expected, List<SavedObject>? matchesById)
    {
        void Observe(ObjectKey? key, Block saved)
        {
            if (key != null) matchesById?.Add(new(key, int.Parse(saved.Get("id"), CultureInfo.InvariantCulture)));
        }
        var root = ReadBlocks(vmf);
        int terrains = expected.Brushes.Count(b => b.Terrain != null);
        if (root.Descendants("dispinfo").Count() != terrains || terrains > 0 && vmf != Vmf.Serialize(expected))
            throw new InvalidDataException("Unexpected or altered displacement data.");
        var world = root.One("world");
        string version = world.Get("mapversion");
        if (world.Get("classname") != "worldspawn" || world.Get("skyname") != expected.Sky ||
            version != root.One("versioninfo").Get("mapversion") ||
            !int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int revision) || revision < 1)
            throw new InvalidDataException("Unexpected world properties or map revision.");

        var solids = world.Named("solid").ToArray();
        var entities = root.Named("entity").ToArray();
        var sides = solids.SelectMany(s => s.Named("side")).ToArray();
        if (solids.Length != expected.Brushes.Count || entities.Length != expected.Entities.Count ||
            root.Descendants("solid").Count() != solids.Length || root.Descendants("entity").Count() != entities.Length)
            throw new InvalidDataException("Unexpected number or location of room objects.");

        // Hammer may reuse an object ID as a side ID. Each ID space must be unique on its own.
        CheckIds(solids.Concat(entities).Append(world));
        CheckIds(sides);
        var actual = solids.Select(s => (Solid: s, Faces: s.Named("side")
            .Select(f => (f.Get("plane"), f.Get("material"), f.Get("uaxis"), f.Get("vaxis")))
            .Order().ToArray())).ToList();
        foreach (var brush in expected.Brushes)
        {
            var wanted = brush.Faces.Select(f => ($"({f.A}) ({f.B}) ({f.C})", f.Material, f.U, f.V)).Order();
            int index = actual.FindIndex(item => item.Faces.SequenceEqual(wanted));
            if (index == -1) throw new InvalidDataException($"Brush at {brush.Min} missing or changed.");
            if (matchesById != null && actual.Skip(index + 1).Any(item => item.Faces.SequenceEqual(wanted)))
                throw new InvalidDataException("Ambiguous brush match.");
            Observe(brush.Key, actual[index].Solid);
            actual.RemoveAt(index);
        }

        foreach (var entity in expected.Entities)
        {
            var matches = entities.Where(e => e.Get("classname") == entity.ClassName && e.Get("origin") == entity.Origin.ToString()).ToArray();
            if (matches.Length != 1 || matches[0].Get("origin") != entity.Origin.ToString() ||
                entity.Properties.Any(pair => matches[0].Get(pair.Key) != pair.Value))
                throw new InvalidDataException($"Expected one unchanged {entity.ClassName}.");
            Observe(entity.Key, matches[0]);
        }
        return new(revision, solids.Length, sides.Length, entities.Length);
    }

    private static void CheckIds(IEnumerable<Block> blocks)
    {
        var ids = new HashSet<int>();
        foreach (var b in blocks)
            if (!int.TryParse(b.Get("id"), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
                id < 1 || !ids.Add(id))
                throw new InvalidDataException("Duplicate or invalid ID.");
    }

    private sealed class Block(string name)
    {
        public string Name => name;
        public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Block> Children { get; } = [];
        public IEnumerable<Block> Named(string key) => Children.Where(b => b.Name == key);
        public IEnumerable<Block> Descendants(string key) =>
            Named(key).Concat(Children.SelectMany(c => c.Descendants(key)));
        public string Get(string key) => Fields.TryGetValue(key, out string? value)
            ? value : throw new InvalidDataException($"Missing {name}.{key}.");
        public Block One(string key) => Named(key).ToArray() is [var child]
            ? child : throw new InvalidDataException($"Expected a single {key} block.");
    }

    private static Block ReadBlocks(string vmf)
    {
        using var reader = new StringReader(vmf);
        var stack = new Stack<Block>();
        stack.Push(new("root"));
        string? pending = null;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (pending != null)
            {
                if (line != "{" || stack.Count >= 32) throw new InvalidDataException("Invalid VMF block.");
                var child = new Block(pending);
                stack.Peek().Children.Add(child);
                stack.Push(child);
                pending = null;
            }
            else if (line == "}" && stack.Count > 1) stack.Pop();
            else if (Regex.IsMatch(line, @"^[a-zA-Z0-9_]+$")) pending = line;
            else
            {
                var pair = Regex.Match(line, "^\"([^\"]+)\"\\s+\"([^\"]*)\"$");
                if (!pair.Success || !stack.Peek().Fields.TryAdd(pair.Groups[1].Value, pair.Groups[2].Value))
                    throw new InvalidDataException("Unsupported VMF line or repeated key.");
            }
        }
        if (pending != null || stack.Count != 1) throw new InvalidDataException("Incomplete VMF.");
        return stack.Pop();
    }
}
