using System.Collections.Generic;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.Modules;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace SuperNewRoles.Patches;

internal static class LobbyAfkView
{
    // 素のクルーの頭の右上に最初の z が来るように、プレイヤー原点から配置する。
    // ハットの大きさや左右反転、歩行アニメーションの描画範囲には追従させない。
    private static readonly Vector3 EffectOffset = new(0.68f, 0.72f, -0.7f);
    private const float EffectScale = 0.34f;
    // CustomCosmeticsLayer のハット1（30）・ハット2（10）より手前、バイザー1（40）より奥。
    private const int EffectSortingOrder = 31;
    private static readonly Dictionary<int, GameObject> Effects = new();
    private static readonly List<int> Removed = new();
    private static GameObject button, overlay;
    private static SpriteRenderer icon;
    private static TextMeshPro buttonLabel;
    private static CircleCollider2D hit;
    private static PassiveButton click;
    private static TextMeshPro notice, count;
    private static PingTracker ping;
    private static GameObject effectPrefab;
    private static int displayedCount;

    internal static void Clear()
    {
        foreach (var effect in Effects.Values) Object.Destroy(effect);
        Effects.Clear();
        Object.Destroy(button);
        Object.Destroy(overlay);
        if (count != null) Object.Destroy(count.gameObject);
        button = overlay = effectPrefab = null;
        icon = null;
        buttonLabel = null;
        hit = null;
        click = null;
        notice = count = null;
        ping = null;
        displayedCount = 0;
    }

    internal static bool CanUseButton()
    {
        var hud = HudManager.Instance;
        return hud != null && hud.Chat != null && hud.Chat.State == ChatControllerState.Closed &&
            !HelpMenuObjectManager.IsHelpMenuActive && !ClientOptions.WebhookEditorOpen &&
            Minigame.Instance == null && PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.CanMove &&
            ButtonAnchor(hud) != null;
    }

    private static Transform ButtonAnchor(HudManager hud)
    {
        if (hud.UseButton != null && hud.UseButton.isActiveAndEnabled) return hud.UseButton.transform;
        return hud.PetButton != null && hud.PetButton.isActiveAndEnabled ? hud.PetButton.transform : null;
    }

    internal static void Update(GameStartManager lobby, HashSet<int> away, LobbyAfk.ButtonState state, LobbyAfk.Status status)
    {
        UpdateEffects(away);
        var hud = HudManager.Instance;
        if (hud == null || hud.roomTracker == null || hud.roomTracker.text == null) return;
        UpdateButton(hud, state);
        UpdateOverlay(hud, status);
        UpdateCount(hud, lobby, away.Count);
    }

    private static void UpdateOverlay(HudManager hud, LobbyAfk.Status status)
    {
        if (status == LobbyAfk.Status.Ready)
        {
            if (overlay != null && overlay.activeSelf) overlay.SetActive(false);
            return;
        }
        if (overlay == null)
        {
            if (hud.FullScreen == null) return;
            overlay = new GameObject("SNRAfkOverlay");
            overlay.transform.SetParent(hud.transform, false);
            overlay.transform.localPosition = new Vector3(0, 0, -40);
            var shade = Object.Instantiate(hud.FullScreen, overlay.transform);
            shade.transform.localPosition = Vector3.zero;
            shade.color = new Color(0, 0, 0, 0.55f);
            shade.gameObject.SetActive(true);
            shade.enabled = true;
            notice = MakeText(hud, overlay.transform, 2.6f);
            notice.richText = true;
        }
        if (!overlay.activeSelf) overlay.SetActive(true);
        notice.text = ModTranslation.GetString(status == LobbyAfk.Status.Applying ? "LobbyAfkPending" : "LobbyAfkNotice");
    }

    private static void UpdateCount(HudManager hud, GameStartManager lobby, int total)
    {
        if (!AmongUsClient.Instance.AmHost || total == 0 || lobby.StartButton == null)
        {
            if (count != null && count.gameObject.activeSelf) count.gameObject.SetActive(false);
            return;
        }
        if (count == null)
        {
            count = MakeText(hud, lobby.StartButton.transform.parent, 1.65f);
            ping = Object.FindObjectOfType<PingTracker>();
            count.color = Color.yellow;
            displayedCount = 0;
        }
        if (!count.gameObject.activeSelf) count.gameObject.SetActive(true);
        if (displayedCount != total)
        {
            displayedCount = total;
            count.text = ModTranslation.GetString("LobbyAfkCount", total);
            count.ForceMeshUpdate(true);
        }
        PositionCount(lobby.StartButton.transform.position);
    }

