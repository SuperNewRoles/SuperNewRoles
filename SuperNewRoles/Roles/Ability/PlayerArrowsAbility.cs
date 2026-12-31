using System;
using System.Collections.Generic;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Roles.Ability;

class PlayerArrowsAbility : AbilityBase
{
    private readonly bool forceShowWhenNear;
    private readonly float positionUpdateInterval;
    private readonly Dictionary<ExPlayerControl, (Vector3 Position, float NextUpdate)> samples;
    private readonly Func<IEnumerable<ExPlayerControl>> getPlayers;
    private readonly Func<ExPlayerControl, Color32> getColor;

    private readonly Dictionary<ExPlayerControl, Arrow> activeArrows = new();
    private readonly Stack<Arrow> inactiveArrows = new();
    private readonly List<Arrow> allCreatedArrows = new(); //生成されたすべての矢印を追跡
    private readonly List<ExPlayerControl> playersToRemoveCache = new();
    private readonly HashSet<ExPlayerControl> targetPlayersSetCache = new();


    public PlayerArrowsAbility(Func<IEnumerable<ExPlayerControl>> getPlayers, Func<ExPlayerControl, Color32> getColor,
        bool forceShowWhenNear = false, float positionUpdateInterval = 0f)
    {
        this.getPlayers = getPlayers;
        this.getColor = getColor;
        this.forceShowWhenNear = forceShowWhenNear;
        this.positionUpdateInterval = positionUpdateInterval;
        if (positionUpdateInterval > 0f) samples = new();
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        // プールと辞書の初期化
        samples?.Clear();
        activeArrows.Clear();
        inactiveArrows.Clear();
        allCreatedArrows.Clear();
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
    }

    public override void DetachToLocalPlayer()
    {
        base.DetachToLocalPlayer();

        foreach (var arrow in allCreatedArrows)
        {
            if (arrow != null && arrow.arrow != null) // ArrowとそのGameObjectがnullでないことを確認
            {
                GameObject.Destroy(arrow.arrow);
            }
        }
        allCreatedArrows.Clear();
        samples?.Clear();
        activeArrows.Clear();
        inactiveArrows.Clear();
        targetPlayersSetCache.Clear();
        playersToRemoveCache.Clear();
    }

    private Arrow GetArrowFromPool()
    {
        while (inactiveArrows.Count > 0)
        {
            Arrow arrow = inactiveArrows.Pop();
            if (arrow?.arrow == null) continue;
            arrow.arrow.SetActive(true); // 再利用する際にアクティブ化
            return arrow;
        }
        var newArrow = new Arrow(Color.white, forceShowWhenNear);
        allCreatedArrows.Add(newArrow);
        return newArrow;
    }

    private void ReturnArrowToPool(Arrow arrow)
    {
        if (arrow != null && arrow.arrow != null)
        {
            arrow.arrow.SetActive(false); // プールに戻す際に非アクティブ化
            inactiveArrows.Push(arrow);
        }
    }

    private void OnFixedUpdate()
    {
        IEnumerable<ExPlayerControl> currentTargetPlayers = getPlayers?.Invoke() ?? System.Array.Empty<ExPlayerControl>();
        targetPlayersSetCache.Clear();
        foreach (ExPlayerControl player in currentTargetPlayers)
        {
            if (player != null && player.Player != null)
                targetPlayersSetCache.Add(player);
        }
        playersToRemoveCache.Clear();

        // 1. 不要になった矢印を activeArrows から inactiveArrows に戻す
        foreach (KeyValuePair<ExPlayerControl, Arrow> entry in activeArrows)
        {
            // 追跡対象のままなら非表示中も再利用し、破棄済みの矢印だけ作り直す。
            if (!targetPlayersSetCache.Contains(entry.Key) || entry.Value?.arrow == null)
            {
                ReturnArrowToPool(entry.Value);
                playersToRemoveCache.Add(entry.Key);
            }
        }
        foreach (var playerKey in playersToRemoveCache)
        {
            activeArrows.Remove(playerKey);
            samples?.Remove(playerKey);
        }

        // 2. 各ターゲットプレイヤーに矢印を割り当てる/更新する
        foreach (ExPlayerControl targetPlayer in targetPlayersSetCache)
        {
            if (targetPlayer == null) continue;
            if (!activeArrows.TryGetValue(targetPlayer, out Arrow arrow))
            {
                arrow = GetArrowFromPool();
                activeArrows.Add(targetPlayer, arrow);
            }
            arrow.Update(GetPosition(targetPlayer), getColor?.Invoke(targetPlayer));
        }
    }

    private Vector3 GetPosition(ExPlayerControl target)
    {
        if (samples == null) return target.transform.position;
        if (!samples.TryGetValue(target, out var sample) || Time.time >= sample.NextUpdate)
            samples[target] = sample = (target.transform.position, Time.time + positionUpdateInterval);
        return sample.Position;
    }
}
