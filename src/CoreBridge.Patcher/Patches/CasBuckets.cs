using System.Collections;

namespace CoreBridge.Patcher.Patches;

// The emitter binds this stand-in to the game's boxed CASPart, including its BodyType field.
internal readonly struct CatalogPart(uint bodyType, int key, uint flags = uint.MaxValue)
{
    internal readonly uint BodyType = bodyType;
    internal readonly uint AgeGenderSpecies = flags;
    internal readonly int Key = key;
}

internal static class CasBuckets
{
    internal static ArrayList Select(ArrayList source, uint body, ref object[]? cache,
        object? builder, object? sim, int mode, int age, int gender, int species,
        bool byBody, bool byAgeGender)
    {
        const int last = 60;
        if (builder == null || body >= last || (object)source.GetType() != typeof(ArrayList))
        {
            cache = null;
            return source;
        }

        if (!byBody) body = 0;
        uint required = byAgeGender ? (uint)(age | gender) : 0;
        if (cache != null && cache[0] == source && cache[1] == builder && cache[2] == sim)
        {
            var context = (int[])cache[3];
            if (context[0] == mode && context[1] == age && context[2] == gender && context[3] == species)
            {
                try
                {
                    // TS3's ArrayList.SimpleEnumerator checks _version even on Reset.
                    ((IEnumerator)cache[4]).Reset();
                    // TS3 Sort(IComparer) can permute the array without changing _version.
                    var bucket = ((ArrayList[])cache[5])[body];
                    var positions = (int[])cache[6];
                    int slot = positions[body];
                    int j = bucket.Count;
                    while (j > 0 && source[slot - 1] == bucket[j - 1])
                    {
                        slot = positions[last + slot - 1];
                        j--;
                    }
                    if (j == 0) return bucket;
                }
                catch (InvalidOperationException) { /* Catalog edited in place. */ }
            }
        }

        cache = null;
        var buckets = new ArrayList[last];
        var empty = new ArrayList();
        for (int i = 0; i < last; i++) buckets[i] = empty;
        // One-based reverse links keep the position check proportional to the bucket.
        var links = new int[last + source.Count];
        var version = source.GetEnumerator();
        for (int i = 0; i < source.Count; i++)
        {
            object item = source[i]!;
            var part = (CatalogPart)item;
            if (byAgeGender && (part.AgeGenderSpecies & required) != required) continue;
            uint type = byBody ? part.BodyType : 0;
            if (type >= last) continue;
            if (buckets[type] == empty) buckets[type] = new ArrayList();
            links[last + i] = links[type];
            links[type] = i + 1;
            buckets[type].Add(item);
        }
        var flags = new int[4];
        flags[0] = mode;
        flags[1] = age;
        flags[2] = gender;
        flags[3] = species;
        cache = new object[] { source, builder, sim!, flags, version, buckets, links };
        return buckets[body];
    }
}
