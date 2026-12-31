using System;
using HarmonyLib;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Roles.Ability;

// 他の死亡者の発言だけを受信時に除外し、チャット履歴にも残さない。
internal sealed class HideGhostChatAbility : AbilityBase
{
    private readonly Func<ExPlayerControl, bool> appliesTo;

    public HideGhostChatAbility(Func<bool> isActive)
    {
        appliesTo = receiver => receiver == Player && isActive();
    }

    public HideGhostChatAbility(Func<ExPlayerControl, bool> appliesTo)
    {
        this.appliesTo = appliesTo;
    }

    internal static bool IsOtherGhostMessage(byte receiver, bool receiverDead, byte sender, bool senderDead) =>
        receiverDead && senderDead && receiver != sender;

    private static bool ShouldHideChat(ExPlayerControl receiver)
    {
        foreach (var owner in ExPlayerControl.ExPlayerControls)
        {
            if (owner?.Data == null || owner.Data.Disconnected) continue;
            var restrictions = owner.GetAbilities<HideGhostChatAbility>();
            for (int i = 0; i < restrictions.Count; i++)
            {
                if (restrictions[i].appliesTo(receiver)) return true;
            }
        }
        return false;
    }

    [HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
    private static class AddChatPatch
    {
        private static bool Prefix(PlayerControl sourcePlayer)
        {
            if (!GameSettingOptions.HideGhostChatWhileRevivable || !AmongUsClient.Instance ||
                AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started || !sourcePlayer)
                return true;

            var receiver = ExPlayerControl.LocalPlayer;
            if (receiver == null || !IsOtherGhostMessage(receiver.PlayerId, receiver.IsDead(),
                sourcePlayer.PlayerId, sourcePlayer.Data?.IsDead == true))
                return true;

            return !ShouldHideChat(receiver);
        }
    }
}
