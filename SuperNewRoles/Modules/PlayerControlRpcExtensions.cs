using System.Linq;
using SuperNewRoles.CustomCosmetics;
using SuperNewRoles.CustomCosmetics.CosmeticsPlayer;
using SuperNewRoles.CustomCosmetics.UI;
using SuperNewRoles.Roles;
using UnityEngine;

namespace SuperNewRoles.Modules;

public static class PlayerControlRpcExtensions
{
    [CustomRPC]
    public static void RpcExiledCustom(this ExPlayerControl player)
    {
        // 複数の道連れが同じ相手を選んでも追放イベントを再発火させない。
        if (player == null || player.IsDead())
            return;
        player.CustomDeath(CustomDeathType.Exile);
    }
    [CustomRPC]
    public static void RpcCustomSetRole(this ExPlayerControl player, RoleId roleId)
    {
        player.SetRole(roleId, recordHistory: false);
    }
    [CustomRPC]
    public static void RpcCustomSetRoleInGame(this ExPlayerControl player, RoleId roleId)
    {
        player.SetRole(roleId);
        NameText.UpdateNameInfo(player);
    }
    [CustomRPC]
    public static void RpcCustomSetModifierRole(this ExPlayerControl player, ModifierRoleId modifierRoleId)
    {
        player.SetModifierRole(modifierRoleId, initialAssignment: true);
    }
    [CustomRPC]
    public static void RpcCustomSetModifierRoleInGame(this ExPlayerControl player, ModifierRoleId modifierRoleId)
    {
        player.SetModifierRole(modifierRoleId);
        NameText.UpdateNameInfo(player);
    }
    [CustomRPC]
    public static void RpcCustomSetGhostRoleInGame(this ExPlayerControl player, GhostRoleId ghostRoleId)
    {
        player.SetGhostRole(ghostRoleId);
        NameText.UpdateNameInfo(player);
    }
    [CustomRPC]
    public static void RpcCustomReportDeadBody(this ExPlayerControl player, NetworkedPlayerInfo target)
    {
        player.Player.ReportDeadBody(target);
    }
    [CustomRPC]
    public static void RpcCustomMurderPlayer(this PlayerControl player, PlayerControl target, bool didSucceed)
    {
        player.MurderPlayer(target, didSucceed ? MurderResultFlags.Succeeded : MurderResultFlags.FailedError);
    }
    [CustomRPC]
    public static void RpcCustomSnapTo(this ExPlayerControl player, Vector2 pos)
    {
        player.NetTransform.SnapTo(pos);
    }
    [CustomRPC]
    public static void RpcCustomSetCosmetics(byte playerId, CostumeTabType menuType, string cosmeticsId, int colorId)
        => PlayerControl.AllPlayerControls.ToArray().FirstOrDefault(p => p.PlayerId == playerId)?.CustomSetCosmetics(menuType, cosmeticsId, colorId);

    internal static void SyncLocalLayeredCosmetics()
    {
        var player = PlayerControl.LocalPlayer;
        var outfit = player != null ? player.Data?.DefaultOutfit : null;
        if (outfit == null || AmongUsClient.Instance == null) return;

        RpcCustomSetCosmetics(player.PlayerId, CostumeTabType.Hat2, CustomCosmeticsSaver.CurrentHat2Id, outfit.ColorId);
        RpcCustomSetCosmetics(player.PlayerId, CostumeTabType.Visor2, CustomCosmeticsSaver.CurrentVisor2Id, outfit.ColorId);
    }

    public static void CustomSetCosmetics(this PlayerControl player, CostumeTabType menuType, string cosmeticsId, int colorId)
    {
        switch (menuType)
        {
            case CostumeTabType.Hat1:
                player.SetHat(cosmeticsId, colorId);
                break;
            case CostumeTabType.Hat2:
                CustomCosmeticsLayers.ExistsOrInitialize(player.cosmetics)?.hat2?.SetDefaultHat(cosmeticsId, player.CurrentOutfit?.ColorId ?? colorId);
                break;
            case CostumeTabType.Visor1:
                player.SetVisor(cosmeticsId, colorId);
                break;
            case CostumeTabType.Visor2:
                CustomCosmeticsLayers.ExistsOrInitialize(player.cosmetics)?.visor2?.SetVisor(cosmeticsId, player.CurrentOutfit?.ColorId ?? colorId);
                break;
            case CostumeTabType.Skin:
                player.SetSkin(cosmeticsId, colorId);
                break;
        }
    }
    [CustomRPC]
    public static void RpcShapeshiftModded(this PlayerControl shapeshifter, PlayerControl target, bool animate)
    {
        shapeshifter.Shapeshift(target, animate);
    }
}
