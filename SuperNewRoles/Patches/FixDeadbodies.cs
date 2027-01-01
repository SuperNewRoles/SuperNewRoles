using System.Collections.Generic;
using HarmonyLib;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;
public static class FixDeadbodies
{
    // (プレイヤー, 死体ID) → DeadBody を格納
    public static readonly Dictionary<(byte, int), DeadBody> Deadbodies = new();
    // 登録済み死体の高速チェック用
    private static readonly HashSet<int> _deadBodySet = new();
    // プレイヤー毎の次の死体ID
    private static readonly Dictionary<byte, int> _nextIds = new();
    // 次回に移動する予定の情報
    public static readonly Dictionary<(byte, int), Vector3> WillMoves = new();

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoStartGame))]
    public static class CoStartGamePatch
    {
        public static void Postfix()
        {
            Deadbodies.Clear();
            _deadBodySet.Clear();
            _nextIds.Clear();
            WillMoves.Clear();
        }
    }

    [HarmonyPatch(typeof(KillAnimation), nameof(KillAnimation.CoPerformKill))]
    class KillAnimationPatch
    {
        public static void Prefix(ref PlayerControl source, PlayerControl target)
        {
            if (Modules.TitanKillAnimation.StompVictim == target && target != null)
                source = target;
        }

        public static void Postfix(PlayerControl target) => RegisterAfterKill(target);
    }

    private static void RegisterAfterKill(PlayerControl target)
    {
        new LateTask(() =>
        {
            if (target == null || ShipStatus.Instance == null) return;
            foreach (var body in Object.FindObjectsOfType<DeadBody>())
            {
                if (body.ParentId == target.PlayerId) Register(target, body);
            }
        }, 0.1f, "FixDeadbodiesRegisterDeadBody");
    }

    private static void Register(PlayerControl target, DeadBody body)
    {
        if (!_deadBodySet.Add(body.GetInstanceID())) return;
        _nextIds.TryGetValue(target.PlayerId, out int nextId);
        _nextIds[target.PlayerId] = nextId + 1;
        var key = (target.PlayerId, nextId);
        Deadbodies[key] = body;

        RelocateBody(body);
        if (AmongUsClient.Instance.AmHost)
            RpcSyncDeadbody(target, nextId, body.transform.position);

        // 同時に複数人が踏まれた場合、まだ登録されていない別の死体の同期位置は残す。
        if (WillMoves.Remove(key, out var position))
            body.transform.position = position;
    }

    private static void RelocateBody(DeadBody body)
    {
        // LadderのDestinationを使ってLadderペアと距離を計算し、条件を満たす場合に死体を通報できる場所に移動
        Ladder nearest = null;
        float minDist = float.MaxValue;
        foreach (var ladder in ShipStatus.Instance.Ladders)
        {
            float distToBody = Vector2.Distance(body.transform.position, ladder.transform.position);
            if (distToBody < minDist)
            {
                minDist = distToBody;
                nearest = ladder;
            }
        }
        if (nearest != null && nearest.Destination != null)
        {
            var other = nearest.Destination;
            float pairDistance = Vector2.Distance(nearest.transform.position, other.transform.position);
            float dx = Mathf.Abs(body.transform.position.x - nearest.transform.position.x);
            if (dx <= 0.5f)
            {
                if (nearest.IsTop)
                {
                    float dyDown = nearest.transform.position.y - body.transform.position.y;
                    if (dyDown >= 0f && dyDown <= pairDistance / 2f)
                        body.transform.position = nearest.transform.position + new Vector3(0.15f, 0.01f, -0.15f);
                }
                else
                {
                    float dyUp = body.transform.position.y - nearest.transform.position.y;
                    if (dyUp >= 0f && dyUp <= pairDistance / 2f)
                        body.transform.position = nearest.transform.position + new Vector3(0.15f, -0.01f, -0.15f);
                }
            }
        }

        // MovingPlatform に同じ判定ロジックを適用（x軸方向）
        var platforms = Object.FindObjectsOfType<MovingPlatformBehaviour>();
        MovingPlatformBehaviour nearestPlatform = null;
        float minPlatDist = float.MaxValue;
        foreach (var platform in platforms)
        {
            float dist = Vector2.Distance(body.transform.position, platform.transform.position);
            if (dist < minPlatDist)
            {
                minPlatDist = dist;
                nearestPlatform = platform;
            }
        }
        if (nearestPlatform != null && nearestPlatform.Target != null && nearestPlatform.Target.PlayerId == body.ParentId)
        {
            var leftPos = nearestPlatform.transform.parent.TransformPoint(nearestPlatform.LeftUsePosition) + new Vector3(0.3f, 0.2f, 0f);
            var rightPos = nearestPlatform.transform.parent.TransformPoint(nearestPlatform.RightUsePosition) + new Vector3(-0.3f, 0.2f, 0f);
            // 近い方にdeadbodyテレポート
            if (Mathf.Abs(body.transform.position.x - leftPos.x) < Mathf.Abs(body.transform.position.x - rightPos.x))
            {
                body.transform.position = leftPos;
            }
            else
            {
                body.transform.position = rightPos;
            }
        }
    }

    [CustomRPC]
    public static void RpcSyncDeadbody(ExPlayerControl player, int id, Vector3 position)
    {
        if (Deadbodies.TryGetValue((player.PlayerId, id), out var body))
        {
            body.transform.position = position;
        }
        else
        {
            WillMoves[(player.PlayerId, id)] = position;
        }
    }
}
