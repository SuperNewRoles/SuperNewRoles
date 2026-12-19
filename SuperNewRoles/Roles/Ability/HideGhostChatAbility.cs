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
        private static bool Prefix(PlayerControl __0)
        {
            var local = PlayerControl.LocalPlayer;
            if (!local || !__0 || !AmongUsClient.Instance ||
                AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started ||
                !IsOtherGhostMessage(local.PlayerId, local.Data?.IsDead == true, __0.PlayerId, __0.Data?.IsDead == true))
                return true;

            ExPlayerControl receiver = local;
            if (receiver == null) return true;
            var restrictions = receiver.GetAbilities<HideGhostChatAbility>();
            for (int i = 0; i < restrictions.Count; i++)
            {
                if (restrictions[i].isActive()) return false;
            }
            return true;
        }
    }
}
