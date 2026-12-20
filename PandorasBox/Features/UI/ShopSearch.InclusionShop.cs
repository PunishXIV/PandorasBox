using Dalamud.Hooking;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using PandorasBox.Helpers;
using PandorasBox.UI;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

// The Item Exchange window (InclusionShop) used by Sundry Splendors and the scrip exchanges.
public unsafe partial class ShopSearch {
    private static readonly ShopLayout InclusionShopLayout = new(
        AddonName: "InclusionShop", RowAnchorNodeId: 10, ListNodeId: 19, WindowNodeId: 23, HeaderTextNodeId: 12,
        NodesBelowSearchRow: [11, 17, 18, 19, 20, 21, 22]);

    private const uint CategoryDropDownNodeId = 7;
    private const uint SubCategoryDropDownNodeId = 9;
    // Both buttons beside the dropdowns are this wide, so they line up; it fits "Next match (999)".
    private const float DropDownButtonWidth = 150f;

    // AgentInclusionShop callbacks, sent by the window's dropdowns.
    private const int SelectCategoryEvent = 12;
    private const int SelectSubCategoryEvent = 13;

    // Stands in for a subcategory index in a jump: the bottom one in the dropdown, whatever its index.
    private const int LastSubCategory = -1;

    // ClassJobCategory "All Classes".
    private const uint AllClassesJobCategoryId = 1;

    // Waiting longer than this for the agent to take a jump means it didn't.
    private const int MaxJumpWaitFrames = 30;

    private delegate void BuildInclusionShopItemsDelegate(AgentInclusionShop* agent);
    private const string BuildInclusionShopItemsSig = "48 89 5C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 55 41 54 41 55 41 56 41 57 48 8D AC 24 ?? ?? ?? ?? B8 70 B8 00 00";

    private Hook<BuildInclusionShopItemsDelegate>? buildInclusionShopItemsHook;
    private SearchRow? inclusionShopSearch;
    private AddonButton? myJobButton;
    private AddonButton? nextMatchButton;

    private (InclusionShopFilter Filter, uint ShopId) pagesCountedFor;
    private (uint ShopId, byte JobId) myJobPageFoundFor;
    private bool? lastUseMogVaultForOwned;
    private InclusionShopPage? myJobPage;
    private List<InclusionShopPage> pagesWithMatches = [];
    private (int CategoryTab, int SubCategoryIndex, int FramesWaited)? pendingJump;

    private void EnableInclusionShop() {
        buildInclusionShopItemsHook ??= GameHooks.FromSignature<BuildInclusionShopItemsDelegate>(BuildInclusionShopItemsSig, BuildInclusionShopItemsDetour);
        buildInclusionShopItemsHook.Enable();

        var hideRegistered = new HideRegisteredSetting(() => Config.ShowHideRegisteredCheckbox, () => Config.HideRegistered, value => {
            Config.HideRegistered = value;
            SaveConfig();
        });
        inclusionShopSearch = new SearchRow(InclusionShopLayout, hideWhenListHidden: false, hideRegistered, RefreshInclusionShop, () => [
            new SearchBarNodes.Checkbox("Affordable only", Config.AffordableOnly, value => SetInclusionShopOption(ref Config.AffordableOnly, value)),
            new SearchBarNodes.Checkbox("Hide owned", Config.HideOwned, value => SetInclusionShopOption(ref Config.HideOwned, value)),
        ], BuildInclusionShopSearchHelp);

        myJobButton = new AddonButton(InclusionShopLayout.AddonName, addon => addon->GetNodeById(CategoryDropDownNodeId), AddonButton.Placement.RightOfAnchor,
            // On the job's own category already, all the button still does is open the best gear.
            label: () => FindMyJobPage() is { } page && IsCategoryOpen(page.CategoryTab) ? "Best gear" : "My job",
            onClick: JumpToMyJob,
            enabled: () => pendingJump is null && FindMyJobPage() is { } page && !IsMyJobPageOpen(page),
            minWidth: DropDownButtonWidth);
        myJobButton.Enable();

        nextMatchButton = new AddonButton(InclusionShopLayout.AddonName, addon => addon->GetNodeById(SubCategoryDropDownNodeId), AddonButton.Placement.RightOfAnchor,
            label: () => $"Next match ({CountMatchesOnOtherPages()})",
            onClick: JumpToNextMatch,
            enabled: () => pendingJump is null && CountMatchesOnOtherPages() > 0,
            onUpdate: addon => {
                RefreshIfMogVaultSettingChanged();
                ContinueJump(addon);
            },
            minWidth: DropDownButtonWidth);
        nextMatchButton.Enable();
    }

