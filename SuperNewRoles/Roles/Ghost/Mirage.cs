using System;
using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Roles.Impostor;
using UnityEngine;

namespace SuperNewRoles.Roles.Ghost;

class Mirage : GhostRoleBase<Mirage>
{
    public override GhostRoleId Role { get; } = GhostRoleId.Mirage;
    public override Color32 RoleColor { get; } = Palette.ImpostorRed;

    public override List<Func<AbilityBase>> Abilities => [
        () => new MirageAbility(MirageLimitUse, MirageLimitCount),
        () => new DisibleHauntAbility(() => true),
    ];

    public override QuoteMod QuoteMod => QuoteMod.SuperNewRoles;

    public override AssignedTeamType AssignedTeam => AssignedTeamType.Impostor;

    public override WinnerTeamType WinnerTeam => WinnerTeamType.Impostor;

    public override TeamTag TeamTag => TeamTag.Impostor;

    public override RoleTag[] RoleTags => [RoleTag.GhostRole];

    public override short IntroNum => 1;

    [CustomOptionBool("MirageLimitUse", false)]
    public static bool MirageLimitUse;
    [CustomOptionInt("MirageLimitCount", 1, 10, 1, 2, parentFieldName: nameof(MirageLimitUse))]
    public static int MirageLimitCount;
}

public class MirageAbility : CustomButtonBase, IAbilityCount
{
    public bool LimitUse;
    public int LimitCount;
    public MirageAbility(bool limitUse, int limitCount)
    {
        LimitUse = limitUse;
        LimitCount = limitCount;
        Count = LimitCount;
    }
    public override float DefaultTimer => 0f;
    public override string buttonText => ModTranslation.GetString("MirageButtonText");
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("MirageButton.png");
    protected override KeyType keytype => KeyType.Ability1;

    public override ShowTextType showTextType => LimitUse && HasCount ? ShowTextType.ShowWithCount : ShowTextType.Hidden;

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(DieEvent.Instance, OnPlayerDead);
    }

    private static bool CanSpawnBody(PlayerControl player)
        => player != null && player.Data != null && player.Data.Role != null;

    private static PlayerControl GetCopySource(DeadBody body)
    {
        if (body == null || OrpheusMainAbility.IsManagedCorpseBody(body))
            return null;
        var player = ExPlayerControl.ById(body.ParentId)?.Player;
        return CanSpawnBody(player) ? player : null;
    }

    public override bool CheckIsAvailable()
    {
        foreach (var body in GameObject.FindObjectsOfType<DeadBody>())
            if (GetCopySource(body) != null)
                return true;
        return false;
    }

    public override bool CheckHasButton()
    {
        return HasCount;
    }

    public override void OnClick()
    {
        HashSet<byte> seen = new();
        List<PlayerControl> players = new();
        foreach (var body in GameObject.FindObjectsOfType<DeadBody>())
        {
            var player = GetCopySource(body);
            if (player != null && seen.Add(body.ParentId))
                players.Add(player);
        }
        if (players.Count == 0)
            return;

        if (LimitUse)
            this.UseAbilityCount();
        RpcSpawnDeadbody(players.GetRandom(), ExPlayerControl.LocalPlayer.transform.position);
    }

    private void OnPlayerDead(DieEventData data)
    {
        if (data.player == ExPlayerControl.LocalPlayer)
            return;
        FlashHandler.ShowFlash(Color.cyan);
    }

    [CustomRPC]
    public void RpcSpawnDeadbody(PlayerControl player, Vector3 position)
    {
        if (!CanSpawnBody(player))
            return;

        DeadBody deadBody = GameObject.Instantiate<DeadBody>(GameManager.Instance.GetDeadBody(Player.Data.Role));
        deadBody.ParentId = player.PlayerId;
        foreach (var bodyRenderer in deadBody.bodyRenderers)
        {
            player.SetPlayerMaterialColors((Renderer)(object)bodyRenderer);
        }
        player.SetPlayerMaterialColors((Renderer)(object)deadBody.bloodSplatter);
        Vector3 val = position + (PlayerControl.LocalPlayer.KillAnimations.FirstOrDefault()?.BodyOffset ?? Vector3.zero);
        val.z = val.y / 1000f;
        deadBody.transform.position = val;
        deadBody.enabled = true;
    }
}
