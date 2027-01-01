using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace Tower.Mapping;

// A placement tree determines positions. Independent passages can join branches.
public enum Side { East, West, North, South }
public sealed record Attachment(string Parent, Side Side, int Offset = 0, int Width = 128);
public sealed record Passage(int A, int B, int Width = 128);
public sealed record SunDirection(int Azimuth = 135, int Elevation = 60);
public sealed record Space(string Name, int Width, int Depth, int Height,
    Attachment? To = null, string Walls = "concrete", string Light = "warm",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Relief = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Sky = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Id = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Tiled = false);
public sealed record PlacedSpace(Space Spec, int X, int Y, int Slot)
{
    public int Left => X - Spec.Width / 2;
    public int Right => X + Spec.Width / 2;
    public int Bottom => Y - Spec.Depth / 2;
    public int Top => Y + Spec.Depth / 2;
    public Point Center => new(X, Y, 0);
    public ObjectKey Key(int part, string role) => new(2000 * Slot + part, Spec.Name + "/" + role);
}
public sealed record Leg(Point A, Point B);

public sealed record Blueprint
{
    public IReadOnlyList<Space> Spaces { get; private init; }
    public string Focus { get; private init; }
    // Omit new fields on legacy records to preserve their exact serialized digest.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid Family { get; private init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LastId { get; private init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Passage>? Passages { get; private init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SunDirection? Sun { get; private init; }
    public const int MaxId = 512;

    public Blueprint(IReadOnlyList<Space> spaces, string? focus = null, Guid family = default,
        int lastId = 0, IReadOnlyList<Passage>? passages = null, SunDirection? sun = null)
    {
        if (spaces == null || spaces.Count is < 1 or > 16 || spaces.Any(s => s == null))
            throw new ArgumentException("A design requires 1–16 named spaces.");
        Spaces = Array.AsReadOnly(spaces.ToArray());
        Family = family;
        LastId = lastId;
        if (sun != null && (!spaces.Any(s => s.Sky) || sun.Azimuth is < 0 or > 359 || sun.Elevation is < 10 or > 90))
            throw new ArgumentException("Add daylight first. Use a sun azimuth of 0–359 and an elevation of 10–90 degrees.");
        Sun = sun;
        if (family == Guid.Empty)
        {
            if (lastId != 0 || spaces.Any(s => s.Id != 0) || passages != null)
                throw new ArgumentException("Inconsistent legacy space IDs.");
        }
        else if (lastId is < 1 or > MaxId || spaces[0].Id != 1 || spaces.Any(s => s.Id < 1 || s.Id > lastId) ||
            spaces.Select(s => s.Id).Distinct().Count() != spaces.Count)
            throw new ArgumentException($"Expected unique space IDs within the design's allocation limit of {MaxId}.");
        if (passages != null)
        {
            if (passages.Count is < 1 or > 32 || passages.Any(p => p == null || p.A >= p.B ||
                !spaces.Any(s => s.Id == p.A) || !spaces.Any(s => s.Id == p.B) ||
                p.Width is < 80 or > 256 || p.Width % 16 != 0) ||
                passages.DistinctBy(p => (p.A, p.B)).Count() != passages.Count)
                throw new ArgumentException("Use unique pairs of existing spaces and passage widths of 80–256 on a 16-unit grid.");
            Passages = Array.AsReadOnly(passages.ToArray());
        }
        Focus = focus ?? spaces[^1].Name;
        if (!spaces.Any(s => s.Name == Focus)) throw new ArgumentException("Unknown design focus.");
    }

    public bool Equals(Blueprint? other) => other != null && Focus == other.Focus && Family == other.Family &&
        LastId == other.LastId && Sun == other.Sun && Spaces.SequenceEqual(other.Spaces) && (Passages ?? []).SequenceEqual(other.Passages ?? []);
    public override int GetHashCode() => (Passages ?? []).Aggregate(
        Spaces.Aggregate(HashCode.Combine(Focus, Family, LastId, Sun), HashCode.Combine), HashCode.Combine);

