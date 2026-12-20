using System;
using HarmonyLib;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Roles.Ability;

// 他の死亡者の発言だけを受信時に除外し、チャット履歴にも残さない。
internal sealed class HideGhostChatAbility : AbilityBase
{
    private readonly Func<bool> isActive;

    public HideGhostChatAbility(Func<bool> isActive)
    {
        this.isActive = isActive;
    }

    internal static bool IsOtherGhostMessage(byte receiver, bool receiverDead, byte sender, bool senderDead) =>
        receiverDead && senderDead && receiver != sender;

    [HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
    private static class AddChatPatch
    {
        private static bool Prefix(PlayerControl sourcePlayer)
        {
            if (AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started ||
                ExPlayerControl.LocalPlayer == null || !sourcePlayer)
                return true;

            if (!IsOtherGhostMessage(ExPlayerControl.LocalPlayer.PlayerId, ExPlayerControl.LocalPlayer.IsDead(),
                sourcePlayer.PlayerId, sourcePlayer.Data?.IsDead == true))
                return true;

            var restrictions = ExPlayerControl.LocalPlayer.GetAbilities<HideGhostChatAbility>();
            for (int i = 0; i < restrictions.Count; i++)
            {
                if (restrictions[i].isActive()) return false;
            }
            return true;
        }
    }
}
