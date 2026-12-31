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

internal readonly record struct KillDecision(bool Blocked, ulong AbilityId,
    SchrodingersCatTeam CatTeam = default, bool NoKillActive = false);

public class TryKillEventData(ExPlayerControl killer, ExPlayerControl target, CustomDeathType deathType) : IEventData
{
    public ExPlayerControl Killer { get; } = killer;
    public CustomDeathType DeathType { get; } = deathType;
    public ExPlayerControl RefTarget { get; set; } = target;
    internal KillDecision Decision { get; private set; }
    public bool RefSuccess => !Decision.Blocked;

    internal void Guard(ulong abilityId, bool noKillActive = false)
    {
        if (RefSuccess) Decision = new(true, abilityId, NoKillActive: noKillActive);
    }

    internal void ObserveCat(ulong abilityId, SchrodingersCatTeam team)
    {
        if (RefSuccess) Decision = new(team != SchrodingersCatTeam.SchrodingersCat, abilityId, team);
    }
}

internal sealed class KillResultEventData(ExPlayerControl killer, ExPlayerControl target,
    CustomDeathType deathType, KillDecision decision) : IEventData
{
    public ExPlayerControl Killer { get; } = killer;
    public ExPlayerControl Target { get; } = target;
    public CustomDeathType DeathType { get; } = deathType;
    public KillDecision Decision { get; } = decision;
    public bool AppliesTo(ulong abilityId) => Decision != default && Decision.AbilityId == abilityId;
}

internal sealed class KillResultEvent : EventTargetBase<KillResultEvent, KillResultEventData>
{
    internal static void Invoke(ExPlayerControl killer, ExPlayerControl target, CustomDeathType deathType, KillDecision decision)
        => Instance.Awake(new KillResultEventData(killer, target, deathType, decision));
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
        var data = Evaluate(killer, target, deathType);
        target = data.RefTarget;
        KillResultEvent.Invoke(killer, target, deathType, data.Decision);
        return data;
    }

    internal static TryKillEventData Evaluate(ExPlayerControl killer, ExPlayerControl target, CustomDeathType deathType)
    {
        var data = new TryKillEventData(killer, target, deathType);
        Instance.Awake(data);
        if (data.RefSuccess)
            FinalizeTryKillEvent.Instance.Awake(data);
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
