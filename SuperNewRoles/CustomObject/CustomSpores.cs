using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Compatibility;
using UnityEngine;

namespace SuperNewRoles.CustomObject;

public static class CustomSpores
{
    public static Dictionary<int, Mushroom> mushRooms { get; private set; } = new();

    public static void ClearAndReloads()
    {
        mushRooms = new();
    }

    public static bool IsManagedMushroom(Mushroom mushroom)
    {
        if (mushroom == null || mushRooms == null)
            return false;
        return mushRooms.TryGetValue(mushroom.id, out Mushroom mapped) && mapped == mushroom;
    }

    [CustomRPC(onlyOtherPlayer: true)]
    public static void RpcTriggerManagedSpore(int id)
    {
        TriggerSporesFromMushroom(id);
    }

    public static void AddMushroom(Vector2 position, Action<Mushroom> callback, int id = -1)
    {
        var currentShip = ShipStatus.Instance;
        if (currentShip == null) return;
        var fungle = currentShip.TryCast<FungleShipStatus>();
        if (fungle != null)
            Place(fungle);
        else
            MapLoader.LoadMap(MapNames.Fungle, map => Place(map?.TryCast<FungleShipStatus>()));

        void Place(FungleShipStatus template)
        {
            // 別マップでの非同期読み込み完了時に、前の試合のキノコを持ち越さない。
            if (template == null || currentShip == null || currentShip != ShipStatus.Instance) return;
            var mushroom = AddMushroomAsync(template, position, id);
            if (mushroom != null) callback(mushroom);
        }
    }

    public static Mushroom AddMushroomAsync(FungleShipStatus ship, Vector2 position, int id = -1)
    {
        // ship は別マップから読み込んだプレハブの場合がある。登録先はプレイ中のマップで決める。
        var currentShip = ShipStatus.Instance;
        if (currentShip == null || ship == null) return null;
        var fungle = currentShip.TryCast<FungleShipStatus>();

        if (id == -1)
        {
            if (fungle == null)
                id = mushRooms.Count == 0 ? 0 : mushRooms.Keys.Max() + 1;
            else
            {
                int maxId = 0;
                foreach (var kvp in fungle.sporeMushrooms)
                {
                    if (kvp.Key > maxId) maxId = kvp.Key;
                }
                id = maxId + 1;
            }
        }

        // FungleマップのMushroomプレハブを取得
        Mushroom templateMushroom = ship.GetComponentInChildren<Mushroom>();

        if (templateMushroom == null)
        {
            Logger.Error("CustomSpores: Mushroom template not found!");
            return null;
        }

        var mushroom = UnityEngine.Object.Instantiate(templateMushroom, currentShip.transform);
        Vector3 origin = new(position.x, position.y, 0f);
        mushroom.transform.position = origin;
        // 床の深度はマップ・部屋ごとに異なる。マスクだけを床より手前、プレイヤーのすぐ奥に置く。
        if (mushroom.sporeMask != null)
        {
            var mask = mushroom.sporeMask.transform;
            var maskPosition = mask.position;
            maskPosition.z = 0.5f;
            mask.position = maskPosition;
        }
        mushroom.id = id;
        mushroom.origPosition = origin;

        if (fungle == null)
            mushRooms.Add(id, mushroom);
        else
            fungle.sporeMushrooms.Add(id, mushroom);

        return mushroom;
    }

    public static Mushroom GetMushroomFromId(int id)
    {
        FungleShipStatus fungleShipStatus = ShipStatus.Instance.TryCast<FungleShipStatus>();
        if (fungleShipStatus != null)
            return fungleShipStatus.GetMushroomFromId(id);

        if (mushRooms.TryGetValue(id, out var value))
            return value;

        Logger.Error($"Failed to check spore mushroom {id} - no mushroom exists");
        return null;
    }

    public static void TriggerSporesFromMushroom(int id)
    {
        FungleShipStatus fungleShipStatus = ShipStatus.Instance.TryCast<FungleShipStatus>();
        if (fungleShipStatus != null)
        {
            var mushroom = fungleShipStatus.GetMushroomFromId(id);
            if (mushroom != null)
            {
                mushroom.TriggerSpores();
                return;
            }
        }
        if (mushRooms.TryGetValue(id, out var value))
            value.TriggerSpores();
        else
            Logger.Error($"Failed to trigger spore mushroom {id} - no mushroom exists");
    }

    /// <summary>
    /// LI マップではバニラ胞子 RPC を送るとマップ側 ID と衝突するため、SNR 管理キノコは CustomRPC で踏んだ処理をする。
    /// </summary>
    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CheckSporeTrigger))]
    public static class CheckSporeManagedMushroomPatch
    {
        public static bool Prefix(PlayerControl __instance, [HarmonyArgument(0)] Mushroom mushroom)
        {
            if (!LevelImposterSupport.IsCustomMap)
                return true;
            if (!IsManagedMushroom(mushroom))
                return true;
            if (!__instance.AmOwner)
                return false;
            TriggerSporesFromMushroom(mushroom.id);
            RpcTriggerManagedSpore(mushroom.id);
            return false;
        }
    }
}
