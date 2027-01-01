using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Neutral;
using UnityEngine;

namespace SuperNewRoles.Roles.Ability.CustomButton;

public abstract class TargetCustomButtonBase : CustomButtonBase
{
    public ExPlayerControl Target { get; protected set; }
    public virtual bool ShowOutline { get; protected set; } = true;
    public abstract Color32 OutlineColor { get; }
    private PlayerControl _lastShowTarget;
    private static readonly Dictionary<PlayerControl, HashSet<TargetCustomButtonBase>> OutlineOwners = new();
    public abstract bool OnlyCrewmates { get; }
    public virtual bool TargetPlayersInVents { get; } = false;
    public virtual IEnumerable<PlayerControl> UntargetablePlayers { get; } = null;
    public virtual PlayerControl TargetingPlayer => PlayerControl.LocalPlayer;
    public virtual Func<ExPlayerControl, bool>? IsTargetable { get; } = null;
    public virtual Func<bool> IsDeadPlayerOnly { get; } = null;
    public bool TargetIsExist => Target != null;
    public virtual bool IgnoreWalls => false;
    protected virtual bool CanTargetFrankensteinBody => false;
    protected override void UpdateTargetBeforeInput(bool active)
    {
        if (!active)
        {
            ClearTarget();
            return;
        }
        Target = SetTarget(OnlyCrewmates, TargetPlayersInVents, UntargetablePlayers,
            TargetingPlayer, IsTargetable, IsDeadPlayerOnly, IgnoreWalls);
        UpdateTargetOutline();
    }

    public override void DetachToLocalPlayer()
    {
        ClearTarget();
        base.DetachToLocalPlayer();
    }

    private void UpdateTargetOutline()
    {
        if (!ShowOutline)
        {
            ClearTargetOutline();
            return;
        }

        if (Target == null ? ReferenceEquals(_lastShowTarget, null) : _lastShowTarget == Target.Player) return;
        ClearTargetOutline();
        if (Target != null)
        {
            if (!OutlineOwners.TryGetValue(Target, out var owners))
            {
                owners = new HashSet<TargetCustomButtonBase>();
                OutlineOwners[Target] = owners;
            }
            owners.Add(this);
            SetOutline(Target, true, OutlineColor);
        }
        _lastShowTarget = Target;
    }

    private void ClearTarget()
    {
        ClearTargetOutline();
        Target = null;
    }

    private void ClearTargetOutline()
    {
        PlayerControl previousTarget = _lastShowTarget;
        _lastShowTarget = null;
        // Unityで破棄済みでも辞書からは所有者を外す。
        if (ReferenceEquals(previousTarget, null)) return;

        if (!OutlineOwners.TryGetValue(previousTarget, out var owners))
        {
            SetOutline(previousTarget, false, default);
            return;
        }

        owners.Remove(this);
        if (owners.Count == 0)
        {
            OutlineOwners.Remove(previousTarget);
            SetOutline(previousTarget, false, default);
            return;
        }

        if (previousTarget == null) return;
        TargetCustomButtonBase remainingOwner = owners.First();
        SetOutline(previousTarget, true, remainingOwner.OutlineColor);
    }

    internal static void ClearOutlineOwners()
    {
        foreach (PlayerControl target in OutlineOwners.Keys.ToArray())
            SetOutline(target, false, default);
        OutlineOwners.Clear();
    }

