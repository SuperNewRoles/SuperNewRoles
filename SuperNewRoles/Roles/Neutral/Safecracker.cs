using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Roles.Neutral;

class Safecracker : RoleBase<Safecracker>
{
    public override RoleId Role { get; } = RoleId.Safecracker;
    public override Color32 RoleColor { get; } = new(248, 217, 88, byte.MaxValue);
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new SafecrackerAbility(
            killGuardTaskRate: SafecrackerKillGuardTask,
            maxKillGuardCount: SafecrackerMaxKillGuardCount,
            exiledGuardTaskRate: SafecrackerExiledGuardTask,
            maxExiledGuardCount: SafecrackerMaxExiledGuardCount,
            useVentTaskRate: SafecrackerUseVentTask,
            useSaboTaskRate: SafecrackerUseSaboTask,
            impostorLightTaskRate: SafecrackerIsImpostorLightTask,
            checkImpostorTaskRate: SafecrackerCheckImpostorTask,
            changeTaskPrefab: SafecrackerChangeTaskPrefab,
            taskSelectionExclusion: CreateTaskSelectionExclusion(),
            task: SafecrackerTask
        )
    ];

    internal static TaskSelectionExclusionConfig CreateTaskSelectionExclusion() => new(
        () => SafecrackerExcludeSpecificTasksFromSelection,
        (TaskTypes.ResetBreakers, () => SafecrackerExcludeResetBreakersTaskFromSelection),
        (TaskTypes.ClearAsteroids, () => SafecrackerExcludeClearAsteroidsTaskFromSelection),
        (TaskTypes.SortRecords, () => SafecrackerExcludeSortRecordsTaskFromSelection));

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Crewmate;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Neutral;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Neutral;
    public override TeamTag TeamTag { get; } = TeamTag.Neutral;
    public override RoleTag[] RoleTags { get; } = [RoleTag.SpecialWinner];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Neutral;

    [CustomOptionTaskRate(nameof(SafecrackerKillGuardTask), "SafecrackerKillGuardTaskSetting")]
    public static float SafecrackerKillGuardTask;

    [CustomOptionInt("SafecrackerMaxKillGuardCount", 1, 15, 1, 1, parentFieldName: nameof(SafecrackerKillGuardTask))]
    public static int SafecrackerMaxKillGuardCount;

    [CustomOptionTaskRate(nameof(SafecrackerExiledGuardTask), "SafecrackerExiledGuardTaskSetting")]
    public static float SafecrackerExiledGuardTask;

    [CustomOptionInt("SafecrackerMaxExiledGuardCount", 1, 15, 1, 1, parentFieldName: nameof(SafecrackerExiledGuardTask))]
    public static int SafecrackerMaxExiledGuardCount;

    [CustomOptionTaskRate(nameof(SafecrackerUseVentTask), "SafecrackerUseVentTaskSetting")]
    public static float SafecrackerUseVentTask;

    [CustomOptionTaskRate(nameof(SafecrackerUseSaboTask), "SafecrackerUseSaboTaskSetting")]
    public static float SafecrackerUseSaboTask;

    [CustomOptionTaskRate(nameof(SafecrackerIsImpostorLightTask), "SafecrackerIsImpostorLightTaskSetting")]
    public static float SafecrackerIsImpostorLightTask;

    [CustomOptionTaskRate(nameof(SafecrackerCheckImpostorTask), "SafecrackerCheckImpostorTaskSetting")]
    public static float SafecrackerCheckImpostorTask;

    [CustomOptionBool("SafecrackerChangeTaskPrefab", false, translationName: "SafecrackerChangeTaskPrefabSetting")]
    public static bool SafecrackerChangeTaskPrefab;

    [CustomOptionBool("SafecrackerExcludeSpecificTasksFromSelection", false, translationName: "ExcludeSpecificTasksFromSelection")]
    public static bool SafecrackerExcludeSpecificTasksFromSelection;

    [CustomOptionBool("SafecrackerExcludeResetBreakersTaskFromSelection", false, translationName: "ExcludeResetBreakersTaskFromSelection", parentFieldName: nameof(SafecrackerExcludeSpecificTasksFromSelection))]
    public static bool SafecrackerExcludeResetBreakersTaskFromSelection;

    [CustomOptionBool("SafecrackerExcludeClearAsteroidsTaskFromSelection", false, translationName: "ExcludeClearAsteroidsTaskFromSelection", parentFieldName: nameof(SafecrackerExcludeSpecificTasksFromSelection))]
    public static bool SafecrackerExcludeClearAsteroidsTaskFromSelection;

    [CustomOptionBool("SafecrackerExcludeSortRecordsTaskFromSelection", false, translationName: "ExcludeSortRecordsTaskFromSelection", parentFieldName: nameof(SafecrackerExcludeSpecificTasksFromSelection))]
    public static bool SafecrackerExcludeSortRecordsTaskFromSelection;

    [CustomOptionTask("SafecrackerTask", 3, 3, 3)]
    public static TaskOptionData SafecrackerTask;
}
