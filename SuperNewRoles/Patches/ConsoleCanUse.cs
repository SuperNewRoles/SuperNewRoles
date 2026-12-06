using HarmonyLib;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(Console), nameof(Console.CanUse))]
public static class ConsoleCanUsePatch
{
    public static bool Prefix(ref float __result, Console __instance, [HarmonyArgument(0)] NetworkedPlayerInfo pc, [HarmonyArgument(1)] out bool canUse, [HarmonyArgument(2)] out bool couldUse)
    {
        canUse = couldUse = false;
        __result = 0f;
        if (AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay) return true;
        if (pc?.Object == null) return true;
        ExPlayerControl exPlayer = (ExPlayerControl)pc;
        if (exPlayer == null) return true;

        bool isTaskTriggerRole = exPlayer.IsTaskTriggerRole();
        bool blockTask = GameSettingOptions.CannotTaskTrigger && !isTaskTriggerRole;
        bool bypassRole = isTaskTriggerRole && !__instance.AllowImpostor &&
            !pc.Role.CanUse(__instance.TryCast<IUsable>());
        if (!blockTask && !bypassRole) return true;

        // FindTask also resolves ValidTasks entries for multi-step tasks.
        var task = __instance.FindTask(pc.Object);
        if (task == null || ModHelpers.IsSabotage(task.TaskType)) return true;

        __result = blockTask
            ? float.MaxValue
            : GetTaskConsoleUseDistance(__instance, pc, out canUse, out couldUse);
        return false;
    }

    private static float GetTaskConsoleUseDistance(Console console, NetworkedPlayerInfo playerInfo, out bool canUse, out bool couldUse)
    {
        canUse = couldUse = false;
        var player = playerInfo.Object;
        if (!player.CanMove || (playerInfo.IsDead &&
            (console.GhostsIgnored || !GameManager.Instance.LogicOptions.GetGhostsDoTasks())))
            return float.MaxValue;

        Vector2 truePosition = player.GetTruePosition();
        Vector3 consolePosition = console.transform.position;

        couldUse = (!console.onlySameRoom || console.InRoom(truePosition))
            && (!console.onlyFromBelow || truePosition.y < consolePosition.y);

        if (!couldUse) return float.MaxValue;

        float distance = Vector2.Distance(truePosition, consolePosition);
        canUse = distance <= console.UsableDistance;
        if (canUse && console.checkWalls)
            canUse = !PhysicsHelpers.AnythingBetween(truePosition, consolePosition, Constants.ShadowMask, false);

        return distance;
    }
}