    internal bool ShouldCancelClickForTarget()
    {
        if (Target == null) return false;
        if (!IsRegisteredTarget(Target) || Target.Data.IsDead != (IsDeadPlayerOnly?.Invoke() == true))
            return true;
        if (ShouldCancelClickForTargetCore()) return true;
        if (CanTargetFrankensteinBody) return false;
        return Target.TryGetAbility<FrankensteinAbility>(out var frankensteinAbility) && frankensteinAbility.IsMonster;
    }
    private static bool IsRegisteredTarget(ExPlayerControl target) =>
        target != null && target.Player != null && target.Data != null && !target.Data.Disconnected &&
        ReferenceEquals(ExPlayerControl.ById(target.PlayerId), target);
    protected virtual bool ShouldCancelClickForTargetCore() => false;
    private static void SetOutline(PlayerControl player, bool show, Color32 color)
    {
        if (player == null || player.cosmetics == null || player.cosmetics.currentBodySprite == null) return;
        var rend = player.cosmetics.currentBodySprite.BodySprite;
        if (rend == null) return;
        var material = rend.material;
        if (material == null) return;
        material.SetFloat("_Outline", show ? 1f : 0f);
        if (show)
            material.SetColor("_OutlineColor", color);
    }
    public static PlayerControl SetTarget(bool onlyCrewmates = false, bool targetPlayersInVents = false, IEnumerable<PlayerControl> untargetablePlayers = null, PlayerControl targetingPlayer = null, Func<ExPlayerControl, bool> isTargetable = null, Func<bool> isDeadPlayerOnly = null, bool ignoreWalls = false, Func<PlayerControl, Vector2> positionOffset = null)
    {
        if (!ShipStatus.Instance) return null;
        // 退室時にはボタンより先に試合データや操作対象が破棄されることがある。
        targetingPlayer ??= PlayerControl.LocalPlayer;
        if (targetingPlayer == null || targetingPlayer.Data == null || targetingPlayer.Data.Disconnected || targetingPlayer.inVent)
            return null;
        var manager = GameManager.Instance;
        var gameData = GameData.Instance;
        if (manager == null || gameData == null) return null;
        var options = manager.LogicOptions;
        var allPlayers = gameData.AllPlayers;
        if (options == null || allPlayers == null) return null;

        PlayerControl result = null;
        float closestDistance = options.GetKillDistance();
        bool targetDead = isDeadPlayerOnly?.Invoke() == true;
        bool checkWalls = !targetDead && !ignoreWalls;

        byte sourceId = targetingPlayer.PlayerId;
        Vector2 truePosition = targetingPlayer.GetTruePosition();
        for (int i = 0; i < allPlayers.Count; i++)
        {
            NetworkedPlayerInfo playerInfo = allPlayers[i];
            if (playerInfo == null || playerInfo.Disconnected ||
                playerInfo.PlayerId == sourceId || playerInfo.IsDead != targetDead)
                continue;
            var role = playerInfo.Role;
            if (role == null || (onlyCrewmates && role.IsImpostor)) continue;
            var candidate = playerInfo.Object;
            if (candidate == null || (candidate.inVent && !targetPlayersInVents))
                continue;
            // 切断時には AllPlayers と SNR 側のプレイヤー登録が別々のタイミングで消える。
            var exPlayer = ExPlayerControl.ById(playerInfo.PlayerId);
            if (exPlayer == null || exPlayer.Player != candidate || exPlayer.Data == null || exPlayer.Data.Disconnected)
                continue;
            if (isTargetable != null && !isTargetable(exPlayer))
                continue;
            // 巨大化で姿を消しているプレイヤーは、その場にいないものとして扱う。
            if (exPlayer.TryGetAbility<TitanAbility>(out var titan) && titan.IsVanished)
                continue;
            if (untargetablePlayers != null && untargetablePlayers.Any(x => x == candidate))
                continue;
            Vector2 vector = candidate.GetTruePosition() - truePosition;
            if (positionOffset != null)
            {
                // 角を曲がる直前の予測位置だけが見えても壁越しには選択しない。
                if (checkWalls &&
                    PhysicsHelpers.AnyNonTriggersBetween(truePosition, vector.normalized, vector.magnitude, Constants.ShipAndObjectsMask))
                    continue;
                vector += positionOffset(candidate);
            }
            float magnitude = vector.magnitude;
            if (magnitude > closestDistance ||
                (checkWalls && PhysicsHelpers.AnyNonTriggersBetween(truePosition, vector.normalized, magnitude, Constants.ShipAndObjectsMask)))
                continue;
            result = candidate;
            closestDistance = magnitude;
        }
        return result;
    }
}
