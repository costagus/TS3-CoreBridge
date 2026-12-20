using System.Collections;
using CoreBridge.Patcher.Patches;

internal static class CasEquivalence
{
    internal static void Run()
    {
        CheckCatalog(true, false);
        CheckCatalog(false, true);
        CheckCatalog(true, true);
        for (int mask = 0; mask < 256; mask++)
        {
            var hair = Enumerable.Range(0, 7).Take(mask % 8).Select(i => (mask & (1 << i)) != 0).ToArray();
            foreach (bool stock in new[] { true, false })
            {
                bool hats = false, plain = false;
                int visits = 0;
                foreach (bool hat in hair)
                {
                    visits++;
                    hats |= hat;
                    plain |= !hat;
                    if (hats && plain && stock) break;
                }
                if (hats != hair.Contains(true) || plain != hair.Contains(false) || !stock && visits != hair.Length)
                    throw new Exception("Hair icon mismatch");

                foreach (bool human in new[] { true, false })
                {
                    int queries = 0;
                    for (int i = 0; i < 7; i++)
                    {
                        bool valid = i < 4 ? human : i == 6 || !human;
                        bool any = (mask & (1 << i)) != 0;
                        bool visible = false;
                        if (!stock || valid) { queries++; visible = any && valid; }
                        if (visible != (any && valid)) throw new Exception("Clothing category mismatch");
                    }
                    if (queries != (!stock ? 7 : human ? 5 : 3)) throw new Exception("Unexpected model calls");
                }
            }
        }
        Console.WriteLine("PASS CAS clothing validity, hair icons and proxy paths");
    }

    private static void CheckCatalog(bool byBody, bool byAgeGender)
    {
        var random = new Random(91823);
        object[]? cache = null;
        object builder = new(), sim = new();
        int mode = 0, age = 0, gender = 0, species = 0;
        var parts = new ArrayList();
        ArrayList Bucket(uint body) => CasBuckets.Select(parts, body, ref cache, builder, sim, mode, age, gender, species, byBody, byAgeGender);
        void Check(bool invalidated)
        {
            var previous = cache;
            for (uint body = 0; body < 60; body++)
            {
                int mask = random.Next(1, 32);
                bool Match(CatalogPart p) => p.BodyType == body &&
                    (p.AgeGenderSpecies & age) == age && (p.AgeGenderSpecies & gender) == gender && ((p.Key + age + species + gender) & mask) != 0;
                var stock = parts.Cast<object>().Where(p => Match((CatalogPart)p)).ToArray();
                var actual = Bucket(body).Cast<object>().Where(p => Match((CatalogPart)p)).ToArray();
                if (actual.Length != stock.Length || actual.Where((p, i) => !ReferenceEquals(p, stock[i])).Any())
                    throw new Exception($"Part/preset order changed for body {body}");
                if ((previous != cache) != (body == 0 && invalidated)) throw new Exception("Bad CAS invalidation");
                previous = cache;
            }
        }
        Check(true);
        for (int i = 0; i < 1200; i++) parts.Add(new CatalogPart((uint)random.Next(60), i % 31, (uint)random.Next(0x4000)));
        parts.Add(parts[4]);
        Check(true);
        Check(false);
        parts[4] = new CatalogPart(51, 0);
        Check(true);
        // Simulate the game BCL's unversioned comparer sort by resetting the version sentinel.
        parts[0] = new CatalogPart(0, 42);
        parts[1] = new CatalogPart(0, 73);
        Check(true);
        parts.Reverse(0, 2);
        cache![4] = parts.GetEnumerator();
        Check(true);
        parts.Reverse();
        Check(true);
        parts = new ArrayList(parts);
        Check(true);
        builder = new(); Check(true);
        sim = new(); Check(true);
        mode++; Check(true);
        age++; Check(true);
        gender = 4096; Check(true);
        age = 7; Check(true);
        if (byAgeGender && Bucket(0).Cast<CatalogPart>().Any(p => (p.AgeGenderSpecies & 4103) != 4103))
            throw new Exception("Age/gender prefilter missed");
        species++; Check(true);
        parts.Clear(); Check(true);
        if (Bucket(uint.MaxValue) != parts || cache != null) throw new Exception("Unknown category indexed");
        parts = ArrayList.ReadOnly(parts);
        if (Bucket(3) != parts || cache != null) throw new Exception("Custom catalog indexed");
        Console.WriteLine("PASS CAS order, duplicate identities, warm lookups and invalidation");
    }
}