    private void DisableInclusionShop() {
        inclusionShopSearch?.Dispose();
        inclusionShopSearch = null;
        myJobButton?.Dispose();
        myJobButton = null;
        nextMatchButton?.Dispose();
        nextMatchButton = null;
        pendingJump = null;
        RefreshInclusionShop();
        buildInclusionShopItemsHook?.Disable();
    }

    // Reflects the feature's options, as the row is rebuilt each time the window opens.
    private string BuildInclusionShopSearchHelp() {
        var lines = new List<string> {
            "Searches item names. You can also type:",
            "il 130 - item level 130",
            "il 120-140 - item levels 120 to 140",
            "il 130+ - item level 130 and above",
        };
        lines.Add(PandorasBox.Config.SearchCategoriesAndJobs
            ? "A slot, job or category, e.g. ring, PLD or Disciple of the Land"
            : "Turn on \"Also search categories and jobs\" in Pandora's Box Settings to search by slot or job too.");
        if (PandorasBox.Config.SearchUseRegex) lines.Add("Regular expressions are on, e.g. ^Augmented|Choker$");
        lines.Add("Next match jumps to another page with matches.");
        return string.Join("\n", lines);
    }

    // The settings page saves that option without telling the feature, so the open window watches for it.
    private void RefreshIfMogVaultSettingChanged() {
        var hasChanged = lastUseMogVaultForOwned is { } last && last != Config.UseMogVaultForOwned;
        lastUseMogVaultForOwned = Config.UseMogVaultForOwned;
        if (hasChanged && Config.HideOwned) inclusionShopSearch?.RequestRefresh();
    }

    private void SetInclusionShopOption(ref bool option, bool value) {
        option = value;
        SaveConfig();
        inclusionShopSearch?.RequestRefresh();
    }

    // Null when the window lists everything.
    private InclusionShopFilter? CreateInclusionShopFilter() {
        if (inclusionShopSearch is null) return null;

        var (text, itemLevels) = ItemLevelFilter.Extract(inclusionShopSearch.Text);
        ItemSearch? search = null;
        if (text.Length > 0) {
            var settings = (text, PandorasBox.Config.SearchUseRegex, PandorasBox.Config.SearchCategoriesAndJobs);
            if (lastSearch?.Settings != settings) lastSearch = new ItemSearch(settings);
            search = lastSearch;
        }

        var filter = new InclusionShopFilter(search, itemLevels, Config.ShowHideRegisteredCheckbox && Config.HideRegistered,
            Config.HideOwned, Config.HideOwned && Config.UseMogVaultForOwned, Config.AffordableOnly);
        return filter.IsEmpty ? null : filter;
    }

    private sealed record InclusionShopFilter(ItemSearch? Search, ItemLevelFilter? ItemLevels, bool HideRegistered, bool HideOwned,
        bool CountRetainersAsOwned, bool AffordableOnly) {
        public bool IsEmpty => Search is null && ItemLevels is null && !HideRegistered && !HideOwned && !AffordableOnly;

        // Whether there's anything to search for, as opposed to only hiding things; only then are other pages counted.
        public bool IsSearching => Search is not null || ItemLevels is not null;

        // Affordability is checked separately, from the costs the agent has worked out for the open page.
        public bool Shows(uint itemId) {
            if (Search is not null && !Search.Matches(itemId)) return false;
            if (ItemLevels is { } levels && !levels.Matches(itemId)) return false;
            if (HideRegistered && IsRegistered(itemId)) return false;
            return !(HideOwned && (IsOwned(itemId) || CountRetainersAsOwned && MogVault.IsOwned(itemId)));
        }
    }

