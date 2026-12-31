using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Roles.Ability;

public class StuntmanAbility : AbilityBase, IAbilityCount
{
    public StuntmanAbility(int count)
    {
        Count = count;
    }


    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
        SubscribeWithAbility(KillResultEvent.Instance, OnKillResult);
    }
    private void OnTryKill(TryKillEventData data)
    {
        if (data.RefSuccess && data.RefTarget == Player && HasCount)
            data.Guard(AbilityId);
    }

    private void OnKillResult(KillResultEventData data)
    {
        if (data.Target != Player || !data.AppliesTo(AbilityId)) return;
        if (HasCount) Count--;
        if (data.Killer.AmOwner || ExPlayerControl.LocalPlayer.IsDead())
            data.Target.Player.ShowFailedMurder();
        if (data.Killer.AmOwner)
            data.Killer.ResetKillCooldown();
    }
}
