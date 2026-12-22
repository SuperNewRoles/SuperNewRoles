using InnerNet;
using SuperNewRoles.CustomOptions.Categories;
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
    private const float CheckInterval = 0.15f;
    private const float ShowDelaySeconds = 3f;
    private const int Rings = 6;
    private const int Directions = 16;
    private const int CandidatesPerFrame = 4;
    private static readonly Vector2[] Offsets = CreateOffsets();
    private static GameObject root;
    private static SpriteRenderer icon;
    private static TextMeshPro label;
    private static CircleCollider2D hitBox;
    private static HudManager outsideHud;
    private static PlayerControl outsidePlayer;
    private static float showAt;
    private static float nextCheck;
    private static float nextSearch;
    private static Vector2 lastSearchPosition;
    private static int searchIndex;
    private static Vector2 destination;

    internal static void Update(HudManager hud)
    {
        float now = Time.unscaledTime;
        if (searchIndex == 0 && now < nextCheck) return;
        var player = PlayerControl.LocalPlayer;
        if (root != null && (hud == null || root.transform.parent != hud.transform))
        {
            Hide();
            Object.Destroy(root);
            root = null;
        }
        else if (showAt > 0 && (outsideHud != hud || outsidePlayer != player))
        {
            Hide();
        }
        bool checkOutside = now >= nextCheck || root == null || !root.activeSelf;
        if (checkOutside) nextCheck = now + CheckInterval;
        if (!CanCheck(hud, player))
        {
            Hide();
            return;
        }
        var map = MapData.GetCurrentMapData();
        if (map == null || (checkOutside && !IsOutside(player, map)))
        {
            Hide();
            return;
        }

        if (!CanShowAfterDelay(hud, player, now)) return;

        if (root == null && !Create(hud))
        {
            nextCheck = now + 1f;
            return;
        }

        UpdateDestination(player, map, now);
    }

    private static bool CanShowAfterDelay(HudManager hud, PlayerControl player, float now)
    {
        // 境界付近で一時的に場外と判定されても、待機中はボタン生成・復帰先探索を行わない。
        if (showAt == 0)
        {
            outsideHud = hud;
            outsidePlayer = player;
            showAt = now + ShowDelaySeconds;
        }
        if (now >= showAt) return true;
        nextCheck = Mathf.Min(nextCheck, showAt);
        return false;
    }

    private static void UpdateDestination(PlayerControl player, MapData map, float now)
    {
        Vector2 origin = player.transform.position;
        int budget = CandidatesPerFrame;
        if (!root.activeSelf)
        {
            searchIndex = 0;
            SetReady(false);
            root.SetActive(true);
        }
        else if (searchIndex == 0)
        {
            if (now < nextSearch && origin == lastSearchPosition) return;
            if (hitBox.enabled)
            {
                // 移動に合わせて前回の復帰方向を再検証し、元の位置に引き戻さない。
                budget--;
                var shifted = origin + (destination - lastSearchPosition);
                if (IsSafe(player, map, shifted))
                {
                    destination = shifted;
                    lastSearchPosition = origin;
                    nextSearch = now + 0.6f;
                    return;
                }
                SetReady(false);
            }
        }

        // 移動中も探索を先頭に戻さず、各フレームの現在位置から候補を調べる。
        int end = Mathf.Min(searchIndex + budget, Offsets.Length);
        while (searchIndex < end)
        {
            var candidate = origin + Offsets[searchIndex++];
            if (!IsSafe(player, map, candidate)) continue;
            destination = candidate;
            SetReady(true);
            break;
        }
        if (hitBox.enabled || searchIndex == Offsets.Length)
        {
            searchIndex = 0;
            lastSearchPosition = origin;
            nextSearch = now + 0.6f;
        }
    }

    private static void Hide()
    {
        outsideHud = null;
        outsidePlayer = null;
        showAt = 0;
        searchIndex = 0;
        if (root != null && root.activeSelf) root.SetActive(false);
    }

    private static void SetReady(bool ready)
    {
        hitBox.enabled = ready;
        icon.color = label.color = ready ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.6f);
    }

    private static bool CanCheck(HudManager hud, PlayerControl player) =>
        GeneralSettingOptions.EnableOutOfBoundsReturn && hud != null && AmongUsClient.Instance != null &&
        AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started &&
        ShipStatus.Instance != null && !hud.IsIntroDisplayed &&
        MeetingHud.Instance == null && ExileController.Instance == null && Minigame.Instance == null &&
        (hud.UseButton != null && hud.UseButton.isActiveAndEnabled ||
         hud.PetButton != null && hud.PetButton.isActiveAndEnabled) &&
        player != null && player.Data != null && !player.Data.IsDead && !player.Data.Disconnected &&
        !player.inVent && !player.walkingToVent && !player.onLadder && !player.inMovingPlat && player.CanMove &&
        player.NetTransform != null && player.NetTransform.enabled &&
        player.Collider != null && player.Collider.enabled;

    private static bool IsOutside(PlayerControl player, MapData map)
    {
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

    private static bool IsSafe(PlayerControl player, MapData map, Vector2 candidate)
    {
        Vector2 origin = player.transform.position;
        if ((candidate - origin).sqrMagnitude > ReturnRadius * ReturnRadius + 0.0001f) return false;
        var bounds = player.Collider.bounds;
        Vector2 offset = (Vector2)bounds.center - origin;
        float radius = Mathf.Max(bounds.extents.x, bounds.extents.y) + 0.02f;
        Vector2 feet = candidate + offset;
        if (!map.CheckMapArea(feet) || !map.CheckMapArea(candidate)) return false;
        int count = Physics2D.OverlapCircleNonAlloc(feet, radius, PhysicsHelpers.colliderHits, Constants.ShipAndAllObjectsMask);
        if (count >= PhysicsHelpers.colliderHits.Length) return false;
        for (int i = 0; i < count; i++)
            if (!PhysicsHelpers.colliderHits[i].isTrigger) return false;
        return true;
    }

    private static void Return()
    {
        var player = PlayerControl.LocalPlayer;
        if (root == null || !root.activeInHierarchy || !hitBox.enabled) return;
        var map = MapData.GetCurrentMapData();
        if (!CanCheck(HudManager.Instance, player) || !IsOutside(player, map))
        {
            Hide();
            return;
        }
        if (!IsSafe(player, map, destination))
        {
            SetReady(false);
            nextSearch = 0;
            return;
        }
        Hide();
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
        label.transform.localScale = Vector3.one * 2.4f;
        label.alignment = TextAlignmentOptions.Center;
        label.enableWordWrapping = false;
        label.fontSizeMin = 1.2f;
        label.text = ModTranslation.GetString("OutOfBoundsReturn");

        var position = root.AddComponent<AspectPosition>();
        position.Alignment = AspectPosition.EdgeAlignments.Bottom;
        // ラベルの高さは維持し、アイコン下端を文字の上端に少し重ねる。
        label.ForceMeshUpdate(true);
        float labelTop = label.textBounds.max.y * label.transform.localScale.y;
        float labelY = sprite.bounds.min.y - labelTop + 0.08f;
        label.transform.localPosition = new Vector3(0, labelY, -1);
        const float labelDistanceFromBottom = 0.9125f;
        position.DistanceFromEdge = new Vector3(0, labelDistanceFromBottom - labelY * root.transform.localScale.y, -25);
        // 初回表示時に AspectPosition.OnEnable が位置を反映する。
        return true;
    }
}