    /// <summary>An "il 130", "il 120-140" or "il 130+" term in the search text.</summary>
    private sealed record ItemLevelFilter(int Min, int Max) {
        private static readonly Regex Term = new(@"\bil(?:vl)?\s*[:=]?\s*(\d+)\s*(?:(\+)|-\s*(\d+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static (string RemainingText, ItemLevelFilter? Filter) Extract(string text) {
            var match = Term.Match(text);
            if (!match.Success) return (text, null);

            var min = int.Parse(match.Groups[1].Value);
            var max = match.Groups[2].Success ? int.MaxValue : match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : min;
            return (text.Remove(match.Index, match.Length).Trim(), new ItemLevelFilter(Math.Min(min, max), Math.Max(min, max)));
        }

        public bool Matches(uint itemId)
            => Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && item.LevelItem.RowId >= Min && item.LevelItem.RowId <= Max;
    }

    // Counts what's worn, in the armoury and in the bags, high quality or not.
    private static bool IsOwned(uint itemId) {
        var inventory = InventoryManager.Instance();
        return inventory->GetInventoryItemCount(itemId, false, true, true, 0) + inventory->GetInventoryItemCount(itemId, true, true, true, 0) > 0;
    }

    // The MogVault plugin's record of what the current character holds, retainers included.
    private static class MogVault {
        private static readonly ICallGateSubscriber<bool> IsReady = Svc.PluginInterface.GetIpcSubscriber<bool>("MogVault.IsReady");
        private static readonly ICallGateSubscriber<uint, bool, long> GetItemCount = Svc.PluginInterface.GetIpcSubscriber<uint, bool, long>("MogVault.GetItemCount");

        // False when MogVault isn't installed or hasn't loaded its data yet.
        public static bool IsOwned(uint itemId) {
            try {
                return IsReady.InvokeFunc() && GetItemCount.InvokeFunc(itemId, true) > 0;
            }
            catch (IpcNotReadyError) {
                return false;
            }
        }
    }

    private static InclusionShopData* GetInclusionShopData() {
        var agent = AgentInclusionShop.Instance();
        return agent == null ? null : (InclusionShopData*)agent->Data;
    }

    private bool RefreshInclusionShop() {
        pagesCountedFor = default;
        if (!TryGetAddonByName<AtkUnitBase>(InclusionShopLayout.AddonName, out var addon) || !addon->IsReady) return true;

        var data = GetInclusionShopData();
        if (data != null) data->Flags |= InclusionShopData.RebuildListFlag;
        return true;
    }

    // The game lists the open page's items here and records which item each row is, which is what a purchase
    // goes by. Items to hide are made to look old while "Show only recently added items" is on, which the game
    // skips, so the rows and that record stay in step.
    private void BuildInclusionShopItemsDetour(AgentInclusionShop* agent) {
        var filter = CreateInclusionShopFilter();
        var data = agent == null ? null : (InclusionShopData*)agent->Data;
        var subCategory = filter is null || data == null ? null : data->GetSelectedSubCategory();
        if (subCategory == null) {
            buildInclusionShopItemsHook!.Original(agent);
            return;
        }

        var itemCount = Math.Min((int)subCategory->ItemCount, InclusionShopSubCategory.MaxItems);
        Span<bool> shown = stackalloc bool[itemCount];
        try {
            for (var i = 0; i < itemCount; i++) {
                var item = subCategory->GetItem(i);
                shown[i] = filter!.Shows(item->FirstReceiveItemId) && (!filter.AffordableOnly || item->IsAffordable);
            }
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            buildInclusionShopItemsHook!.Original(agent);
            return;
        }

        var savedFlags = data->Flags;
        var onlyRecentlyAdded = (savedFlags & InclusionShopData.OnlyRecentlyAddedFlag) != 0;
        Span<ushort> savedAddedIn = stackalloc ushort[itemCount];
        for (var i = 0; i < itemCount; i++) {
            var item = subCategory->GetItem(i);
            savedAddedIn[i] = item->AddedIn;
            if (!shown[i]) item->AddedIn = 0;
            else if (!onlyRecentlyAdded) item->AddedIn = ushort.MaxValue;
        }
        data->Flags |= InclusionShopData.OnlyRecentlyAddedFlag;

        try {
            buildInclusionShopItemsHook!.Original(agent);
        }
        finally {
            for (var i = 0; i < itemCount; i++)
                subCategory->GetItem(i)->AddedIn = savedAddedIn[i];
            data->Flags = (byte)((data->Flags & ~InclusionShopData.OnlyRecentlyAddedFlag) | (savedFlags & InclusionShopData.OnlyRecentlyAddedFlag));
        }
    }

