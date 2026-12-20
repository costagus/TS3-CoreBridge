internal static class GridEquivalence
{
    private sealed record Preset(uint Id, uint Index, uint Content, uint KeyedContent, bool User, bool Worn);

    private static (int Selected, bool Filterable, List<Preset> Items, int Indices, int Categories)
        Populate(Preset[] source, uint[] cells, bool reuseIndex, bool reuseFilter)
    {
        var items = new List<Preset>();
        int selected = -1, indices = 0, categories = 0;
        bool filterable = false;
        foreach (var p in source)
        {
            uint Lookup() { indices++; return p.Index; }
            uint content = 0;
            if (p.Id != uint.MaxValue)
            {
                uint index = Lookup();
                content = p.Content;
                if (content == 0 && (reuseIndex ? index : Lookup()) == p.Index && p.User) content = 4;
            }
            if ((content & 8) != 0) continue;
            uint? category = null;
            bool match = false;
            bool filtered = cells.Length > 0 && cells[0] != 0;
            filterable |= filtered;
            if (filtered || !filterable)
            {
                foreach (var mask in cells)
                {
                    if (mask == 0) continue;
                    if (!reuseFilter || !category.HasValue)
                    {
                        categories++;
                        category = p.KeyedContent;
                    }
                    if ((category.Value & mask) == 0) continue;
                    match = true;
                    break;
                }
            }
            if (filtered && !match) continue;
            filterable |= match;
            if (p.Worn) selected = items.Count;
            items.Add(p);
        }
        return (selected, filterable, items, indices, categories);
    }

    internal static void Run()
    {
        var random = new Random(37);
        bool savedIndices = false, savedCategories = false;
        for (int i = 0; i < 10000; i++)
        {
            var cells = Enumerable.Range(0, random.Next(12)).Select(_ => (uint)random.Next(8)).ToArray();
            var source = Enumerable.Range(0, random.Next(24)).Select(j => new Preset(
                j % 6 == 0 ? uint.MaxValue : (uint)(j % 3), j % 2 == 0 ? uint.MaxValue : (uint)j,
                j % 3 == 0 ? 0 : (uint)random.Next(16), (uint)random.Next(8), random.Next(2) == 0, j % 5 == 0)).ToArray();
            if (source.Length > 3) source[^1] = source[1];
            var stock = Populate(source, cells, false, false);
            for (int mode = 1; mode <= 3; mode++)
            {
                var actual = Populate(source, cells, (mode & 1) != 0, (mode & 2) != 0);
                if (stock.Selected != actual.Selected || stock.Filterable != actual.Filterable ||
                    stock.Items.Count != actual.Items.Count ||
                    stock.Items.Where((p, j) => !ReferenceEquals(p, actual.Items[j])).Any() ||
                    actual.Indices > stock.Indices || actual.Categories > stock.Categories)
                    throw new Exception($"CAS preset mismatch, case {i}, mode {mode}");
                savedIndices |= actual.Indices < stock.Indices;
                savedCategories |= actual.Categories < stock.Categories;
            }
        }
        if (!savedIndices || !savedCategories) throw new Exception("Missing repeated lookup case");
        Console.WriteLine("PASS CAS preset lookup model, 10000 catalogs x 3 configurations");
    }
}
