using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace PandorasBox.UI;

/// <summary>
/// The game's Repair All progress window (RepairAuto), reused to show the progress of one of our own tasks.
/// </summary>
internal sealed unsafe class GameProgressWindow : IDisposable {
    private const string AddonName = "RepairAuto";
    // The line in the middle of the window, which Repair All uses for the category being repaired.
    private const uint MessageTextNodeId = 6;
    private const uint ButtonNodeId = 13;
    private const int ValueCount = 5;
    private const uint OpenEventKind = 4;
    private const int OpenDepthLayer = 4;

    private readonly string title;
    private readonly string cancelLabel;
    private readonly Action onCancel;

    private ushort addonId;
    private bool finished;
    private int done;
    private int total;
    private string message = string.Empty;

    /// <param name="title">The window title.</param>
    /// <param name="cancelLabel">The button text while the task is running.</param>
    /// <param name="onCancel">Called when the button is clicked while the task is running.</param>
    public GameProgressWindow(string title, string cancelLabel, Action onCancel) {
        this.title = title;
        this.cancelLabel = cancelLabel;
        this.onCancel = onCancel;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, AddonName, OnSetup);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, AddonName, OnReceiveEvent);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostUpdate, AddonName, OnUpdate);
    }

    /// <summary>Whether the window is up, or still loading after being opened.</summary>
    public bool IsShown {
        get {
            var addon = FindAddon();
            return addon != null && (addon->IsVisible || !addon->IsReady);
        }
    }

    /// <summary>Shows the task as running, opening the window if needed. The counter reads done + 1 out of total.</summary>
    public void ShowProgress(int done, int total, string message) {
        finished = false;
        this.done = done;
        this.total = total;
        this.message = message;
        if (FindAddon() == null)
            Open();
        else
            Refresh();
    }

    /// <summary>Shows the task as over, with a Close button. The counter reads done out of done.</summary>
    public void ShowFinished(int done, string message) {
        if (FindAddon() == null) return;

        finished = true;
        this.done = done;
        total = done;
        this.message = message;
        Refresh();
    }

    public void Close() {
        var addon = FindAddon();
        if (addon != null) addon->Close(false);
        addonId = 0;
    }

    public void Dispose() {
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, AddonName, OnSetup);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, AddonName, OnReceiveEvent);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostUpdate, AddonName, OnUpdate);
        Close();
    }

    // The window also belongs to the game's own Repair All, so only the copy we opened is ours.
    private AtkUnitBase* FindAddon() {
        if (addonId == 0) return null;

        var addon = RaptureAtkUnitManager.Instance()->GetAddonById(addonId);
        if (addon == null || addon->NameString != AddonName) {
            addonId = 0;
            return null;
        }

        return addon;
    }

    private bool IsOurs(AddonArgs args) => addonId != 0 && args.Addon.Address == (nint)FindAddon();

    private void Open() {
        var addonNameId = FindAddonNameId();
        if (addonNameId < 0) {
            Svc.Log.Warning($"[{nameof(GameProgressWindow)}] the game has no {AddonName} window");
            return;
        }

        var values = stackalloc AtkValue[ValueCount];
        FillValues(values);
        // No event interface: its button is handled in OnReceiveEvent, so nothing reaches the game's repair code.
        addonId = RaptureAtkModule.Instance()->OpenAddon((uint)addonNameId, ValueCount, values, null, OpenEventKind, 0, OpenDepthLayer);
        // Setup may already have run inside OpenAddon, before we knew the id.
        Refresh();
    }

    private static int FindAddonNameId() {
        var names = RaptureAtkModule.Instance()->AddonNames.AsSpan();
        for (var i = 0; i < names.Length; i++) {
            if (names[i].ToString() == AddonName) return i;
        }

        return -1;
    }

    private void Refresh() {
        var addon = FindAddon();
        if (addon == null || !addon->IsReady) return;

        var values = stackalloc AtkValue[ValueCount];
        FillValues(values);
        addon->OnRefresh(ValueCount, values);
        ApplyText(addon);
    }

    // RepairAuto's values: finished, items done, total, repair category, and a flag for its other status text.
    private void FillValues(AtkValue* values) {
        values[0].SetUInt(finished ? 1u : 0u);
        values[1].SetUInt((uint)done);
        values[2].SetUInt((uint)total);
        values[3].SetUInt(0);
        values[4].SetBool(false);
    }

    // The game puts its repair wording back whenever it refreshes the window, so this runs every frame and only
    // writes when something differs.
    private void ApplyText(AtkUnitBase* addon) {
        SetTextIfDifferent(addon->GetTextNodeById(MessageTextNodeId), message);

        // Once finished the game's own label, Close, is right as it is.
        var button = addon->GetComponentButtonById(ButtonNodeId);
        if (!finished && button != null)
            SetTextIfDifferent(button->ButtonTextNode, cancelLabel);

        // The game enables Close only once, in its finished refresh, and it can end up greyed out anyway, leaving the
        // window stuck open.
        if (finished && button != null && !button->IsEnabled)
            button->AtkComponentBase.SetEnabledState(true);

        if (addon->WindowNode == null || addon->WindowNode->Component == null) return;

        var window = (AtkComponentWindow*)addon->WindowNode->Component;
        var titleText = (AtkTextNode*)window->UldManager.SearchNodeById((uint)window->NodeIds[0]);
        if (titleText == null || titleText->NodeText.ToString() != title)
            window->SetTitle(title, string.Empty);
    }

    private static void SetTextIfDifferent(AtkTextNode* node, string text) {
        if (node != null && node->NodeText.ToString() != text)
            node->SetText(text);
    }

    private void OnSetup(AddonEvent type, AddonArgs args) {
        if (!IsOurs(args)) return;
        Refresh();
    }

    private void OnUpdate(AddonEvent type, AddonArgs args) {
        if (!IsOurs(args)) return;
        ApplyText((AtkUnitBase*)args.Addon.Address);
    }

    private void OnReceiveEvent(AddonEvent type, AddonArgs args) {
        if (args is not AddonReceiveEventArgs eventArgs || !IsOurs(args)) return;
        if ((AtkEventType)eventArgs.AtkEventType != AtkEventType.ButtonClick) return;

        args.PreventOriginal();
        if (finished)
            Close();
        else
            onCancel();
    }
}
