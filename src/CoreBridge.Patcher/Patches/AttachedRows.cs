using System.Collections;

// Only CoreBridge_* method bodies are transplanted. The declarations below
// bind to UI.dll at patch time and also let the offline tests run without TS3.
#nullable disable
#pragma warning disable CS0649
namespace CoreBridge.Patcher.Patches.Attached;

// IDs 5500 + outcome are count-only samples in the existing telemetry stream.
internal static class RowOutcome
{
    internal const int Hit = 0, FirstOrChangedSim = 1, MissingSim = 2, ShortInput = 3,
        Filtered = 4, Career = 5, UnknownInput = 6, ActiveCallback = 7, Geometry = 8,
        TempCell = 9, TooFewRows = 10, MissingRow = 11, DeadRow = 12, PreviousStore = 13,
        Owner = 14, Moving = 15, Hover = 16, DeadChild = 17, Tail = 18, Replay = 19;
}

internal struct CASPart { }
internal interface ICASModel { object CurrentSimDescription { get; } }
internal class WindowBase
{
    public bool Disposed { get; set; }
    public bool InitCalled { get; set; }
    public bool Visible { get; set; }
    public string Caption { get; set; }
    public string TooltipText { get; set; }
    public object Tag { get; set; }
    public object CreateTooltipCallbackFunction { get; set; }
    public virtual WindowBase GetChildByID(uint id, bool recursive) => null;
}
internal class Window : WindowBase { public object Drawable { get; set; } }
internal class ImageDrawable { public UIImage Image { get; set; } }
internal class UIImage { public virtual void Dispose() { } }
internal class CatalogProductFilter : WindowBase { public bool Filtered { get; set; } }
internal class Scrollbar { public int Value { get; set; } public int TargetValue { get; set; } }
internal class Grid
{
    public virtual WindowBase GetCellWindow(int column, int row) => null;
    public virtual bool ClearCell(int column, int row) => false;
    public virtual bool ScrollToCell(int column, int row) => false;
}

internal class CASClothingRow : Window
{
    internal class ClothingThumbnail { public UIImage mThumbnail; }
    public object mObjectOfInterest, mRowController;
    public WindowBase[] mGridWindows;
    public Window[] mThumbnailWindows;
    public bool[] mEffectPlaying;
    public bool mTempWindowValid;
    public WindowBase mTargetWindow, mTempWindow;
    public int mSelectedItem, mTargetWindowIndex;
    public float mDirection;
    public ArrayList mItems;
    public void SetArrowGlow(bool value) { }
    public void PopulateGrid(bool fast) { }

    internal int CoreBridge_Ready(object owner, bool replace)
    {
        if (Disposed || !InitCalled) return RowOutcome.DeadRow;
        if (mRowController != owner) return RowOutcome.Owner;
        if (replace) return RowOutcome.Hit;
        if (!(mObjectOfInterest is CASPart)) return RowOutcome.PreviousStore;
        if (mDirection != 0) return RowOutcome.Moving;
        for (int i = 0; i < mEffectPlaying.Length; i++)
        {
            if (mEffectPlaying[i]) return RowOutcome.Hover;
            if (mGridWindows[i].Disposed || mThumbnailWindows[i].Disposed) return RowOutcome.DeadChild;
        }
        return RowOutcome.Hit;
    }

    internal void CoreBridge_Reset()
    {
        SetArrowGlow(false);
        mSelectedItem = -1;
        mTargetWindowIndex = -1;
        mTargetWindow = null;
        mTempWindowValid = false;
        mTempWindow = null;
        for (int i = 0; i < mGridWindows.Length; i++)
        {
            var cell = mGridWindows[i];
            cell.Visible = false;
            cell.Tag = null;
            cell.TooltipText = "";
            var wardrobe = cell.GetChildByID(41, true);
            if (wardrobe != null) wardrobe.Visible = false;
            var remove = cell.GetChildByID(39, true);
            if (remove != null) remove.Visible = false;
            var drawable = mThumbnailWindows[i].Drawable as ImageDrawable;
            if (drawable != null) drawable.Image = null;
        }
        // CreateGridItems clears mItems without doing the release in Dispose.
        for (int i = 0; i < mItems.Count; i++)
        {
            var item = (ClothingThumbnail)mItems[i];
            var image = item.mThumbnail;
            item.mThumbnail = null;
            if (image != null) image.Dispose();
        }
    }
}

internal class ItemGrid
{
    public Grid mGrid;
    public Scrollbar mVScrollbar;
    public int mLastEntryJ, mTempEntryI, mTempEntryJ;
    public bool mbHorizontalScrolling, mPopulating;
    public int EntriesCountI { get; set; }
    public int EntriesCountJ { get; set; }
    public int SelectedItem { get; set; }
    public int Count => mLastEntryJ + 1;
    public virtual void AbortPopulating() { }
    public void UpdateScrollbar() { }

    internal CASClothingRow CoreBridge_At(int index) => (CASClothingRow)mGrid.GetCellWindow(0, index);

