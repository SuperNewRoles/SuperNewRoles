using InnerNet;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using MapData = SuperNewRoles.MapDatabase.MapDatabase;

namespace SuperNewRoles.Patches;

internal static class OutOfBoundsReturnButton
{
    private const float ReturnRadius = 1.5f;
    private const int Rings = 6;
    private const int Directions = 16;
    private static readonly Vector2[] Offsets = CreateOffsets();
    private static GameObject root;
    private static SpriteRenderer icon;
    private static TextMeshPro label;
    private static CircleCollider2D hitBox;
    private static float nextCheck;
    private static float nextSearch;
    private static Vector2 lastSearchPosition;

    internal static void Update(HudManager hud)
    {
        float now = Time.unscaledTime;
        if (now < nextCheck) return;
        nextCheck = now + 0.15f;
        var player = PlayerControl.LocalPlayer;
        if (root != null && root.transform.parent != hud.transform)
        {
            root.SetActive(false);
            Object.Destroy(root);
            root = null;
        }
        if (!CanCheck(hud, player) || !IsOutside(player, out var map))
        {
            if (root != null && root.activeSelf) root.SetActive(false);
            return;
        }

        if (root == null && !Create(hud))
        {
            nextCheck = now + 1f;
            return;
        }

        // 静止中もドアの開閉などで復帰先が変わるため、低頻度で再探索する。
        Vector2 origin = player.transform.position;
        if (root.activeSelf && now < nextSearch && origin == lastSearchPosition) return;
        nextSearch = now + 0.6f;
        lastSearchPosition = origin;
        SetReady(TryFindReturnPoint(player, map, out _));
        if (!root.activeSelf) root.SetActive(true);
    }

    private static void SetReady(bool ready)
    {
        hitBox.enabled = ready;
        icon.color = label.color = ready ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.6f);
    }

    private static bool CanCheck(HudManager hud, PlayerControl player) =>
        hud != null && AmongUsClient.Instance != null &&
        AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started &&
        ShipStatus.Instance != null && !hud.IsIntroDisplayed &&
        MeetingHud.Instance == null && ExileController.Instance == null && Minigame.Instance == null &&
        (hud.UseButton != null && hud.UseButton.isActiveAndEnabled ||
         hud.PetButton != null && hud.PetButton.isActiveAndEnabled) &&
        player != null && player.Data != null && !player.Data.IsDead && !player.Data.Disconnected &&
        !player.inVent && !player.walkingToVent && !player.onLadder && !player.inMovingPlat && player.CanMove &&
        player.NetTransform != null && player.NetTransform.enabled &&
        player.Collider != null && player.Collider.enabled;

    private static bool IsOutside(PlayerControl player, out MapData map)
    {
        map = MapData.GetCurrentMapData();
        // バスカーと同じ場内判定。壁際で上半身だけが壁に重なる場合は除外する。
        if (map == null || map.CheckMapArea(player.transform.position) ||
            map.CheckMapArea(player.Collider.bounds.center)) return false;

        // 拉致中はペンギンの位置に毎フレーム戻されるため復帰できない。
        foreach (var owner in ExPlayerControl.ExPlayerControls)
            if (owner != null && owner.TryGetAbility<PenguinAbility>(out var penguin) && penguin.IsCarrying(player))
                return false;
        return true;
    }

    private static Vector2[] CreateOffsets()
    {
        var offsets = new Vector2[Rings * Directions];
        for (int i = 0; i < Directions; i++)
        {
            float angle = i * (2 * Mathf.PI / Directions);
            var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            for (int ring = 0; ring < Rings; ring++)
                offsets[ring * Directions + i] = direction * ((ring + 1) * ReturnRadius / Rings);
        }
        return offsets;
    }

    private static bool TryFindReturnPoint(PlayerControl player, MapData map, out Vector2 destination)
    {
        Vector2 origin = player.transform.position;
        var bounds = player.Collider.bounds;
        Vector2 offset = (Vector2)bounds.center - origin;
        float radius = Mathf.Max(bounds.extents.x, bounds.extents.y) + 0.02f;
        // 近い円周から順に探し、復帰直後に足元が壁にめり込む地点は候補から外す。
        foreach (var delta in Offsets)
        {
            Vector2 candidate = origin + delta;
            Vector2 feet = candidate + offset;
            if (!map.CheckMapArea(feet) || !map.CheckMapArea(candidate)) continue;
            int count = Physics2D.OverlapCircleNonAlloc(feet, radius, PhysicsHelpers.colliderHits, Constants.ShipAndAllObjectsMask);
            if (count >= PhysicsHelpers.colliderHits.Length) continue;
            bool blocked = false;
            for (int i = 0; i < count; i++)
            {
                if (PhysicsHelpers.colliderHits[i].isTrigger) continue;
                blocked = true;
                break;
            }
            if (blocked) continue;
            destination = candidate;
            return true;
        }
        destination = default;
        return false;
    }

    private static void Return()
    {
        var player = PlayerControl.LocalPlayer;
        if (root == null || !root.activeInHierarchy || !hitBox.enabled) return;
        if (!CanCheck(HudManager.Instance, player) || !IsOutside(player, out var map))
        {
            root.SetActive(false);
            return;
        }
        if (!TryFindReturnPoint(player, map, out var destination))
        {
            SetReady(false);
            nextSearch = 0;
            return;
        }
        root.SetActive(false);
        player.NetTransform.RpcSnapTo(destination);
    }

    private static bool Create(HudManager hud)
    {
        if (hud.roomTracker == null || hud.roomTracker.text == null) return false;
        var sprite = AssetManager.GetAsset<Sprite>("ReloadVersion");
        if (sprite == null) return false;

        root = new GameObject("SNROutOfBoundsReturn");
        root.layer = hud.gameObject.layer;
        root.SetActive(false);
        root.transform.SetParent(hud.transform, false);
        root.transform.localScale = Vector3.one * 0.35f;
        icon = root.AddComponent<SpriteRenderer>();
        icon.sprite = sprite;
        hitBox = root.AddComponent<CircleCollider2D>();
        hitBox.offset = sprite.bounds.center;
        hitBox.radius = Mathf.Max(sprite.bounds.extents.x, sprite.bounds.extents.y);
        var button = root.AddComponent<PassiveButton>();
        button.Colliders = new Collider2D[] { hitBox };
        button.OnClick = new();
        button.OnClick.AddListener((UnityAction)Return);
        button.OnMouseOut = new();
        button.OnMouseOver = new();

        label = Object.Instantiate(hud.roomTracker.text, root.transform);
        Object.Destroy(label.GetComponent<RoomTracker>());
        label.name = "ReturnLabel";
        label.gameObject.SetActive(true);
        label.enabled = true;
        label.transform.localPosition = new Vector3(0, -1.25f, -1);
        label.transform.localScale = Vector3.one * 2.4f;
        label.alignment = TextAlignmentOptions.Center;
        label.enableWordWrapping = false;
        label.fontSizeMin = 1.2f;
        label.text = ModTranslation.GetString("OutOfBoundsReturn");

        var position = root.AddComponent<AspectPosition>();
        position.Alignment = AspectPosition.EdgeAlignments.Bottom;
        // 部屋名とPING表示の上にラベルが収まる高さ。
        position.DistanceFromEdge = new Vector3(0, 1.35f, -25);
        // 初回表示時に AspectPosition.OnEnable が位置を反映する。
        return true;
    }
}