    private readonly record struct InclusionShopPage(int CategoryTab, int SubCategoryIndex, int Matches);

    private int CountMatchesOnOtherPages() {
        var data = GetInclusionShopData();
        if (data == null) return 0;

        var total = 0;
        foreach (var page in GetPagesWithMatches(data))
            if (!IsOpenPage(data, page)) total += page.Matches;
        return total;
    }

    private static bool IsOpenPage(InclusionShopData* data, InclusionShopPage page)
        => data->SelectedSubCategoryTab != 0 && data->SelectedCategoryTab == page.CategoryTab && data->SelectedSubCategoryIndex == page.SubCategoryIndex;

    // Every page's items come from the game data: the agent only holds the open category's.
    private List<InclusionShopPage> GetPagesWithMatches(InclusionShopData* data) {
        var filter = CreateInclusionShopFilter();
        if (filter is null || !filter.IsSearching) return [];
        if (pagesCountedFor == (filter, data->InclusionShopId)) return pagesWithMatches;

        pagesCountedFor = (filter, data->InclusionShopId);
        pagesWithMatches = [];
        var seriesSheet = Svc.Data.GetSubrowExcelSheet<InclusionShopSeries>();
        try {
            for (var tab = 0; tab < data->VisibleCategoryCount; tab++) {
                var category = data->GetCategory(data->CategoryIndexMap[tab]);
                if (!seriesSheet.TryGetRow(category->SeriesRowId, out var series)) continue;

                for (var subCategoryIndex = 0; subCategoryIndex < series.Count; subCategoryIndex++) {
                    var matches = CountMatches(series[subCategoryIndex].SpecialShop, filter);
                    if (matches > 0) pagesWithMatches.Add(new InclusionShopPage(tab, subCategoryIndex, matches));
                }
            }
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            pagesWithMatches = [];
        }

        return pagesWithMatches;
    }

    private static int CountMatches(RowRef<SpecialShop> shop, InclusionShopFilter filter) {
        if (!shop.IsValid) return 0;

        var matches = 0;
        foreach (var listing in shop.Value.Item) {
            var itemId = listing.ReceiveItems[0].Item.RowId;
            if (itemId != 0 && filter.Shows(itemId)) matches++;
        }
        return matches;
    }

    private void JumpToNextMatch() {
        var data = GetInclusionShopData();
        if (data == null) return;

        var pages = GetPagesWithMatches(data);
        if (pages.Count == 0) return;

        // The first page after the open one, wrapping round to the start.
        var openPosition = (data->SelectedCategoryTab, data->SelectedSubCategoryTab == 0 ? -1 : data->SelectedSubCategoryIndex);
        var next = pages.Find(page => (page.CategoryTab, page.SubCategoryIndex).CompareTo(openPosition) > 0);
        if (next == default) next = pages[0];
        if (IsOpenPage(data, next)) return;

        pendingJump = (next.CategoryTab, next.SubCategoryIndex, 0);
    }

    // Opens the bottom subcategory too, which is the category's best gear.
    private void JumpToMyJob() {
        if (FindMyJobPage() is { } page)
            pendingJump = (page.CategoryTab, page.SubCategoryIndex, 0);
    }

    private static bool IsCategoryOpen(int tab) {
        var data = GetInclusionShopData();
        return data != null && data->SelectedCategoryTab == tab;
    }

    private static bool IsMyJobPageOpen(InclusionShopPage page) {
        var data = GetInclusionShopData();
        if (data == null) return false;
        if (page.SubCategoryIndex != LastSubCategory) return IsOpenPage(data, page);
        return data->SelectedCategoryTab == page.CategoryTab && data->SelectedSubCategoryTab == data->VisibleSubCategoryCount - 1;
    }

    // The page with the highest item level gear made for the current job. Gear any class can wear is left out, as
    // every combat category has some. Scrip exchanges give their gear categories no job, so the category's own job
    // is only the fallback.
    private InclusionShopPage? FindMyJobPage() {
        var data = GetInclusionShopData();
        if (data == null) return null;

        var jobId = (byte)PlayerState.Instance()->CurrentClassJobId;
        if (myJobPageFoundFor == (data->InclusionShopId, jobId)) return myJobPage;

        myJobPageFoundFor = (data->InclusionShopId, jobId);
        try {
            myJobPage = FindBestGearPage(data, jobId)
                ?? (FindJobCategoryTab(data, jobId) is { } tab ? new InclusionShopPage(tab, LastSubCategory, 0) : null);
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            myJobPage = null;
        }
        return myJobPage;
    }

