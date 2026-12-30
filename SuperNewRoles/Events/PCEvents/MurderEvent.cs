using System;
using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Mode;
using SuperNewRoles.Roles.Ability;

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

// Detail は選ばれた能力だけが解釈する発動番号や陣営などの値。
internal readonly record struct KillDecision(bool Blocked, ulong AbilityId, int Detail);

public class TryKillEventData : IEventData
{
    public ExPlayerControl Killer { get; }
    public CustomDeathType DeathType { get; }
    public ExPlayerControl RefTarget { get; set; }
    public bool RefSuccess { get; set; }
    internal bool IsEvaluating { get; init; }
    internal KillDecision? SyncedDecision { get; init; }
    internal KillDecision Decision { get; private set; }

    internal bool TryGuard(AbilityBase ability, Func<bool> canGuard)
        => TryResolve(ability.AbilityId, () => canGuard() ? (true, 0) : null, out _);

    // 通常キルの送信前は判定のみ。送信元を含む全端末で選ばれた能力だけが効果を適用する。
    // 特殊死など同期結果のない呼び出しでは従来どおりその場で判定・適用する。
    internal bool TryResolve(ulong abilityId, Func<(bool Blocked, int Detail)?> evaluate, out int detail)
    {
        detail = 0;
        if (!RefSuccess) return false;
        if (SyncedDecision is { } synced)
        {
            if (synced == default || synced.AbilityId != abilityId) return false;
            Decision = synced;
        }
        else
        {
            if (evaluate() is not { } result) return false;
            Decision = new(result.Blocked, abilityId, result.Detail);
        }
        RefSuccess = !Decision.Blocked;
        detail = Decision.Detail;
        return !IsEvaluating;
    }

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
        Dispatch(data);
        target = data.RefTarget;
        return data;
    }

    internal static void Dispatch(TryKillEventData data)
    {
        Instance.Awake(data);
        if (data.RefSuccess)
            FinalizeTryKillEvent.Instance.Awake(data);
        // 受信前に能力が外れても送信側の生死判定を維持する。
        if (data.SyncedDecision is { } decision)
            data.RefSuccess = !decision.Blocked;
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
        // バニラの通常キルはホストの CheckMurder から来る。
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
