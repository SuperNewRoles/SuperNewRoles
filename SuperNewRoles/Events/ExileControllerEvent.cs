using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Crewmate;
using SuperNewRoles.Roles.Neutral;
using SuperNewRoles.Modules.Events.Bases;

namespace SuperNewRoles.Events;

public class ExileControllerEventData : IEventData
{
    public ExileController instance { get; }
    public ExileControllerEventData(ExileController instance)
    {
        this.instance = instance;
    }
}
public class ExileControllerEvent : EventTargetBase<ExileControllerEvent, ExileControllerEventData>
{
    public static void Invoke(ExileController instance)
    {
        Instance.Awake(new ExileControllerEventData(instance));
    }
}

[HarmonyPatch(typeof(ExileController), nameof(ExileController.Begin))]
public static class ExileControllerBeginPatch
{
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(ExileController __instance)
    {
        SafecrackerAbility.ApplyGuardedExileText(__instance);
        ApplyJesterWinText(__instance);
        ExileControllerEvent.Invoke(__instance);
    }

    private static void ApplyJesterWinText(ExileController controller)
    {
        if (controller.initData == null || BalancerAbility.IsAdditionalExileController(controller) ||
            (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd)) return;

        ExPlayerControl exiled = controller.initData.networkedPlayer;
        var additional = BalancerAbility.AdditionalExileCandidate;
        // 天秤の同時追放では特殊インポスター勝利が単独勝利より優先される。
        if (WinsAsMadJester(exiled) || WinsAsMadJester(additional))
            controller.completeString = ModTranslation.GetString("MadJesterExileWinText");
        else if (WinsAsTeruteru(exiled) || WinsAsTeruteru(additional))
            controller.completeString = ModTranslation.GetString("TeruteruExileWinText");
    }

    private static bool WinsAsMadJester(ExPlayerControl player) =>
        player?.IsAlive() == true && player.GetAbility<MadJesterAbility>()?.MeetsExileTaskRequirement == true;

    private static bool WinsAsTeruteru(ExPlayerControl player) =>
        player?.IsAlive() == true && player.GetAbility<TeruteruAbility>()?.MeetsExileTaskRequirement == true &&
        EndGamer.CanWinWithRole(player);
}