    private static InclusionShopPage? FindBestGearPage(InclusionShopData* data, byte jobId) {
        var seriesSheet = Svc.Data.GetSubrowExcelSheet<InclusionShopSeries>();
        InclusionShopPage? bestPage = null;
        var bestItemLevel = 0u;
        for (var tab = 0; tab < data->VisibleCategoryCount; tab++) {
            var category = data->GetCategory(data->CategoryIndexMap[tab]);
            if (!seriesSheet.TryGetRow(category->SeriesRowId, out var series)) continue;

            for (var subCategoryIndex = 0; subCategoryIndex < series.Count; subCategoryIndex++) {
                var itemLevel = GetHighestWearableItemLevel(series[subCategoryIndex].SpecialShop, jobId);
                if (itemLevel <= bestItemLevel) continue;

                bestItemLevel = itemLevel;
                bestPage = new InclusionShopPage(tab, subCategoryIndex, 0);
            }
        }
        return bestPage;
    }

    private static uint GetHighestWearableItemLevel(RowRef<SpecialShop> shop, byte jobId) {
        if (!shop.IsValid) return 0;

        var highest = 0u;
        foreach (var listing in shop.Value.Item) {
            var item = listing.ReceiveItems[0].Item;
            if (!item.IsValid || item.Value.EquipSlotCategory.RowId == 0) continue;

            var jobCategoryId = item.Value.ClassJobCategory.RowId;
            if (jobCategoryId != AllClassesJobCategoryId && IsInJobCategory(jobCategoryId, jobId))
                highest = Math.Max(highest, item.Value.LevelItem.RowId);
        }
        return highest;
    }

    // The game opens the window on this category: the first whose jobs include the current one.
    private static int? FindJobCategoryTab(InclusionShopData* data, byte jobId) {
        for (var tab = 0; tab < data->VisibleCategoryCount; tab++)
            if (IsInJobCategory(data->GetCategory(data->CategoryIndexMap[tab])->ClassJobCategoryId, jobId))
                return tab;
        return null;
    }

    private static bool IsInJobCategory(uint jobCategoryId, byte jobId) {
        var jobCategories = Svc.Data.GetExcelSheet<RawRow>(name: "ClassJobCategory");
        // Column 0 is the name; after it there's one flag per ClassJob, in row order.
        return jobCategoryId != 0 && jobCategories.TryGetRow(jobCategoryId, out var jobCategory)
            && jobId + 1 < jobCategory.Columns.Count && jobCategory.ReadColumn(jobId + 1) is true;
    }

    // Choosing a category has to finish before the agent knows that category's subcategories, so a jump takes a few frames.
    private void ContinueJump(AtkUnitBase* addon) {
        if (pendingJump is not { } jump) return;

        var data = GetInclusionShopData();
        if (data == null || jump.FramesWaited > MaxJumpWaitFrames) {
            pendingJump = null;
            return;
        }

        if (data->SelectedCategoryTab != jump.CategoryTab) {
            if (jump.FramesWaited == 0) SelectCategory(addon, jump.CategoryTab);
            pendingJump = jump with { FramesWaited = jump.FramesWaited + 1 };
            return;
        }

        for (var subCategoryTab = 1; subCategoryTab < data->VisibleSubCategoryCount; subCategoryTab++) {
            var isWanted = jump.SubCategoryIndex == LastSubCategory
                ? subCategoryTab == data->VisibleSubCategoryCount - 1
                : data->SubCategoryIndexMap[subCategoryTab] == jump.SubCategoryIndex;
            if (!isWanted) continue;

            Callback.Fire(addon, false, SelectSubCategoryEvent, (uint)subCategoryTab);
            SelectDropDownItem(addon, SubCategoryDropDownNodeId, subCategoryTab);
            pendingJump = null;
            return;
        }

        pendingJump = jump with { FramesWaited = jump.FramesWaited + 1 };
    }

