using System.Collections;
using CoreBridge.Patcher.Patches.Attached;

internal static class RowReuseTests
{
    private sealed class Model : ICASModel { public object CurrentSimDescription { get; set; } = new(); }
    private sealed class Image : UIImage { public int Releases; public override void Dispose() => Releases++; }
    private sealed class Cells : Grid
    {
        internal readonly List<CASClothingRow> Rows = new();
        public override WindowBase GetCellWindow(int column, int row) => Rows[row];
        public override bool ClearCell(int column, int row) { Rows.RemoveAt(row); return true; }
    }
    private sealed class PendingGrid : ItemGrid
    {
        internal bool Pending = true;
        public override void AbortPopulating() => Pending = false;
    }
    private sealed class Category : CASClothingCategory
    {
        internal bool Reject;
        internal int Cold, Hot;
        internal readonly List<int> Results = new();
        public override void CoreBridge_Report(int reason) => Results.Add(reason);
        public override void CoreBridge_CAS_PopulateGrid()
        {
            if (!CoreBridge_Hot) { Cold++; return; }
            Hot++;
            if (mPartsList[0] is IList offers)
            {
                if (offers.Count == 0) CoreBridge_EmptyStore();
                else
                {
                    var grid = mClothingTypesGrid;
                    grid.CoreBridge_StartStore();
                    if (grid.mTempEntryI != 0 || grid.mTempEntryJ != 0) throw new Exception("Store slot");
                    var fresh = new CASClothingRow { InitCalled = true, mRowController = this, mObjectOfInterest = offers };
                    ((Cells)grid.mGrid).Rows[0] = fresh;
                    grid.mLastEntryJ = 0;
                    grid.mTempEntryI = grid.mTempEntryJ = -1;
                    grid.CoreBridge_EndStore(fresh);
                }
            }
            for (int i = CoreBridge_Next; i < CoreBridge_Prefix(); i++)
            {
                var row = CoreBridge_Take();
                row.mItems.Clear();
                if (Reject)
                {
                    mPartPresetsList.Add(new object());
                    sAccessoriesSelection = 17;
                    throw new InvalidOperationException();
                }
                if (i == 1) mClothingTypesGrid.SelectedItem = CoreBridge_Next - 1;
            }
        }
    }

    public static void Run()
    {
        var cells = new Cells();
        var model = new Model();
        var grid = new PendingGrid { mGrid = cells, mVScrollbar = new Scrollbar { Value = 3 },
            EntriesCountI = 1, mLastEntryJ = 4, mTempEntryI = -1 };
        var category = new Category { mClothingTypesGrid = grid, mModel = model, mContentTypeFilter = new(),
            mPartsList = new ArrayList { new List<object>(), new CASPart(), new CASPart(), new CASPart() },
            mPartPresetsList = new(), mCategoryText = new(), mSortButton = new() };
        var image = new Image();
        for (int i = 0; i < 5; i++)
            cells.Rows.Add(new CASClothingRow { mRowController = category, mObjectOfInterest = new CASPart(),
                InitCalled = true, mGridWindows = [new Window { Tag = "old", Visible = true }],
                mThumbnailWindows = [new Window { Drawable = new ImageDrawable() }], mEffectPlaying = [false],
                mItems = new ArrayList { new CASClothingRow.ClothingThumbnail { mThumbnail = i == 0 ? image : null } } });
        var first = cells.Rows[0];
        category.CoreBridge_Run();
        category.CoreBridge_Run();
        if (category.Hot != 1 || category.Cold != 1 || grid.SelectedItem != 1 || grid.mVScrollbar.Value != 0 ||
            cells.Rows.Count != 3 || cells.Rows[0] != first || first.mGridWindows[0].Tag != null || image.Releases != 1)
            throw new Exception("Attached prefix or image lifetime mismatch");
        first.Disposed = true;
        category.CoreBridge_Run();
        first.Disposed = false;
        model.CurrentSimDescription = new();
        category.CoreBridge_Run();
        category.mPartsList[0] = new CASPart();
        category.CoreBridge_Run();
        category.mPartsList[0] = new List<object> { "offer" };
        category.CoreBridge_Run();
        category.mPartsList[0] = new List<object>();
        category.Reject = true;
        category.CoreBridge_Run();
        if (category.Hot != 2 || category.Cold != 6 || category.CoreBridge_Hot || image.Releases != 1 ||
            category.mPartPresetsList.Count != 0 || CASClothingCategory.sAccessoriesSelection != 0)
            throw new Exception("Unsafe fallback or rollback");
        if (!category.Results.SequenceEqual(new[] { 1, 0, 12, 1, 10, 10, 19 }) || grid.Pending)
            throw new Exception("Unexpected miss or pending tick");
        grid.mPopulating = grid.Pending = true;
        if (grid.CoreBridge_Prepare(category, 3, false) != RowOutcome.ActiveCallback || !grid.Pending)
            throw new Exception("Aborted a live enumerator");
        grid.mPopulating = false;
        category.Reject = false;
        cells.Rows.Insert(0, new CASClothingRow { mObjectOfInterest = new List<object> { "old" },
            mRowController = category, InitCalled = true });
        grid.mLastEntryJ = 3;
        for (int i = 0; i < 4; i++)
        {
            var old = cells.Rows[0];
            category.mPartsList[0] = new List<object> { i };
            category.CoreBridge_Run();
            if (category.Results[^1] != RowOutcome.Hit || grid.Pending || cells.Rows[0] == old ||
                cells.Rows[1] != first || grid.SelectedItem != 1 || grid.Count != 4)
                throw new Exception("Store replacement lost the attached part prefix");
        }
        first.mEffectPlaying[0] = true;
        category.CoreBridge_Run();
        if (category.Results[^1] != RowOutcome.Hover) throw new Exception("Missing hover guard");
        Console.WriteLine("PASS attached rows, tail removal, Sim, Store, disposal and cold replay");
    }
}
