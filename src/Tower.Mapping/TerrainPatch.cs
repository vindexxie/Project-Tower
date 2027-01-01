using System.Globalization;

namespace Tower.Mapping;

// A single top-face Source displacement, power 3. The skirt is pinned to
// the surrounding grade. Ordinary structural brushes seal the space below.
public sealed record TerrainPatch(int Rise, int Across = 1, int Column = 0, int Row = 0)
{
    public GroundShape? Shape { get; init; }
    public const int Size = 9;
    public const string Material = "NATURE/GRASSFLOOR002A";

    public int Height(int x, int y)
    {
        if (x is < 0 or >= Size || y is < 0 or >= Size) throw new ArgumentOutOfRangeException();
        if (Shape != null) return Shape.Height(Column * 512 + x * 64, Row * 512 + y * 64);
        if (Across is not (1 or 2) || Column < 0 || Column >= Across || Row < 0 || Row >= Across)
            throw new ArgumentException("Invalid terrain tile.");
        // Sample one height field across the entire inset. Both sides of an
        // internal edge evaluate the same integer coordinates, including corners.
        int u = x + 8 * Column - 4 * Across, v = y + 8 * Row - 4 * Across;
        int square = 16 * Across * Across;
        int weight = (square - u * u) * (square - v * v) * (32 * Across + 2 * u - v);
        int scale = square * square * 32 * Across;
        // Finer sampling reaches the shoulder between the original grid points.
        // Keep the advertised rise a hard ceiling for route clearance.
        return Math.Min(Rise, (weight * Rise + scale / 2) / scale);
    }

    internal void Write(Point start, Action<string> open, Action close, Action<string, string> pair)
    {
        open("dispinfo");
        pair("power", "3");
        pair("startposition", $"[{start}]");
        pair("flags", "0");
        pair("elevation", "0");
        pair("subdiv", "0");
        void Rows(string name, Func<int, int, string> item, int count = Size, int width = Size)
        {
            open(name);
            for (int y = 0; y < count; y++)
                pair($"row{y}", string.Join(' ', Enumerable.Range(0, width).Select(x => item(x, y))));
            close();
        }
        Rows("normals", (_, _) => "0 0 1");
        Rows("distances", (x, y) => Height(x, y).ToString(CultureInfo.InvariantCulture));
        Rows("offsets", (_, _) => "0 0 0");
        Rows("offset_normals", (_, _) => "0 0 1");
        Rows("alphas", (_, _) => "0");
        Rows("triangle_tags", (_, _) => "0 0", Size - 1, Size - 1);
        open("allowed_verts");
        pair("10", "-1 -1 -1 -1 -1 -1 -1 -1 -1 -1");
        close();
        close();
    }
}
