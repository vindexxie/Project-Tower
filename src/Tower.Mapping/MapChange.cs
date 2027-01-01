namespace Tower.Mapping;

// A patch is keyed by semantic identity, not by collection position, matching
// dimensions or native selection. Preserve the actual unchanged objects.
public sealed record SpaceRename(int Id, string Before, string After);
public sealed record MapChange(Map Result, string[] Added, string[] Removed, string[] Changed, int Retained, SpaceRename[] Renamed)
{
    public string Summary => $"{Added.Length} added · {Removed.Length} removed · {Changed.Length} changed · {Retained} unchanged" +
        (Renamed.Length == 0 ? "" : $" · {Renamed.Length} renamed spaces");

    public static MapChange Between(RoomPlan prior, RoomPlan next)
    {
        if (prior.Design == null || next.Design == null || prior.Design.FamilyId() != next.Design.FamilyId())
            throw new ArgumentException("Review a revision from the same design.");
        var names = prior.Design.Place().ToDictionary(r => r.Slot, r => r.Spec.Name);
        var rooms = next.Design.Place();
        int last = Math.Max(prior.Design.LastId, names.Count);
        if (Math.Max(next.Design.LastId, rooms.Count) < last || rooms.Any(r => r.Slot <= last && !names.ContainsKey(r.Slot)))
            throw new ArgumentException("Cannot reuse a retired space identity.");
        var renamed = rooms.Where(r => names.ContainsKey(r.Slot) && names[r.Slot] != r.Spec.Name)
            .Select(r => new SpaceRename(r.Slot, names[r.Slot], r.Spec.Name)).ToArray();
        var before = prior.At(prior.Batches().Count - 1);
        var after = next.At(next.Batches().Count - 1);
        var previous = before.Brushes.Cast<object>().Concat(before.Entities).ToDictionary(o => Key(o).Number);
        var added = new List<string>();
        var changed = new List<string>();
        int retained = 0;
        static ObjectKey Key(object value) => value is Brush brush ? brush.Key! : ((Entity)value).Key!;
        T Resolve<T>(T value, Func<T, T, bool> equal) where T : class
        {
            var key = Key(value);
            if (!previous.Remove(key.Number, out var old)) added.Add(key.Path);
            else if (old is T item && equal(item, value))
            {
                retained++;
                return Key(item) == key ? item : value;
            }
            else changed.Add(key.Path);
            return value;
        }
        var result = new Map(
            after.Brushes.Select(b => Resolve(b, (a, z) => a.Terrain == z.Terrain && a.Faces.SequenceEqual(z.Faces))).ToArray(),
            after.Entities.Select(e => Resolve(e, (a, z) => a.ClassName == z.ClassName && a.Origin == z.Origin &&
                a.Properties.SequenceEqual(z.Properties))).ToArray());
        if (Vmf.Serialize(result) != Vmf.Serialize(after)) throw new InvalidDataException("Patch differs from expected design.");
        return new(result, added.ToArray(), previous.Values.Select(o => Key(o).Path).ToArray(), changed.ToArray(), retained, renamed);
    }
}
