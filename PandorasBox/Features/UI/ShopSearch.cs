using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Utility;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.Services.Controllers;
using KamiToolKit.UI.Nodes;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.String;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe partial class ShopSearch : Feature<ShopSearch.Configs> {
    public override string Name => Strings.ShopSearch_Name;

    public override string Description => Strings.ShopSearch_Description +
        Strings.ShopSearch_DescriptionItemExchange;

    public override FeatureType FeatureType => FeatureType.UI;

    public class Configs : FeatureConfig {
        // Now set in Settings for every search box; kept to carry over what was set here.
        public bool UseRegex = false;
        public bool SearchCategories = false;
        public bool CopiedSearchOptionsToSettings = false;

        [FeatureConfigOption(nameof(Strings.ShopSearch_ShowHideOwnedCheckbox))]
        // The item exchange windows always show the checkbox.
        public bool ShowHideRegisteredCheckbox = false;

        [FeatureConfigOption(nameof(Strings.ShopSearch_HideOwnedCountsRetainers))]
        public bool UseMogVaultForOwned = true;

        // Now part of HideOwned; kept to carry over what was set here.
        public bool HideRegistered = false;

        // Set from the checkboxes in the shop windows.
        public bool HideOwned = false;
        public bool AffordableOnly = false;
    }

    public override bool UseAutoConfig => true;

    private static readonly ShopLayout GilShopLayout = new(
        AddonName: "Shop", RowAnchorNodeId: 4, ListNodeId: 16, WindowNodeId: 23, HeaderTextNodeId: 8,
        NodesBelowSearchRow: [6, 7, 12, 13, 14, 16, 17, 18]);

    private static readonly ShopLayout CurrencyExchangeLayout = new(
        AddonName: "ShopExchangeCurrency", RowAnchorNodeId: 7, ListNodeId: 20, WindowNodeId: 22, HeaderTextNodeId: 14,
        NodesBelowSearchRow: [2, 3, 12, 13, 19, 20, 21]);

    private static readonly ShopLayout ItemExchangeLayout = new(
        AddonName: "ShopExchangeItem", RowAnchorNodeId: 4, ListNodeId: 20, WindowNodeId: 21, HeaderTextNodeId: 13,
        NodesBelowSearchRow: [2, 3, 11, 12, 18, 19, 20]);

    private static readonly ShopLayout GrandCompanyExchangeLayout = new(
        AddonName: "GrandCompanyExchange", RowAnchorNodeId: 43, ListNodeId: 57, WindowNodeId: 58, HeaderTextNodeId: 50,
        NodesBelowSearchRow: [3, 49, 55, 56, 57]);

    private static readonly string[] ExchangeAddonNames = [CurrencyExchangeLayout.AddonName, ItemExchangeLayout.AddonName];

    private const int NormalShopMode = 1;

    private delegate void OpenOrRefreshShopDelegate(ShopEventHandler* shop, byte openWindow);
    private const string OpenOrRefreshShopSig = "40 55 41 56 41 57 48 8D AC 24 ?? ?? ?? ?? B8 C0 28 00 00";

    private delegate void SendGrandCompanyItemsDelegate(GrandCompanyShop* shop);
    private const string SendGrandCompanyItemsSig = "40 56 B8 40 23 00 00";

    private delegate void BuildExchangeItemValuesDelegate(AgentShop* agent, AtkValue* values);
    private const string BuildExchangeItemValuesSig = "48 89 5C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 20 0F B6 99";

    // Refresh values shared by ShopExchangeCurrency and ShopExchangeItem.
    private const int RefreshContentsIndex = 5;
    private const uint RefreshIncludesItemList = 1;
    private const int ItemCountIndex = 4;
    private const int FirstItemNameIndex = 90;
    private const int FirstItemFlagsIndex = 1554;
    // Each listed row's index in AgentShop.ItemReceive.
    private const int FirstListingIndexIndex = 1310;
    private const int CostsPerListing = 3;
    private const int MaxExchangeItems = 122;
    // OnRefresh leaves out items with this flag.
    private const uint HiddenItemFlag = 2;
    // Caps the stack buffers the currency exchange hook sizes from the game's item count.
    private const int MaxExchangeItemsReceived = 1024;

    private Hook<OpenOrRefreshShopDelegate>? openOrRefreshShopHook;
    private Hook<SendGrandCompanyItemsDelegate>? sendGrandCompanyItemsHook;
    private Hook<BuildExchangeItemValuesDelegate>? buildExchangeItemValuesHook;
    private SearchRow? gilShopSearch;
    private SearchRow? currencyExchangeSearch;
    private SearchRow? itemExchangeSearch;
    private SearchRow? grandCompanyExchangeSearch;
    private GrandCompanyTabBadges? grandCompanyTabBadges;

    public override void Enable() {
        // These options moved to Settings; one turned on here before then stays on there.
        if (!Config.CopiedSearchOptionsToSettings) {
            PandorasBox.Config.SearchUseRegex |= Config.UseRegex;
            PandorasBox.Config.SearchCategoriesAndJobs |= Config.SearchCategories;
            PandorasBox.Config.Save();
            Config.CopiedSearchOptionsToSettings = true;
            SaveConfig();
        }

        if (Config.HideRegistered) {
            Config.HideOwned |= Config.ShowHideRegisteredCheckbox;
            Config.HideRegistered = false;
            SaveConfig();
        }

        try {
            openOrRefreshShopHook ??= GameHooks.FromSignature<OpenOrRefreshShopDelegate>(OpenOrRefreshShopSig, OpenOrRefreshShopDetour);
            sendGrandCompanyItemsHook ??= GameHooks.FromSignature<SendGrandCompanyItemsDelegate>(SendGrandCompanyItemsSig, SendGrandCompanyItemsDetour);
            buildExchangeItemValuesHook ??= GameHooks.FromSignature<BuildExchangeItemValuesDelegate>(BuildExchangeItemValuesSig, BuildExchangeItemValuesDetour);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[{Name}] Couldn't find the game functions this needs; it may need updating for this patch.");
            FeatureDisabled = true;
            DisabledReason = Strings.GameFunctionsNotFound;
            return;
        }

        openOrRefreshShopHook.Enable();
        sendGrandCompanyItemsHook.Enable();
        buildExchangeItemValuesHook.Enable();
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreRefresh, ExchangeAddonNames, FilterExchangeList);

        // The buyback tab lists what was sold, which the search doesn't cover.
        var hideOwned = CreateHideOwnedSetting(isCheckboxShown: () => Config.ShowHideRegisteredCheckbox);
        gilShopSearch = new SearchRow(GilShopLayout, hideWhenListHidden: true, hideOwned, RefreshGilShop);
        currencyExchangeSearch = new SearchRow(CurrencyExchangeLayout, hideWhenListHidden: false, hideOwned, () => RefreshExchangeList(CurrencyExchangeLayout));
        itemExchangeSearch = new SearchRow(ItemExchangeLayout, hideWhenListHidden: false, CreateHideOwnedSetting(isCheckboxShown: () => true), () => RefreshExchangeList(ItemExchangeLayout),
            () => [new SearchBarNodes.Checkbox(Strings.ShopSearch_AffordableOnly, Config.AffordableOnly, SetItemExchangeAffordableOnly)]);
        grandCompanyExchangeSearch = new SearchRow(GrandCompanyExchangeLayout, hideWhenListHidden: false, hideOwned, RefreshGrandCompanyExchange);
        grandCompanyTabBadges = new GrandCompanyTabBadges(() => CreateFilter(grandCompanyExchangeSearch));
        try {
            EnableInclusionShop();
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[{Name}] Couldn't find the Item Exchange window's game function; its search is off for this patch.");
        }
        base.Enable();
    }

    public override void Disable() {
        gilShopSearch?.Dispose();
        gilShopSearch = null;
        currencyExchangeSearch?.Dispose();
        currencyExchangeSearch = null;
        itemExchangeSearch?.Dispose();
        itemExchangeSearch = null;
        grandCompanyExchangeSearch?.Dispose();
        grandCompanyExchangeSearch = null;
        grandCompanyTabBadges?.Dispose();
        grandCompanyTabBadges = null;
        DisableInclusionShop();
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreRefresh, ExchangeAddonNames, FilterExchangeList);

        // Open windows would otherwise stay filtered.
        RefreshGilShop();
        RefreshExchangeList(CurrencyExchangeLayout);
        RefreshExchangeList(ItemExchangeLayout);
        RefreshGrandCompanyExchange();
        openOrRefreshShopHook?.Disable();
        sendGrandCompanyItemsHook?.Disable();
        buildExchangeItemValuesHook?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        openOrRefreshShopHook?.Dispose();
        sendGrandCompanyItemsHook?.Dispose();
        buildExchangeItemValuesHook?.Dispose();
        buildInclusionShopItemsHook?.Dispose();
        base.Dispose();
    }

    private void SetItemExchangeAffordableOnly(bool value) {
        Config.AffordableOnly = value;
        SaveConfig();
        itemExchangeSearch?.RequestRefresh();
    }

    private ItemSearch? lastSearch;

    // Null when the shop lists everything.
    private ShopFilter? CreateFilter(SearchRow? row) {
        if (row is null) return null;

        // Without the checkbox there'd be no way to see them again.
        var isItemExchange = row == itemExchangeSearch;
        var hideOwned = Config.HideOwned && (isItemExchange || Config.ShowHideRegisteredCheckbox);
        var filter = new ShopFilter(null, hideOwned, Config.UseMogVaultForOwned, isItemExchange && Config.AffordableOnly);
        if (row.Text.Length == 0) return filter.IsEmpty ? null : filter;

        var settings = (row.Text, PandorasBox.Config.SearchUseRegex, PandorasBox.Config.SearchCategoriesAndJobs);
        if (lastSearch?.Settings != settings) lastSearch = new ItemSearch(settings);
        return filter with { Search = lastSearch };
    }

    private sealed record ShopFilter(ItemSearch? Search, bool HideOwned, bool CountRetainersAsOwned, bool AffordableOnly) {
        public bool IsEmpty => Search is null && !HideOwned && !AffordableOnly;

        // Affordability is checked separately, from the costs the agent keeps for each listing.
        public bool Shows(uint itemId, string fallbackName = "")
            => (Search is null || Search.Matches(itemId, fallbackName)) && !(HideOwned && IsOwnedOrRegistered(itemId, CountRetainersAsOwned));
    }

    private static bool IsOwnedOrRegistered(uint itemId, bool countRetainers) {
        var baseItemId = ItemUtil.GetBaseId(itemId).ItemId;
        return IsRegistered(baseItemId) || IsOwned(baseItemId, countRetainers);
    }

    // Mounts, minions, orchestrion rolls, cards and the like that the character has already learned.
    private static bool IsRegistered(uint itemId)
        => Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && Svc.UnlockState.IsItemUnlockable(item) && Svc.UnlockState.IsItemUnlocked(item);

    private sealed record HideOwnedSetting(Func<bool> IsCheckboxShown, Func<bool> Get, Action<bool> Set, Func<bool> CountsRetainers);

    private HideOwnedSetting CreateHideOwnedSetting(Func<bool> isCheckboxShown) => new(isCheckboxShown, () => Config.HideOwned, value => {
        Config.HideOwned = value;
        SaveConfig();
    }, () => Config.UseMogVaultForOwned);

    // Returns false when the shop is busy and the refresh has to wait.
    private bool RefreshGilShop() {
        if (openOrRefreshShopHook is null) return true;

        // The proxy keeps pointing at the last shop's handler after its window closes.
        if (!TryGetAddonByName<AtkUnitBase>(GilShopLayout.AddonName, out var addon) || !addon->IsReady) return true;

        var proxy = ShopEventHandler.AgentProxy.Instance();
        var shop = proxy == null ? null : proxy->Handler;
        if (shop == null || shop->CurrentMode == 0) return true;

        if (shop->CurrentMode != NormalShopMode || shop->WaitingForTransactionToFinish || shop->WaitingForSellConfirm)
            return false;

        OpenOrRefreshShopDetour(shop, 0);
        return true;
    }

    // The game rebuilds the shop's visible-item list here, so purchases keep pointing at the right items.
    private void OpenOrRefreshShopDetour(ShopEventHandler* shop, byte openWindow) {
        var filter = CreateFilter(gilShopSearch);
        if (filter is null) {
            openOrRefreshShopHook!.Original(shop, openWindow);
            return;
        }

        var itemCount = Math.Clamp(shop->ItemsCount, 0, shop->Items.Length);
        Span<bool> hidden = stackalloc bool[itemCount];
        try {
            for (var i = 0; i < itemCount; i++)
                hidden[i] = !filter.Shows(shop->Items[i].ItemId);
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            openOrRefreshShopHook!.Original(shop, openWindow);
            return;
        }

        Span<byte> savedListingModes = stackalloc byte[itemCount];
        for (var i = 0; i < itemCount; i++) {
            var listing = (ShopItemListing*)Unsafe.AsPointer(ref shop->Items[i]);
            savedListingModes[i] = listing->ListingMode;
            if (hidden[i]) listing->ListingMode = ShopItemListing.NeverListed;
        }

        try {
            openOrRefreshShopHook!.Original(shop, openWindow);
        }
        finally {
            for (var i = 0; i < itemCount; i++)
                ((ShopItemListing*)Unsafe.AsPointer(ref shop->Items[i]))->ListingMode = savedListingModes[i];
        }
    }

    private bool RefreshGrandCompanyExchange() {
        if (sendGrandCompanyItemsHook is null) return true;
        if (!TryGetAddonByName<AtkUnitBase>(GrandCompanyExchangeLayout.AddonName, out var addon) || !addon->IsReady) return true;

        var agent = (AgentGrandCompanyShop*)AgentModule.Instance()->GetAgentByInternalId(AgentId.GrandCompanyExchange);
        if (agent == null || agent->ShopProxy == null || agent->ShopProxy->Shop == null) return true;

        // The exchange confirmation remembers the row it was opened for.
        if (agent->ConfirmDialogAddonId != 0) return false;

        SendGrandCompanyItemsDetour(agent->ShopProxy->Shop);
        return true;
    }

    // Builds the window's list from the shop's items and numbers each listed item's row, which is how a
    // purchase finds its item, so hidden items can't be bought by mistake.
    private void SendGrandCompanyItemsDetour(GrandCompanyShop* shop) {
        // Bought items may be owned now.
        grandCompanyTabBadges?.Recount();
        var filter = CreateFilter(grandCompanyExchangeSearch);
        if (filter is null) {
            sendGrandCompanyItemsHook!.Original(shop);
            return;
        }

        // The items can be re-sorted during the call, so they're restored by item rather than by slot.
        Span<bool> hidden = stackalloc bool[GrandCompanyShop.ItemCount];
        try {
            for (var i = 0; i < GrandCompanyShop.ItemCount; i++) {
                var itemId = shop->GetItem(i)->ItemId;
                hidden[i] = itemId != 0 && !filter.Shows(itemId);
            }
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            sendGrandCompanyItemsHook!.Original(shop);
            return;
        }

        var hiddenStackSizes = new Dictionary<uint, uint>();
        for (var i = 0; i < GrandCompanyShop.ItemCount; i++) {
            if (!hidden[i]) continue;

            var shopItem = shop->GetItem(i);
            hiddenStackSizes[shopItem->ItemId] = shopItem->StackSize;
            shopItem->StackSize = 0;
        }

        try {
            sendGrandCompanyItemsHook!.Original(shop);
        }
        finally {
            for (var i = 0; i < GrandCompanyShop.ItemCount; i++) {
                var shopItem = shop->GetItem(i);
                if (shopItem->ItemId == 0 || !hiddenStackSizes.TryGetValue(shopItem->ItemId, out var stackSize)) continue;

                shopItem->StackSize = stackSize;
                shopItem->ListRow = GrandCompanyShopItem.NotListed;
            }
        }
    }

    private static bool RefreshExchangeList(ShopLayout layout) {
        if (!TryGetAddonByName<AtkUnitBase>(layout.AddonName, out var addon) || !addon->IsReady) return true;

        var agent = (AgentShopListState*)AgentModule.Instance()->GetAgentByInternalId(AgentId.Shop);
        if (agent == null || agent->Agent.AddonId != addon->Id) return true;

        agent->RebuildItemList = true;
        return true;
    }

    // Only items whose tab byte matches the selected tab get listed. Matches are moved onto the selected tab
    // so a search covers every tab; each row still carries its item's real index, so purchases are unaffected.
    // Hiding owned items alone keeps the tabs as they are; the window's refresh leaves those out.
    private void BuildExchangeItemValuesDetour(AgentShop* agent, AtkValue* values) {
        var filter = CreateFilter(currencyExchangeSearch);
        var tabs = (AgentShopListState*)agent;
        if (filter?.Search is null || agent->ItemReceive == null || tabs->TabCount <= 1
            || tabs->SelectedTab >= Math.Min((int)tabs->TabCount, AgentShopListState.MaxTabs) || !IsShownBy(agent, CurrencyExchangeLayout)) {
            buildExchangeItemValuesHook!.Original(agent, values);
            return;
        }

        var itemCount = Math.Clamp(agent->ItemReceiveCount, 0, MaxExchangeItemsReceived);
        Span<bool> matches = stackalloc bool[itemCount];
        try {
            for (var i = 0; i < itemCount; i++)
                matches[i] = filter.Shows(agent->ItemReceive[i].ItemId, ReadName(agent->ItemReceive[i].ItemName));
        }
        catch (Exception ex) {
            LogSearchFailure(ex);
            buildExchangeItemValuesHook!.Original(agent, values);
            return;
        }

        var selectedTabId = tabs->TabIds[tabs->SelectedTab];
        var otherTabId = (byte)~selectedTabId;
        Span<byte> savedTabIds = stackalloc byte[itemCount];
        for (var i = 0; i < itemCount; i++) {
            var item = (ExchangeItemTab*)(agent->ItemReceive + i);
            savedTabIds[i] = item->TabId;
            item->TabId = matches[i] ? selectedTabId : otherTabId;
        }

        try {
            buildExchangeItemValuesHook!.Original(agent, values);
        }
        finally {
            for (var i = 0; i < itemCount; i++)
                ((ExchangeItemTab*)(agent->ItemReceive + i))->TabId = savedTabIds[i];
        }
    }

    // Searching must never throw inside a hook, so on failure the game's list is built unfiltered.
    private void LogSearchFailure(Exception ex) => Svc.Log.Error(ex, $"[{Name}] Searching failed; showing the list unfiltered.");

    private static string ReadName(in Utf8String name)
        => name.StringPtr.Value == null ? string.Empty : MemoryHelper.ReadSeStringNullTerminated((nint)name.StringPtr.Value).TextValue;

    private static bool IsShownBy(AgentShop* agent, ShopLayout layout)
        => TryGetAddonByName<AtkUnitBase>(layout.AddonName, out var addon) && agent->AgentInterface.AddonId == addon->Id;

    // The window maps its rows back to the full item list itself, and purchases send the item's own index,
    // so hiding rows here can't make it buy the wrong item.
    private void FilterExchangeList(AddonEvent type, AddonArgs args) {
        var layout = args.AddonName == ItemExchangeLayout.AddonName ? ItemExchangeLayout : CurrencyExchangeLayout;
        var filter = CreateFilter(layout == ItemExchangeLayout ? itemExchangeSearch : currencyExchangeSearch);
        if (filter is null || args is not AddonRefreshArgs refresh) return;

        var values = new Span<AtkValue>((void*)refresh.AtkValues, (int)refresh.AtkValueCount);
        if (values.Length <= FirstItemFlagsIndex || (ReadUInt(values[RefreshContentsIndex]) & RefreshIncludesItemList) == 0) return;

        // The window is only sent names, so items (and so their categories) are found by name in the shop's list.
        var itemIdsByName = new Dictionary<string, uint>();
        var agent = (AgentShop*)AgentModule.Instance()->GetAgentByInternalId(AgentId.Shop);
        var hasShopData = agent != null && agent->ItemReceive != null && IsShownBy(agent, layout);
        if (hasShopData)
            for (var i = 0; i < Math.Min(agent->ItemReceiveCount, MaxExchangeItemsReceived); i++)
                itemIdsByName.TryAdd(ReadName(agent->ItemReceive[i].ItemName), agent->ItemReceive[i].ItemId);

        var itemCount = Math.Min((int)ReadUInt(values[ItemCountIndex]), MaxExchangeItems);
        for (var i = 0; i < itemCount && FirstItemFlagsIndex + i < values.Length; i++) {
            ref var nameValue = ref values[FirstItemNameIndex + i];
            var name = nameValue.Type is AtkValueType.String or AtkValueType.ManagedString && nameValue.String.Value != null
                ? MemoryHelper.ReadSeStringNullTerminated((nint)nameValue.String.Value).TextValue
                : string.Empty;
            var isTooExpensive = filter.AffordableOnly && hasShopData && !IsAffordable(agent, ReadUInt(values[FirstListingIndexIndex + i]));
            if (!isTooExpensive && filter.Shows(itemIdsByName.GetValueOrDefault(name), name)) continue;

            ref var flags = ref values[FirstItemFlagsIndex + i];
            var hiddenFlags = ReadUInt(flags) | HiddenItemFlag;
            flags.Type = AtkValueType.UInt;
            flags.UInt = hiddenFlags;
        }
    }

    // AgentShop.Update keeps the owned counts current and resends the list when they change.
    private static bool IsAffordable(AgentShop* agent, uint listingIndex) {
        var costs = agent->ItemCostSpan;
        var firstCost = (int)listingIndex * CostsPerListing;
        for (var i = firstCost; i < firstCost + CostsPerListing && i < costs.Length; i++)
            if (costs[i].ItemId != 0 && costs[i].OwnedItemCount < costs[i].ItemCount) return false;
        return true;
    }

    private static uint ReadUInt(AtkValue value) => value.Type switch {
        AtkValueType.UInt => value.UInt,
        AtkValueType.Int => (uint)value.Int,
        _ => 0,
    };

    private static GrandCompanyShop* GetOpenGrandCompanyShop() {
        var agent = (AgentGrandCompanyShop*)AgentModule.Instance()->GetAgentByInternalId(AgentId.GrandCompanyExchange);
        return agent == null || agent->ShopProxy == null ? null : agent->ShopProxy->Shop;
    }

    /// <summary>Shows how many items match the search on each rank and category tab of the Grand Company exchange.</summary>
    private sealed class GrandCompanyTabBadges : IDisposable {
        private const string AddonName = "GrandCompanyExchange";
        private const uint FirstRankTabNodeId = 37;
        private const int RankTabCount = 3;
        // Category tab node and its slot in AddonGrandCompanyExchangeTabs.SubCategories.
        private static readonly (uint NodeId, int SubCategorySlot)[] CategoryTabs = [(46, 0), (44, 1), (45, 2), (47, 3)];
        private static readonly BadgeStyle RankBadgeStyle = new(FontSize: 20, AlignmentType.TopRight, Inset: new Vector2(8, 5));
        // The inset keeps the number clear of the tab's slanted ends.
        private static readonly BadgeStyle CategoryBadgeStyle = new(FontSize: 16, AlignmentType.Right, Inset: new Vector2(16, 0));
        private static readonly Vector4 MatchesColour = new(1f, 0.82f, 0.25f, 1f);
        private static readonly Vector4 NoMatchesColour = new(0.6f, 0.6f, 0.6f, 1f);
        private static readonly Vector4 OutlineColour = new(0.16f, 0.09f, 0f, 1f);
        private const float NoMatchesAlpha = 0.5f;

        private sealed record BadgeStyle(byte FontSize, AlignmentType AlignmentType, Vector2 Inset);

        private readonly Func<ShopFilter?> getFilter;
        private readonly AddonController controller;
        private readonly TextNode?[] rankBadges = new TextNode?[RankTabCount];
        private readonly TextNode?[] categoryBadges = new TextNode?[CategoryTabs.Length];

        private (ShopFilter? Filter, byte GrandCompany, byte Tier) countedFor;
        private readonly int[] rankMatches = new int[RankTabCount];
        private readonly Dictionary<byte, int> categoryMatches = [];

        public GrandCompanyTabBadges(Func<ShopFilter?> getFilter) {
            this.getFilter = getFilter;
            controller = new AddonController {
                AddonName = AddonName,
                OnSetup = Attach,
                OnUpdate = Update,
                OnFinalize = _ => Remove(),
            };
            controller.Enable();
        }

        public void Dispose() {
            controller.Dispose();
            Remove();
        }

        private void Attach(AtkUnitBase* addon) {
            Remove();
            for (var i = 0; i < rankBadges.Length; i++) rankBadges[i] = CreateBadge(addon, RankBadgeStyle);
            for (var i = 0; i < categoryBadges.Length; i++) categoryBadges[i] = CreateBadge(addon, CategoryBadgeStyle);
        }

        public void Recount() => countedFor = default;

        private static TextNode CreateBadge(AtkUnitBase* addon, BadgeStyle style) {
            var badge = new TextNode {
                AlignmentType = style.AlignmentType,
                FontSize = style.FontSize,
                TextFlags = TextFlags.Edge | TextFlags.Bold,
                TextOutlineColor = OutlineColour,
                IsVisible = false,
            };
            badge.AttachNode(addon->RootNode, NodePosition.AsLastChild);
            return badge;
        }

        private void Remove() {
            foreach (var badge in rankBadges) badge?.Dispose();
            foreach (var badge in categoryBadges) badge?.Dispose();
            Array.Clear(rankBadges);
            Array.Clear(categoryBadges);
            countedFor = default;
        }

        private void Update(AtkUnitBase* addon) {
            if (rankBadges[0] is null) Attach(addon);

            var filter = getFilter();
            var shop = GetOpenGrandCompanyShop();
            if (filter is null || shop == null) {
                foreach (var badge in rankBadges) if (badge is not null) badge.IsVisible = false;
                foreach (var badge in categoryBadges) if (badge is not null) badge.IsVisible = false;
                return;
            }

            CountMatches(filter, shop->GrandCompanyId, shop->ZeroBasedTier);

            for (var i = 0; i < RankTabCount; i++)
                ShowBadge(addon, rankBadges[i], RankBadgeStyle, FirstRankTabNodeId + (uint)i, rankMatches[i]);

            var tabs = (AddonGrandCompanyExchangeTabs*)addon;
            for (var i = 0; i < CategoryTabs.Length; i++) {
                var subCategory = (byte)tabs->SubCategories[CategoryTabs[i].SubCategorySlot];
                ShowBadge(addon, categoryBadges[i], CategoryBadgeStyle, CategoryTabs[i].NodeId, categoryMatches.GetValueOrDefault(subCategory));
            }
        }

        // Rank tabs count every category; category tabs count the selected rank, so they match what clicking would list.
        private void CountMatches(ShopFilter filter, byte grandCompany, byte tier) {
            if (countedFor == (filter, grandCompany, tier)) return;
            countedFor = (filter, grandCompany, tier);
            Array.Clear(rankMatches);
            categoryMatches.Clear();

            var shopItems = Svc.Data.GetSubrowExcelSheet<GCScripShopItem>();
            foreach (var category in Svc.Data.GetExcelSheet<GCScripShopCategory>()) {
                if (category.GrandCompany.RowId != grandCompany || category.Tier is < 1 or > RankTabCount) continue;
                if (!shopItems.TryGetRow(category.RowId, out var items)) continue;

                var matches = 0;
                foreach (var shopItem in items)
                    if (shopItem.Item.RowId != 0 && filter.Shows(shopItem.Item.RowId)) matches++;

                rankMatches[category.Tier - 1] += matches;
                if (category.Tier - 1 == tier)
                    categoryMatches[(byte)category.SubCategory] = categoryMatches.GetValueOrDefault((byte)category.SubCategory) + matches;
            }
        }

        private static void ShowBadge(AtkUnitBase* addon, TextNode? badge, BadgeStyle style, uint tabNodeId, int matches) {
            var tab = addon->GetNodeById(tabNodeId);
            if (badge is null) return;
            if (tab == null || !tab->IsVisible()) {
                badge.IsVisible = false;
                return;
            }

            badge.String = matches.ToString();
            badge.TextColor = matches == 0 ? NoMatchesColour : MatchesColour;
            badge.Alpha = matches == 0 ? NoMatchesAlpha : 1f;
            badge.Size = new Vector2(tab->Width, tab->Height) - style.Inset * 2;
            badge.Position = PositionInWindow(addon, tab) + style.Inset;
            badge.IsVisible = true;
        }

        private static Vector2 PositionInWindow(AtkUnitBase* addon, AtkResNode* node) {
            var position = Vector2.Zero;
            for (; node != null && node != addon->RootNode; node = node->ParentNode)
                position += new Vector2(node->X, node->Y);
            return position;
        }
    }

    private sealed record ShopLayout(string AddonName, uint RowAnchorNodeId, uint ListNodeId, uint WindowNodeId, uint HeaderTextNodeId, uint[] NodesBelowSearchRow);

    /// <summary>A search box in its own row under the top part of a shop window. The window is made taller to fit it.</summary>
    private sealed class SearchRow : IDisposable {
        private const float RowPadding = 4f;
        private const int RowHeight = (int)(RowPadding + SearchBarNodes.BoxHeight + RowPadding);
        private static readonly uint[] WindowFrameStretchedNodeIds = [8, 9, 10, 12];

        private readonly ShopLayout layout;
        private readonly bool hideWhenListHidden;
        private readonly HideOwnedSetting hideOwned;
        private readonly Func<bool> refreshList;
        private readonly Func<SearchBarNodes.Checkbox[]>? extraCheckboxes;
        private readonly Func<string>? helpText;
        private readonly AddonController controller;

        private SearchBarNodes? searchBar;
        private bool searchBarHasCheckbox;
        private bool countedRetainers;
        private nint enlargedAddon;
        private bool refreshPending;
        private bool refocusAfterRefresh;

        public string Text { get; private set; } = string.Empty;

        /// <param name="extraCheckboxes">Builds any more checkboxes for the row, placed left of "Hide owned".</param>
        /// <param name="helpText">Builds the text shown on hovering the "(?)" after the search label; no "(?)" without it.</param>
        public SearchRow(ShopLayout layout, bool hideWhenListHidden, HideOwnedSetting hideOwned, Func<bool> refreshList,
            Func<SearchBarNodes.Checkbox[]>? extraCheckboxes = null, Func<string>? helpText = null) {
            this.layout = layout;
            this.hideWhenListHidden = hideWhenListHidden;
            this.hideOwned = hideOwned;
            this.refreshList = refreshList;
            this.extraCheckboxes = extraCheckboxes;
            this.helpText = helpText;

            controller = new AddonController {
                AddonName = layout.AddonName,
                OnSetup = Attach,
                OnUpdate = Update,
                OnRefresh = RefocusAfterRefresh,
                OnFinalize = Remove,
            };
            controller.Enable();
        }

        public void Dispose() {
            controller.Dispose();
            Remove(TryGetAddonByName<AtkUnitBase>(layout.AddonName, out var addon) ? addon : null);
        }

        private void Attach(AtkUnitBase* addon) {
            Remove(addon);

            var rowAnchor = addon->GetNodeById(layout.RowAnchorNodeId);
            var list = addon->GetNodeById(layout.ListNodeId);
            if (rowAnchor == null || list == null) return;

            Resize(addon, RowHeight);
            enlargedAddon = (nint)addon;

            CreateSearchBar(addon);
        }

        private void CreateSearchBar(AtkUnitBase* addon) {
            var rowAnchor = addon->GetNodeById(layout.RowAnchorNodeId);
            var list = addon->GetNodeById(layout.ListNodeId);
            if (rowAnchor == null || list == null) return;

            searchBarHasCheckbox = hideOwned.IsCheckboxShown();
            countedRetainers = hideOwned.CountsRetainers();
            var rowY = rowAnchor->Y + rowAnchor->Height + RowPadding;
            // The label takes the colours of the window's column headers.
            searchBar = new SearchBarNodes(addon, new Vector2(list->X, rowY), list->Width, addon->GetTextNodeById(layout.HeaderTextNodeId), ApplySearch,
                searchBarHasCheckbox ? new SearchBarNodes.Checkbox(Strings.ShopSearch_HideOwned, hideOwned.Get(), ApplyHideOwned) : null,
                extraCheckboxes?.Invoke(), helpText?.Invoke());
            if (!string.IsNullOrEmpty(Text)) searchBar.Text = Text;
        }

        private void Update(AtkUnitBase* addon) {
            if (searchBar is null) {
                Attach(addon);
                return;
            }

            // The setting can change while the window is open; the typed text carries over to the new row.
            if (searchBarHasCheckbox != hideOwned.IsCheckboxShown()) {
                searchBar.Dispose();
                CreateSearchBar(addon);
                if (searchBar is null) return;
                if (hideOwned.Get()) refreshPending = true;
            }

            // The settings page saves that option without telling the feature.
            if (countedRetainers != hideOwned.CountsRetainers()) {
                countedRetainers = hideOwned.CountsRetainers();
                if (hideOwned.Get()) refreshPending = true;
            }

            if (hideWhenListHidden) {
                var list = addon->GetNodeById(layout.ListNodeId);
                searchBar.IsVisible = list != null && list->IsVisible();
            }

            if (refreshPending) refreshPending = !refreshList();
        }

        private void Remove(AtkUnitBase* addon) {
            searchBar?.Dispose();
            searchBar = null;
            Text = string.Empty;
            refreshPending = false;
            refocusAfterRefresh = false;

            if (addon != null && (nint)addon == enlargedAddon)
                Resize(addon, -RowHeight);
            enlargedAddon = 0;
        }

        private void ApplySearch(string text) {
            text = text.Trim();
            if (text == Text) return;

            Text = text;
            refocusAfterRefresh = true;
            refreshPending = !refreshList();
        }

        private void ApplyHideOwned(bool hide) {
            hideOwned.Set(hide);
            RequestRefresh();
        }

        public void RequestRefresh() => refreshPending = !refreshList();

        // Rebuilding the list moves the window's focus onto it, which would end typing after one key.
        private void RefocusAfterRefresh(AtkUnitBase* addon) {
            if (!refocusAfterRefresh || searchBar is null) return;

            refocusAfterRefresh = false;
            searchBar.Focus(addon);
        }

        // Opens up a row under the anchor node by moving the list area down and making the window taller.
        private void Resize(AtkUnitBase* addon, int delta) {
            foreach (var id in layout.NodesBelowSearchRow) {
                var node = addon->GetNodeById(id);
                if (node != null) node->SetYFloat(node->Y + delta);
            }

            Heighten(addon->RootNode, delta);

            var windowNode = addon->GetComponentNodeById(layout.WindowNodeId);
            if (windowNode == null) return;

            Heighten(&windowNode->AtkResNode, delta);
            if (windowNode->Component == null) return;

            foreach (var id in WindowFrameStretchedNodeIds)
                Heighten(windowNode->Component->UldManager.SearchNodeById(id), delta);
        }

        private static void Heighten(AtkResNode* node, int delta) {
            if (node != null) node->SetHeight((ushort)(node->Height + delta));
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct ShopItemListing {
        // OpenOrRefreshAddon only lists items with 0 (once unlocked) or 1 here.
        public const byte NeverListed = 2;

        [FieldOffset(0x94)] public byte ListingMode;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct AgentGrandCompanyShop {
        // Null while no shop is open.
        [FieldOffset(0x60)] public GrandCompanyShopProxy* ShopProxy;
        [FieldOffset(0x70)] public uint ConfirmDialogAddonId;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct GrandCompanyShopProxy {
        [FieldOffset(0x10)] public GrandCompanyShop* Shop;
    }

    // GCShopEventHandler.
    [StructLayout(LayoutKind.Explicit)]
    private struct GrandCompanyShop {
        public const int ItemCount = 50;

        [FieldOffset(0x1C8)] private GrandCompanyShopItem firstItem;
        [FieldOffset(0x3D28)] public byte GrandCompanyId;
        [FieldOffset(0x3D2A)] public byte ZeroBasedTier;

        public GrandCompanyShopItem* GetItem(int index)
            => (GrandCompanyShopItem*)Unsafe.AsPointer(ref firstItem) + index;
    }

    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct AddonGrandCompanyExchangeTabs {
        // GCScripShopCategory.SubCategory shown by each category tab.
        [FieldOffset(0x3FC)] public fixed uint SubCategories[5];
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x130)]
    private struct GrandCompanyShopItem {
        public const int NotListed = -1;

        [FieldOffset(0x04)] public uint ItemId;
        // Purchases look the item up by this.
        [FieldOffset(0x14)] public int ListRow;
        // Items with 0 aren't listed.
        [FieldOffset(0xFC)] public uint StackSize;
    }

    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct AgentShopListState {
        [FieldOffset(0x00)] public AgentInterface Agent;

        [FieldOffset(0x10D)] public byte TabCount;
        [FieldOffset(0x10E)] public byte SelectedTab;
        public const int MaxTabs = 9;

        [FieldOffset(0x10F)] public fixed byte TabIds[MaxTabs];

        // AgentShop.Update rebuilds the item list and resends it to the window when set.
        [FieldOffset(0x118)] public bool RebuildItemList;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct ExchangeItemTab {
        [FieldOffset(0x232)] public byte TabId;
    }
}