    private static void SelectCategory(AtkUnitBase* addon, int tab) {
        Callback.Fire(addon, false, SelectCategoryEvent, (uint)tab);
        SelectDropDownItem(addon, CategoryDropDownNodeId, tab);
    }

    // The dropdowns only change themselves when clicked, so they're set to match.
    private static void SelectDropDownItem(AtkUnitBase* addon, uint nodeId, int index) {
        var node = addon->GetComponentNodeById(nodeId);
        if (node == null || node->Component == null) return;
        ((AtkComponentDropDownList*)node->Component)->SelectItem(index);
    }

    // AgentInclusionShop.AgentData.
    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct InclusionShopData {
        // Set by the "Show only recently added items" checkbox.
        public const byte OnlyRecentlyAddedFlag = 4;
        // AgentInclusionShop.Update resends the open page's items to the window when set.
        public const byte RebuildListFlag = 1;

        [FieldOffset(0x188)] public uint InclusionShopId;
        [FieldOffset(0x190)] private InclusionShopCategory firstCategory;
        // Dropdown position to Categories index.
        [FieldOffset(0x1180)] public fixed byte CategoryIndexMap[30];
        [FieldOffset(0x119E)] public byte VisibleCategoryCount;
        [FieldOffset(0x11D0)] public byte SelectedCategoryTab;
        [FieldOffset(0x11D1)] public byte SelectedSubCategoryIndex;
        // Includes the "Select a subcategory" entry at the top.
        [FieldOffset(0x124B)] public byte VisibleSubCategoryCount;
        // 0 while "Select a subcategory" is chosen.
        [FieldOffset(0x124C)] public byte SelectedSubCategoryTab;
        // Dropdown position to SubCategories index.
        [FieldOffset(0x124D)] public fixed byte SubCategoryIndexMap[60];
        [FieldOffset(0x128E)] public byte Flags;

        public InclusionShopCategory* GetCategory(int index)
            => (InclusionShopCategory*)Unsafe.AsPointer(ref firstCategory) + index;

        public InclusionShopSubCategory* GetSelectedSubCategory() {
            if (SelectedSubCategoryTab == 0) return null;

            var category = GetCategory(CategoryIndexMap[SelectedCategoryTab]);
            return category->SubCategories == null ? null : category->SubCategories + SelectedSubCategoryIndex;
        }
    }

    // AgentInclusionShop.Category.
    [StructLayout(LayoutKind.Explicit, Size = 0x88)]
    private unsafe struct InclusionShopCategory {
        [FieldOffset(0x0A)] public ushort SeriesRowId;
        [FieldOffset(0x0C)] public byte ClassJobCategoryId;
        [FieldOffset(0x78)] public InclusionShopSubCategory* SubCategories;
    }

    // AgentInclusionShop.SubCategory: one SpecialShop.
    [StructLayout(LayoutKind.Explicit, Size = 0x1E80)]
    private unsafe struct InclusionShopSubCategory {
        public const int MaxItems = 60;

        [FieldOffset(0x70)] private InclusionShopItem firstItem;
        [FieldOffset(0x1E78)] public byte ItemCount;

        public InclusionShopItem* GetItem(int index)
            => (InclusionShopItem*)Unsafe.AsPointer(ref firstItem) + index;
    }

    // AgentInclusionShop.Item: one SpecialShop listing.
    [StructLayout(LayoutKind.Explicit, Size = 0x80)]
    private unsafe struct InclusionShopItem {
        private const int CostCount = 3;

        // How much of each cost the player has; AgentInclusionShop.Update keeps these current.
        [FieldOffset(0x0C)] public fixed uint CostsHeld[CostCount];
        [FieldOffset(0x20)] public fixed uint CostAmounts[CostCount];
        [FieldOffset(0x2C)] public uint FirstReceiveItemId;
        [FieldOffset(0x3C)] public fixed uint CostItemIds[CostCount];
        // Compared against 750 by "Show only recently added items".
        [FieldOffset(0x6A)] public ushort AddedIn;

        public bool IsAffordable {
            get {
                for (var i = 0; i < CostCount && CostItemIds[i] != 0; i++)
                    if (CostsHeld[i] < CostAmounts[i]) return false;
                return true;
            }
        }
    }
}