    // Legacy revisions agree on an identity namespace derived from their original design.
    public Guid FamilyId() => Family != Guid.Empty ? Family : new Guid(System.Security.Cryptography.SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(this)).AsSpan(0, 16));

    public static Side Opposite(Side side) => side switch
    {
        Side.East => Side.West,
        Side.West => Side.East,
        Side.North => Side.South,
        Side.South => Side.North,
        _ => throw new ArgumentException("Invalid side.")
    };

    public IReadOnlyList<PlacedSpace> Place()
    {
        var rooms = new List<PlacedSpace>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in Spaces)
        {
            if (s.Name == null || !Regex.IsMatch(s.Name, @"\A[a-z][a-z0-9_-]{0,23}\z") ||
                s.Name is "it" or "there" || !names.Add(s.Name))
                throw new ArgumentException("Give each space a unique one-word name of up to 24 characters.");
            if (s.Width is < 384 or > 2048 || s.Depth is < 384 or > 2048 || s.Height is < 192 or > 640 ||
                s.Width % 32 != 0 || s.Depth % 32 != 0 || s.Height % 32 != 0)
                throw new ArgumentException($"Use multiples of 32 for {s.Name}. Width and depth 384–2048, height 192–640.");
            if (s.Walls is not ("metal" or "concrete") || s.Light is not ("warm" or "neutral" or "cool"))
                throw new ArgumentException("Unknown wall finish or lighting.");
            if ((s.Relief != 0 || s.Tiled) && (s.Relief is < 8 or > 64 || s.Relief % 8 != 0 || s.Width < 768 || s.Depth < 768))
                throw new ArgumentException("Use a space at least 768 × 768 for terrain. Height must be 8–64 in steps of 8.");
            int x = 0, y = 0;
            if (s.To is { } link)
            {
                var parent = rooms.Find(r => r.Spec.Name == link.Parent) ??
                    throw new ArgumentException($"Attach {s.Name} to an earlier named space.");
                if (!Enum.IsDefined(link.Side) || link.Width is < 80 or > 256 || link.Width % 16 != 0 ||
                    link.Offset is < -2048 or > 2048 || link.Offset % 16 != 0)
                    throw new ArgumentException("Use a compass side, an offset on the 16-unit grid and a passage width of 80–256 on that grid.");
                x = link.Side switch
                {
                    Side.East => parent.Right + s.Width / 2,
                    Side.West => parent.Left - s.Width / 2,
                    _ => parent.X + link.Offset
                };
                y = link.Side switch
                {
                    Side.North => parent.Top + s.Depth / 2,
                    Side.South => parent.Bottom - s.Depth / 2,
                    _ => parent.Y + link.Offset
                };
            }
            else if (rooms.Count > 0) throw new ArgumentException("Every additional space needs an attachment.");
            var room = new PlacedSpace(s, x, y, s.Id == 0 ? rooms.Count + 1 : s.Id);
            if (rooms.Find(r => room.Left < r.Right && room.Right > r.Left && room.Top > r.Bottom && room.Bottom < r.Top) is { } hit)
                throw new ArgumentException($"{s.Name} overlaps {hit.Spec.Name}. Try another side or offset.");
            if (room.Left < -8192 || room.Right > 8192 || room.Bottom < -8192 || room.Top > 8192)
                throw new ArgumentException("Design exceeds the supported region of ±8192 units.");
            rooms.Add(room);
        }
        return rooms.AsReadOnly();
    }

    public RoomPlan Plan()
    {
        var rooms = Place();
        return new(rooms.Max(r => r.Right) - rooms.Min(r => r.Left),
            rooms.Max(r => r.Top) - rooms.Min(r => r.Bottom), rooms.Max(r => r.Spec.Height), Design: this);
    }

    public Projection Project(RoomPlan plan)
    {
        if (Plan() != plan) throw new ArgumentException("Inconsistent design envelope or mixed planning modes.");
        return new Projection(Place(), Passages ?? [], Sun ?? new());
    }
}
