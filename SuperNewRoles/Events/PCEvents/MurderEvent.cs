using System;
using System.Collections.Generic;
using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Mode;
using UnityEngine;

namespace SuperNewRoles.Events.PCEvents;

public class MurderEventData : IEventData
{
    public ExPlayerControl killer { get; }
    public ExPlayerControl target { get; }
    public MurderResultFlags resultFlags { get; }

    public MurderEventData(ExPlayerControl killer, ExPlayerControl target, MurderResultFlags resultFlags)
    {
        this.killer = killer;
        this.target = target;
        this.resultFlags = resultFlags;
    }
}
public class TryKillEventData : IEventData
{
    public ExPlayerControl Killer { get; }
    public CustomDeathType DeathType { get; }
    public ExPlayerControl RefTarget { get; set; }
    public bool RefSuccess { get; set; }

    public TryKillEventData(ExPlayerControl killer, ExPlayerControl target, bool success, CustomDeathType deathType)
    {
        this.Killer = killer;
        DeathType = deathType;
        this.RefTarget = target;
        this.RefSuccess = success;
    }
}

public class MurderEvent : EventTargetBase<MurderEvent, MurderEventData>
{
    public static void Invoke(ExPlayerControl killer, ExPlayerControl target, MurderResultFlags resultFlags)
    {
        var data = new MurderEventData(killer, target, resultFlags);
        Instance.Awake(data);
    }
}

public class TryKillEvent : EventTargetBase<TryKillEvent, TryKillEventData>
{
    public static TryKillEventData Invoke(ExPlayerControl killer, ref ExPlayerControl target, CustomDeathType deathType)
    {
        var data = new TryKillEventData(killer, target, true, deathType);
        Instance.Awake(data);
        if (data.RefSuccess)
            FinalizeTryKillEvent.Instance.Awake(data);
        target = data.RefTarget;
        return data;
    }
}

// 通常のキル試行リスナーが対象変更・取り消しを終えた後に通知する。
public class FinalizeTryKillEvent : EventTargetBase<FinalizeTryKillEvent, TryKillEventData> { }

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.RpcMurderPlayer))]
public static class TryKillPatch
{
    public static bool Prefix(PlayerControl __instance, PlayerControl target, bool didSucceed)
    {
        // todo battleroyal
        if (ModeManager.IsMode(ModeId.BattleRoyal))
        {
            return true;
        }
        if (!didSucceed)
            return true;
        CustomDeathExtensions.RpcCustomDeath(source: __instance, target: target, deathType: CustomDeathType.Kill);
        return false;
    }
}
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.MurderPlayer))]
public static class MurderPatch
{
    public static void Postfix(PlayerControl __instance, PlayerControl target, MurderResultFlags resultFlags)
    {
        MurderEvent.Invoke(__instance, target, resultFlags);

        // ModeManagerに通知
        if (resultFlags.HasFlag(MurderResultFlags.Succeeded))
        {
            ModeManager.OnPlayerDeath(target, __instance);
        }
    }
}
