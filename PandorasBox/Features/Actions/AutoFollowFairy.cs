using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Text;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

internal class AutoFollowFairy : Feature {
    public override string Name => Strings.AutoFollowFairy_Name;

    public override string Description => Strings.AutoFollowFairy_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override void Enable() {
        base.Enable();
        Svc.Condition.ConditionChange += Condition_ConditionChange;
    }

    public override void DrawDebug() {
        DebugTools.Check("Pet out", Svc.Buddies.PetBuddy != null, Svc.Buddies.PetBuddy?.GameObject?.Name.TextValue);
        DebugTools.Condition(ConditionFlag.InCombat, false);
        DebugTools.Action(FFXIVClientStructs.FFXIV.Client.Game.ActionType.PetAction, 2);
        if (DebugTools.Button("Simulate combat ending"))
            Condition_ConditionChange(ConditionFlag.InCombat, false);
    }

    public override void Disable() {
        base.Disable();
        Svc.Condition.ConditionChange -= Condition_ConditionChange;
    }

    private unsafe void Condition_ConditionChange(ConditionFlag flag, bool value) {
        if (flag == ConditionFlag.InCombat && !value) {
            var am = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
            if (GetActionStatus(FFXIVClientStructs.FFXIV.Client.Game.ActionType.PetAction, 2) != 0) return;
            UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.PetAction, 2);
        }
    }
}
