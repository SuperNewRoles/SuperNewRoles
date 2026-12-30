using System;
using System.Collections.Generic;
using AmongUs.GameOptions;
using SuperNewRoles.CustomCosmetics;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Roles.Modifiers;

internal sealed class Telepath : ModifierBase<Telepath>
{
    public override ModifierRoleId ModifierRole => ModifierRoleId.Telepath;
    public override Color32 RoleColor => new(255, 120, 255, byte.MaxValue);
    public override List<Func<AbilityBase>> Abilities { get; } = [() => new TelepathAbility()];
    public override QuoteMod QuoteMod => QuoteMod.SuperNewRoles;
    public override List<AssignedTeamType> AssignedTeams { get; } = [AssignedTeamType.Impostor];
    public override WinnerTeamType WinnerTeam => WinnerTeamType.Impostor;
    public override RoleTag[] RoleTags => [];
    public override short IntroNum => 1;
    public override string ModifierSymbol => "Ψ";
    public override bool AssignFilter => true;

    [CustomOptionBool("TelepathKnowRole", true)]
    public static bool TelepathKnowRole;

    [CustomOptionInt("TelepathMeetings", 0, 15, 1, 3, parentFieldName: nameof(TelepathKnowRole))]
    public static int TelepathMeetings;

    [CustomOptionBool("TelepathKnowModifiers", false, parentFieldName: nameof(TelepathKnowRole))]
    public static bool TelepathKnowModifiers;

    [CustomOptionBool("TelepathKnowPosition", true)]
    public static bool TelepathKnowPosition;

    [CustomOptionFloat("TelepathArrowInterval", 0f, 15f, 1f, 5f, parentFieldName: nameof(TelepathKnowPosition), suffix: "Seconds")]
    public static float TelepathArrowInterval;

    [CustomOptionBool("TelepathKnowKill", true)]
    public static bool TelepathKnowKill;

    public override bool CanAssign(int impostorCount)
        => CanAssign(impostorCount, TelepathKnowRole, TelepathKnowPosition, TelepathKnowKill);

    internal static bool CanAssign(int impostors, bool role, bool position, bool kill)
        => impostors >= 2 && (role || position || kill);

    internal static bool RoleUnlocked(bool enabled, int completed, int required)
        => enabled && completed >= required;
}

// 生死による秘匿とバニラ役職の変更も、名前欄を再生成する条件に含める。
internal readonly record struct TelepathRoleInfo(RoleId Role, RoleTypes VanillaRole, bool Alive, ModifierRoleId Modifiers);

internal sealed class TelepathAbility : AbilityBase
{
    private readonly List<ExPlayerControl> partners = new();
    private int lastFlashFrame = -1;
    private FlashHandler.FlashHandle flash;

    private bool Active => Player.Data?.Role != null && Player.IsAlive() && Player.IsImpostor();
    private bool IsPartner(ExPlayerControl other)
        => other != Player && other?.Data?.Role != null && !other.Data.Disconnected && other.IsImpostor();

    internal TelepathRoleInfo? GetRoleInfo(ExPlayerControl target)
    {
        if (!Telepath.RoleUnlocked(Telepath.TelepathKnowRole, MeetingStartEvent.CompletedCount, Telepath.TelepathMeetings)
            || !Active || !IsPartner(target)) return null;

        return new TelepathRoleInfo(target.Role, target.Data.Role.Role, target.IsAlive(),
            Telepath.TelepathKnowModifiers ? target.ModifierRole : ModifierRoleId.None);
    }

    private static Color32 GetArrowColor(ExPlayerControl partner)
    {
        int id = partner.Data.DefaultOutfit is { } outfit ? outfit.ColorId : -1;
        return CustomColors.IsValidColorId(id) ? Palette.PlayerColors[id] : Palette.ImpostorRed;
    }

    public override void AttachToAlls()
    {
        if (Telepath.TelepathKnowPosition)
            Player.AttachAbility(new PlayerArrowsAbility(GetPartners, GetArrowColor,
                forceShowWhenNear: true, positionUpdateInterval: Telepath.TelepathArrowInterval), new AbilityParentAbility(this));
    }

    public override void AttachToLocalPlayer()
    {
        if (Telepath.TelepathKnowKill)
        {
            SubscribeWithAbility(MurderRecordedEvent.Instance, OnMurder);
            SubscribeWithAbility(FixedUpdateEvent.Instance, CheckFlash);
        }
    }

    private bool InTaskPhase => Active && !MeetingHud.Instance && !ExileController.Instance
        && MeetingStartEvent.CompletedCount > MeetingStartEvent.MeetingCount
        && HudManager.Instance != null && !HudManager.Instance.IsIntroDisplayed
        && Minigame.Instance?.TryCast<SpawnInMinigame>() == null;

    private IEnumerable<ExPlayerControl> GetPartners()
    {
        partners.Clear();
        if (!InTaskPhase) return partners;
        foreach (var other in ExPlayerControl.ExPlayerControls)
            if (IsPartner(other) && other.IsAlive()) partners.Add(other);
        return partners;
    }

    private void OnMurder(MurderData data)
    {
        if (!InTaskPhase || data.Killer == data.Target ||
            data.Target == Player || !IsPartner(data.Killer)) return;

        // 範囲キルは同一フレームに人数分記録される。次のフレームの別のキルは抑制しない。
        if (lastFlashFrame == Time.frameCount) return;
        lastFlashFrame = Time.frameCount;
        StopFlash();
        flash = FlashHandler.ShowFlashHandle(Color.red, 0.4f, () => flash = null);
    }

    private void CheckFlash()
    {
        if (flash != null && !InTaskPhase) StopFlash();
    }

    private void StopFlash()
    {
        flash?.Stop(0f);
        flash = null;
    }

    public override void DetachToLocalPlayer()
    {
        StopFlash();
        lastFlashFrame = -1;
        partners.Clear();
    }
}
