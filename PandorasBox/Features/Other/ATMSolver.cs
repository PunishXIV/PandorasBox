using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Other.OtherStrings;

namespace PandorasBox.Features.Other;

internal class ATMSolver : Feature {
    public override string Name => Strings.ATMSolver_Name;
    public override string Description => Strings.ATMSolver_Description;

    public override FeatureType FeatureType => FeatureType.Other;
    private static readonly string[] KeepAddonNames = ["_QTEKeep", "_QTEKeepTime"];
    private long NextPressAt { get; set; } = Environment.TickCount64;
    private readonly Random random = new();
    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private unsafe void RunFeature(IFramework framework) {
        var secondQte = (AtkUnitBase*)Svc.GameGui.GetAddonByName("QTE", 2).Address; //This is currently only used in certain events like the FF16 crossover, do not remove.
        var isQteVisible = TryGetAddonByName<AtkUnitBase>("QTE", out var qte) && qte->IsVisible || secondQte != null && secondQte->IsVisible;
        if (isQteVisible && Environment.TickCount64 >= NextPressAt) {
            PressMashButton();
            PressKeepButton();
            NextPressAt = Environment.TickCount64 + random.Next(75, 100);
        }
    }

    // Same steps as the game's own mash press handler.
    private static unsafe void PressMashButton() {
        if (!TryGetAddonByName<AddonQTEMash>("_QTEMash", out var mash) || (QteState)mash->State != QteState.AcceptingInput)
            return;

        mash->FillProgress++;
        var gaugeValue = mash->ProgressBar->MaxValue * mash->FillProgress / mash->FillMax;
        mash->ProgressBar->SetGaugeValue(gaugeValue, 0, false);
        if (mash->FillProgress >= mash->FillMax)
            mash->Complete();
    }

    private static unsafe void PressKeepButton() {
        foreach (var name in KeepAddonNames) {
            if (TryGetAddonByName<QteKeep>(name, out var keep) && keep->State == QteState.AcceptingInput)
                keep->PressButton();
        }
    }

    public override unsafe void DrawDebug() {
        DebugTools.Addon("QTE");
        DebugTools.Addon("QTE", 2);
        var mash = (AddonQTEMash*)DebugTools.Addon("_QTEMash");
        if (mash != null) {
            DebugTools.Value("Mash state", (QteState)mash->State);
            DebugTools.Value("Mash fill", $"{mash->FillProgress}/{mash->FillMax}");
            if (mash->ProgressBar != null)
                DebugTools.Value("Mash gauge", $"{mash->ProgressBar->Values[0].ValueInt}/{mash->ProgressBar->MaxValue}");
        }
        foreach (var name in KeepAddonNames) {
            var keep = (AddonQTEKeep*)DebugTools.Addon(name);
            if (keep != null) {
                DebugTools.Value($"{name} state", (QteState)keep->State);
                DebugTools.Value($"{name} progress", keep->Progress);
            }
        }
        DebugTools.Value("Next press in", $"{Math.Max(0, NextPressAt - Environment.TickCount64)}ms");
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}

public enum QteState : uint {
    Inactive = 0,
    AcceptingInput = 1,
    Ending = 2,
    AwaitingResult = 3, // Keep only
}

[StructLayout(LayoutKind.Explicit)]
public unsafe struct QteKeep {
    [FieldOffset(0x00)] public KeepVirtualTable* VirtualTable;
    [FieldOffset(0x238)] public QteState State;

    public void PressButton() => VirtualTable->PressButton((QteKeep*)Unsafe.AsPointer(ref this));
}

[StructLayout(LayoutKind.Explicit)]
public struct KeepVirtualTable {
    [FieldOffset(0x288)] public delegate* unmanaged<QteKeep*, void> PressButton; // vf81
}
