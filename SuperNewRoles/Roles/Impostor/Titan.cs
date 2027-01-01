using System;
using System.Collections.Generic;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Roles.Impostor;

class Titan : RoleBase<Titan>
{
    public override RoleId Role { get; } = RoleId.Titan;
    public override Sprite RoleIcon => AssetManager.GetAsset<Sprite>("TitanRoleIcon.png");
    public override Color32 RoleColor { get; } = Palette.ImpostorRed;
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new TitanAbility(new TitanData(
            CoolTime: TitanCoolTime,
            StompRange: TitanStompRange,
            StompDelay: TitanStompDelay,
            RevealFootColor: TitanRevealFootColor,
            FriendlyFire: TitanFriendlyFire,
            CanUseNormalKill: TitanCanUseNormalKill,
            IgnoreWiseManGuard: TitanIgnoreWiseManGuard))
    ];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Impostor;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Impostor;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Impostor;
    public override TeamTag TeamTag { get; } = TeamTag.Impostor;
    public override RoleTag[] RoleTags { get; } = [RoleTag.SpecialKiller];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Impostor;

    [CustomOptionFloat("TitanCoolTime", 0f, 60f, 2.5f, 25f, translationName: "CoolTime")]
    public static float TitanCoolTime;

    [CustomOptionFloat("TitanStompRange", 0.5f, 10f, 0.5f, 2f)]
    public static float TitanStompRange;

    [CustomOptionFloat("TitanStompDelay", 0f, 5f, 0.5f, 1.5f)]
    public static float TitanStompDelay;

    [CustomOptionBool("TitanRevealFootColor", true)]
    public static bool TitanRevealFootColor;

    [CustomOptionBool("TitanFriendlyFire", true)]
    public static bool TitanFriendlyFire;

    [CustomOptionBool("TitanCanUseNormalKill", true)]
    public static bool TitanCanUseNormalKill;

    [CustomOptionBool("TitanIgnoreWiseManGuard", false)]
    public static bool TitanIgnoreWiseManGuard;
}