    internal int CoreBridge_Prepare(object owner, int keep, bool store)
    {
        // Abort clears the enumerator but cannot unwind a callback on the stack.
        if (mPopulating) return RowOutcome.ActiveCallback;
        AbortPopulating();
        if (mbHorizontalScrolling || EntriesCountI != 1) return RowOutcome.Geometry;
        if (mTempEntryI != -1) return RowOutcome.TempCell;
        if (Count < keep) return RowOutcome.TooFewRows;
        for (int i = 0; i < keep; i++)
        {
            var row = CoreBridge_At(i);
            if (row == null) return RowOutcome.MissingRow;
            int reason = row.CoreBridge_Ready(owner, store && i == 0);
            if (reason != 0) return reason;
        }
        SelectedItem = -1;
        // Deferred population must see just the synchronous prefix.
        for (int i = Count - 1; i >= keep; i--)
        {
            var old = mGrid.GetCellWindow(0, i);
            old.CreateTooltipCallbackFunction = null;
            old.Tag = null;
            if (!mGrid.ClearCell(0, i)) return RowOutcome.Tail;
        }
        mLastEntryJ = keep - 1;
        if (EntriesCountJ != keep) EntriesCountJ = keep;
        mVScrollbar.Value = 0;
        mVScrollbar.TargetValue = 0;
        UpdateScrollbar();
        mGrid.ScrollToCell(0, 0);
        return RowOutcome.Hit;
    }

    // Use AddItem's existing replacement branch. Never rebind a BuyTask target.
    internal void CoreBridge_StartStore()
    {
        var old = CoreBridge_At(0);
        old.CreateTooltipCallbackFunction = null;
        old.Tag = null;
        mTempEntryI = 0;
        mTempEntryJ = 0;
    }

    internal void CoreBridge_EndStore(CASClothingRow fresh)
    {
        mLastEntryJ = 3;
        if (mTempEntryI != -1 || CoreBridge_At(0) != fresh) throw new InvalidOperationException();
    }

    internal void CoreBridge_Abort()
    {
        mPopulating = false;
        AbortPopulating();
    }
}

internal class CASClothingCategory
{
    public ICASModel mModel;
    public WindowBase mCategoryText, mSortButton;
    public CatalogProductFilter mContentTypeFilter;
    public ItemGrid mClothingTypesGrid;
    public ArrayList mPartsList, mPartPresetsList;
    public static int sAccessoriesSelection;
    public bool CoreBridge_Hot;
    public int CoreBridge_Next;
    public object CoreBridge_Sim;
    public string GetClothingStateName(int state) => "Career";
    public virtual void CoreBridge_CAS_PopulateGrid() { }

    public virtual void CoreBridge_Report(int reason) { }

    internal int CoreBridge_Prefix()
    {
        if (mPartsList.Count < 4) return -RowOutcome.ShortInput;
        if (mContentTypeFilter.Filtered) return -RowOutcome.Filtered;
        if (mCategoryText.Caption == GetClothingStateName(8)) return -RowOutcome.Career;
        var offers = mPartsList[0] as IList;
        for (int i = offers == null ? 0 : 1; i < 4; i++)
            if (!(mPartsList[i] is CASPart)) return -RowOutcome.UnknownInput;
        return offers != null && offers.Count == 0 ? 3 : 4;
    }

    internal CASClothingRow CoreBridge_Take()
    {
        var row = mClothingTypesGrid.CoreBridge_At(CoreBridge_Next++);
        row.CoreBridge_Reset();
        return row;
    }

    internal void CoreBridge_EmptyStore()
    {
        mSortButton.Tag = mContentTypeFilter.Filtered || mContentTypeFilter.Visible;
    }

    internal void CoreBridge_Run()
    {
        object previous = CoreBridge_Sim;
        CoreBridge_Sim = null;
        CoreBridge_Hot = false;
        int saved = sAccessoriesSelection;
        int presets = mPartPresetsList.Count;
        int outcome = RowOutcome.FirstOrChangedSim;
        object sim = null;
        try
        {
            sim = mModel.CurrentSimDescription;
            if (sim == null) outcome = RowOutcome.MissingSim;
            else if (sim == previous)
            {
                int keep = CoreBridge_Prefix();
                bool store = keep == 4 && mPartsList[0] is IList;
                outcome = keep < 0 ? -keep : mClothingTypesGrid.CoreBridge_Prepare(this, keep, store);
                if (outcome == RowOutcome.Hit)
                {
                    CoreBridge_Next = store ? 1 : 0;
                    CoreBridge_Hot = true;
                    CoreBridge_CAS_PopulateGrid();
                    CoreBridge_Hot = false;
                    CoreBridge_Sim = sim;
                    CoreBridge_Report(RowOutcome.Hit);
                    return;
                }
            }
        }
        catch (Exception)
        {
            outcome = RowOutcome.Replay;
            CoreBridge_Hot = false;
            mClothingTypesGrid.CoreBridge_Abort();
            sAccessoriesSelection = saved;
            if (mPartPresetsList.Count > presets)
                mPartPresetsList.RemoveRange(presets, mPartPresetsList.Count - presets);
        }
        CoreBridge_Report(outcome);
        CoreBridge_CAS_PopulateGrid();
        CoreBridge_Sim = sim;
    }
}