    private static void PositionCount(Vector3 buttonPosition)
    {
        const float gap = 0.09f;
        // 複製元のピボットに左右されないよう、文字の描画範囲を基準に揃える。
        var target = buttonPosition + new Vector3(0, -0.63f, -1);
        if (ping != null && ping.text != null && ping.text.isActiveAndEnabled)
        {
            var bounds = ping.text.textBounds;
            var bottom = ping.text.transform.TransformPoint(new Vector3(bounds.center.x, bounds.min.y, 0));
            target.x = bottom.x;
            target.y = bottom.y - gap;
        }
        var label = count.textBounds;
        count.transform.position = target - count.transform.TransformVector(new Vector3(label.center.x, label.max.y, 0));
    }

    private static TextMeshPro MakeText(HudManager hud, Transform parent, float size)
    {
        var text = Object.Instantiate(hud.roomTracker.text, parent);
        Object.Destroy(text.GetComponent<RoomTracker>());
        text.transform.localPosition = new Vector3(0, 0, -1);
        text.transform.localScale = Vector3.one;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.enableAutoSizing = false;
        text.fontSize = size;
        text.color = Color.white;
        text.gameObject.SetActive(true);
        text.enabled = true;
        return text;
    }

    private static void UpdateButton(HudManager hud, LobbyAfk.ButtonState state)
    {
        if (state == LobbyAfk.ButtonState.Hidden)
        {
            if (button != null && button.activeSelf) button.SetActive(false);
            return;
        }

        // チャットなどで使用・ペットボタンが両方隠れても、直前の位置を維持する。
        var anchor = ButtonAnchor(hud);
        if (button == null && anchor != null) CreateButton(hud);
        if (button == null) return;
        if (anchor != null) button.transform.position = anchor.position + new Vector3(-1.15f, 0, -0.1f);
        bool available = state == LobbyAfk.ButtonState.Enabled;
        if (hit.enabled != available || click.enabled != available)
        {
            hit.enabled = click.enabled = available;
            icon.color = buttonLabel.color = available ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.6f);
        }
        if (!button.activeSelf) button.SetActive(true);
    }

    private static void CreateButton(HudManager hud)
    {
        var sprite = AssetManager.GetAsset<Sprite>("AFKButton");
        if (sprite == null) return;
        button = new GameObject("SNRAfkButton");
        button.layer = hud.gameObject.layer;
        button.transform.SetParent(hud.transform, false);
        icon = button.AddComponent<SpriteRenderer>();
        icon.sprite = sprite;
        float scale = 0.95f / Mathf.Max(sprite.bounds.size.x, sprite.bounds.size.y);
        button.transform.localScale = Vector3.one * scale;
        hit = button.AddComponent<CircleCollider2D>();
        hit.offset = sprite.bounds.center;
        hit.radius = 0.475f / scale;
        click = button.AddComponent<PassiveButton>();
        click.Colliders = new Collider2D[] { hit };
        click.OnClick = new();
        click.OnClick.AddListener((UnityAction)LobbyAfk.Click);
        click.OnMouseOver = new();
        click.OnMouseOut = new();
        buttonLabel = MakeText(hud, button.transform, 1.6f);
        buttonLabel.text = "AFK";
        buttonLabel.transform.localScale = Vector3.one / scale;
        buttonLabel.transform.localPosition = new Vector3(0, -0.43f / scale, -1);
    }

    private static void UpdateEffects(HashSet<int> away)
    {
        Removed.Clear();
        foreach (var (owner, effect) in Effects)
        {
            if (effect != null && away.Contains(owner)) continue;
            Object.Destroy(effect);
            Removed.Add(owner);
        }
        foreach (int owner in Removed) Effects.Remove(owner);
        if (away.Count == 0) return;
        if (effectPrefab == null) effectPrefab = AssetManager.GetAsset<GameObject>("AFKEffect");
        if (effectPrefab == null) return;
        foreach (int owner in away)
        {
            if (Effects.ContainsKey(owner)) continue;
            var player = AmongUsClient.Instance.GetClient(owner)?.Character;
            if (player == null) continue;
            var anchor = new GameObject("SNRAfkAnchor");
            anchor.transform.SetParent(player.transform, false);
            anchor.transform.localPosition = EffectOffset;
            anchor.transform.localScale = Vector3.one * EffectScale;
            var effect = Object.Instantiate(effectPrefab, anchor.transform);
            effect.transform.localPosition = Vector3.zero;
            foreach (var renderer in effect.GetComponentsInChildren<SpriteRenderer>(true))
                renderer.sortingOrder = EffectSortingOrder;
            effect.SetActive(true);
            Effects.Add(owner, anchor);
        }
    }
}
