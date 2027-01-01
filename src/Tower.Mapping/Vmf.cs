using System.Globalization;
using System.Text;

namespace Tower.Mapping;

// Write a fresh Source 1 VMF. Never round-trip arbitrary user files through this subset.
public static class Vmf
{
    public static string Serialize(Map map)
    {
        var text = new StringBuilder();
        int depth = 0, id = 0;
        void Line(string s) => text.Append('\t', depth).Append(s).Append("\r\n");
        void Open(string name) { Line(name); Line("{"); depth++; }
        void Close() { depth--; Line("}"); }
        void Pair(string key, string value)
        {
            static bool Invalid(string s) => s.Any(c => c is < ' ' or > '~' or '"' or '\\');
            if (key.Length == 0 || Invalid(key) || Invalid(value))
                throw new ArgumentException("Invalid VMF token in the supported ASCII subset.");
            Line($"\"{key}\" \"{value}\"");
        }
        var used = new HashSet<int>();
        void Id(ObjectKey? key = null)
        {
            if (key != null) id = key.Number - 1;
            if (!used.Add(++id) || id < 1) throw new InvalidDataException("Invalid or duplicate VMF ID.");
            Pair("id", id.ToString(CultureInfo.InvariantCulture));
        }

        Open("versioninfo");
        Pair("editorversion", "400");
        Pair("editorbuild", "0");
        Pair("mapversion", "1");
        Pair("formatversion", "100");
        Pair("prefab", "0");
        Close();
        Open("viewsettings");
        Pair("bSnapToGrid", "1");
        Pair("bShowGrid", "1");
        Pair("nGridSpacing", "16");
        Close();
        Open("world");
        Id();
        Pair("mapversion", "1");
        Pair("classname", "worldspawn");
        Pair("skyname", map.Sky);
        foreach (var brush in map.Brushes)
        {
            Open("solid");
            Id(brush.Key);
            foreach (var f in brush.Faces)
            {
                Open("side");
                Id();
                Pair("plane", $"({f.A}) ({f.B}) ({f.C})");
                Pair("material", f.Material);
                Pair("uaxis", f.U);
                Pair("vaxis", f.V);
                Pair("rotation", "0");
                Pair("lightmapscale", "16");
                Pair("smoothing_groups", "0");
                if (brush.Terrain != null && f == brush.Faces[^1])
                    brush.Terrain.Write(brush.Min with { Z = brush.Max.Z }, Open, Close, Pair);
                Close();
            }
            Close();
        }
        Close();
        foreach (var entity in map.Entities)
        {
            Open("entity");
            Id(entity.Key);
            Pair("classname", entity.ClassName);
            Pair("origin", entity.Origin.ToString());
            foreach (var (key, value) in entity.Properties)
            {
                if (key.ToLowerInvariant() is "classname" or "origin" or "id")
                    throw new ArgumentException("Duplicate entity field.");
                Pair(key, value);
            }
            Close();
        }
        Open("cameras");
        Pair("activecamera", "0");
        Open("camera");
        var spawn = map.Entities.FirstOrDefault(e => e.ClassName == "info_player_start")?.Origin ?? new Point(-144, -128, 8);
        Pair("position", $"[{new Point(spawn.X - 56, spawn.Y - 72, 100)}]");
        Pair("look", $"[{new Point(spawn.X + 224, spawn.Y + 192, 114)}]");
        Close();
        Close();
        return text.ToString();
    }

    public static void Create(string path, Map map)
    {
        var bytes = Encoding.ASCII.GetBytes(Serialize(map));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
    }
}
