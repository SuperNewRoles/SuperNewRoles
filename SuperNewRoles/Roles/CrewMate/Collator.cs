using System;
using System.Collections.Generic;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Roles.Crewmate;

internal sealed class Collator : RoleBase<Collator>
{
    public override RoleId Role => RoleId.Collator;
    public override Color32 RoleColor => new(37, 159, 148, 255);
    public override QuoteMod QuoteMod => QuoteMod.SuperNewRoles;
    public override short IntroNum => 1;
    public override AssignedTeamType AssignedTeam => AssignedTeamType.Crewmate;
    public override WinnerTeamType WinnerTeam => WinnerTeamType.Crewmate;
    public override TeamTag TeamTag => TeamTag.Crewmate;
    public override RoleTag[] RoleTags => [RoleTag.Information];
    public override RoleOptionMenuType OptionTeam => RoleOptionMenuType.Crewmate;
    public override List<Func<AbilityBase>> Abilities { get; } = [() => new CollatorAbility()];

    [CustomOptionFloat(nameof(CollatorCooldown), 2.5f, 60f, 2.5f, 10f)]
    public static float CollatorCooldown;
    [CustomOptionInt(nameof(CollatorTotalChecks), 1, 10, 1, 1)]
    public static int CollatorTotalChecks;
    [CustomOptionInt(nameof(CollatorCapacity), 2, 15, 1, 2)]
    public static int CollatorCapacity;
    [CustomOptionBool(nameof(CollatorKeepSamples), false)]
    public static bool CollatorKeepSamples;
    [CustomOptionInt(nameof(CollatorChecks), 1, 10, 1, 1)]
    public static int CollatorChecks;
    [CustomOptionSelect(nameof(CollatorMadTeam), typeof(MadTeam), "CollatorTeam.")]
    public static MadTeam CollatorMadTeam;
    [CustomOptionBool(nameof(CollatorStrict), false)]
    public static bool CollatorStrict;
    [CustomOptionSelect(nameof(CollatorFriendTeam), typeof(FriendTeam), "CollatorTeam.", parentFieldName: nameof(CollatorStrict))]
    public static FriendTeam CollatorFriendTeam;

    public enum MadTeam { Crewmate, Impostor }
    public enum FriendTeam { Crewmate, Jackal }

    // 照合用のグループ。実際の勝利判定や役職には影響させない。
    internal static RoleId GetTeam(ExPlayerControl player)
    {
        if (player.Role == RoleId.ShermansServant) return RoleId.Crewmate;
        if (player.IsMadRoles())
            return CollatorMadTeam == MadTeam.Impostor ? RoleId.Impostor : RoleId.Crewmate;
        if (player.IsFriendRoles())
            return CollatorStrict && CollatorFriendTeam == FriendTeam.Jackal ? RoleId.Jackal : RoleId.Crewmate;
        if (player.IsImpostor()) return RoleId.Impostor;
        if (player.IsCrewmate()) return RoleId.Crewmate;
        if (!CollatorStrict) return RoleId.None;
        if (player.IsJackalTeam()) return RoleId.Jackal;
        if (player.IsPavlovsTeam()) return RoleId.PavlovsOwner;
        return player.Role switch
        {
            RoleId.TheFirstLittlePig or RoleId.TheSecondLittlePig or RoleId.TheThirdLittlePig => RoleId.TheThreeLittlePigs,
            _ => player.Role
        };
    }
}
