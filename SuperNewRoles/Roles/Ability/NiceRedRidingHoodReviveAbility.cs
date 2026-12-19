using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using AmongUs.GameOptions;

namespace SuperNewRoles.Roles.Ability;

public class NiceRedRidingHoodReviveAbility : AbilityBase, IAbilityCount
{
    // 内部状態
    private int deathVersion;
    public ExPlayerControl Killer { get; private set; }
    public bool IsRevivable => Killer != null && HasCount;
    public int RemainingReviveCount => Count;
    public int NiceRedRidingHoodCount { get; set; }
    public bool NiceRedRidingHoodIsKillerDeathRevive { get; set; }

    public NiceRedRidingHoodReviveAbility(int niceRedRidingHoodCount, bool niceRedRidingHoodIsKillerDeathRevive)
    {
        NiceRedRidingHoodCount = niceRedRidingHoodCount;
        Count = niceRedRidingHoodCount;
        NiceRedRidingHoodIsKillerDeathRevive = niceRedRidingHoodIsKillerDeathRevive;
    }

    // IAbilityCount実装
    public int MaxCount => NiceRedRidingHoodCount;

    public override void AttachToAlls()
    {
        base.AttachToAlls();

        // イベントリスナーの登録
        SubscribeWithAbility(MurderEvent.Instance, OnMurderEvent);
        SubscribeWithAbility(WrapUpEvent.Instance, OnWrapUpEvent);
        SubscribeWithAbility(AdditionalMeetingExileEvent.Instance, OnWrapUpEvent);
    }

    public override void DetachToAlls()
    {
        // 役職交換では残り回数だけを引き継ぎ、前の持ち主の死亡記録を持ち越さない。
        ClearPendingRevive();
        base.DetachToAlls();
    }

    private void ClearPendingRevive()
    {
        deathVersion++;
        Killer = null;
    }

    private void OnMurderEvent(MurderEventData data)
    {
        if (data.target != Player || RemainingReviveCount <= 0 || !data.resultFlags.HasFlag(MurderResultFlags.Succeeded))
            return;

        ClearPendingRevive();
        if (TrySetKiller(data.killer))
            return;

        // 一部のカスタム死亡は MurderEvent 上では自殺扱いになるため、
        // CustomDeath 側の MurderData 登録後に実キラーを解決する。
        int version = deathVersion;
        new LateTask(() =>
        {
            if (version == deathVersion)
                TrySetKillerFromMurderData();
        }, 0f, "NiceRedRidingHoodResolveKiller", log: false);
    }

    private bool CanRevive => IsRevivable && Player?.Player != null && Player.Data != null &&
        !Player.Data.Disconnected && Player.Data.IsDead;

    internal bool ShouldRevive(byte killerId, byte? exiledId, bool killerDead)
        => HasCount && (exiledId == killerId || (NiceRedRidingHoodIsKillerDeathRevive && killerDead));

    private void OnWrapUpEvent(WrapUpEventData data)
    {
        // 全端末で会議終了イベントを受け取るため、復活通知はホストだけが送る。
        if (!AmongUsClient.Instance.AmHost || !CanRevive) return;
        // NetworkedPlayerInfo と PlayerControl は同じプレイヤーでも別のオブジェクト。
        byte? exiledId = data.exiled != null ? data.exiled.PlayerId : null;
        if (!ShouldRevive(Killer.PlayerId, exiledId, Killer.IsDead())) return;
        Logger.Info($"復活判定: 対象={Player.PlayerId}, キラー={Killer.PlayerId}, 追放={exiledId}", "NiceRedRidingHood");
        Revive();
    }

    [CustomRPC(HostOnly = true)]
    private void Revive()
    {
        if (!CanRevive) return;

        Player.Player.Revive();
        RoleManager.Instance.SetRole(Player, RoleTypes.Crewmate);

        // FinalStatusを更新
        FinalStatusManager.SetFinalStatus(Player, FinalStatus.Alive);

        Count--;
        ClearPendingRevive();
        MurderDataManager.RevivedMurderData(Player);
        Player.Data.IsDead = false;
        GhostAssignRole.ReleaseGhostRole(Player, Player.GhostRole);
        if (Player.AmOwner)
            NameText.UpdateAllNameInfo();

        Logger.Info($"復活完了 残り復活回数: {RemainingReviveCount}", "NiceRedRidingHood");
    }

    private bool TrySetKiller(ExPlayerControl killer)
    {
        if (killer == null || killer == Player)
            return false;

        Killer = killer;
        Logger.Info($"ナイス赤ずきん {Player.PlayerId} がキラー {Killer.PlayerId} に殺されました", "NiceRedRidingHood");
        return true;
    }

    private void TrySetKillerFromMurderData()
    {
        if (IsRevivable || RemainingReviveCount <= 0 || Player.IsAlive())
            return;

        if (MurderDataManager.TryGetMurderData(Player, out var murderData))
        {
            TrySetKiller(murderData.Killer);
        }
    }
}

// 幽霊の役職表示とHaunt能力の制御
public class NiceRedRidingHoodGhostAbility : AbilityBase
{
    private NiceRedRidingHoodReviveAbility _reviveAbility;
    private DisibleHauntAbility _disableHauntAbility;
    private HideRoleOnGhostAbility _hideRoleOnGhostAbility;

    public override void AttachToAlls()
    {
        base.AttachToAlls();

        // 復活能力への参照を取得
        _reviveAbility = Player.GetAbility<NiceRedRidingHoodReviveAbility>();

        if (_reviveAbility != null)
        {
            // 復活可能な場合は役職表示とHaunt能力を無効化
            _disableHauntAbility = new DisibleHauntAbility(() => _reviveAbility.IsRevivable);
            _hideRoleOnGhostAbility = new HideRoleOnGhostAbility((player) => _reviveAbility.IsRevivable);

            Player.AttachAbility(_disableHauntAbility, new AbilityParentAbility(this));
            Player.AttachAbility(_hideRoleOnGhostAbility, new AbilityParentAbility(this));
        }
    }
}
