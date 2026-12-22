using System.Collections.Generic;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.Modules;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace SuperNewRoles.Patches;

internal static class LobbyAfkView
{
    private static readonly Dictionary<int, GameObject> Effects = new();
    private static readonly List<int> Removed = new();
    private static GameObject button, overlay;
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
        notice = count = null;
        ping = null;
        displayedCount = 0;
    }

    internal static bool CanUseButton()
    {
        var hud = HudManager.Instance;
        return hud != null && hud.UseButton != null && hud.Chat != null && !hud.Chat.IsOpenOrOpening &&
            !HelpMenuObjectManager.IsHelpMenuActive && !ClientOptions.WebhookEditorOpen &&
            Minigame.Instance == null && PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.CanMove &&
            (hud.UseButton.isActiveAndEnabled || hud.PetButton != null && hud.PetButton.isActiveAndEnabled);
    }

    internal static void Update(GameStartManager lobby, HashSet<int> away, bool available, bool active, bool applying)
    {
        UpdateEffects(away);
        var hud = HudManager.Instance;
        if (hud == null || hud.roomTracker == null || hud.roomTracker.text == null) return;
        bool show = available && CanUseButton();
        if (show && button == null) CreateButton(hud);
        if (button != null)
        {
            if (show)
            {
                var anchor = hud.UseButton.isActiveAndEnabled ? hud.UseButton.transform : hud.PetButton.transform;
                button.transform.position = anchor.position + new Vector3(-1.15f, 0, -0.1f);
            }
            button.SetActive(show);
        }

        if ((active || applying) && overlay == null && hud.FullScreen != null)
        {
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
        if (overlay != null)
        {
            overlay.SetActive(active || applying);
            if (active || applying) notice.text = ModTranslation.GetString(applying ? "LobbyAfkPending" : "LobbyAfkNotice");
        }

        bool showCount = AmongUsClient.Instance.AmHost && away.Count > 0 && lobby.StartButton != null;
        if (showCount && count == null)
        {
            count = MakeText(hud, lobby.StartButton.transform.parent, 1.65f);
            ping = Object.FindObjectOfType<PingTracker>();
            count.color = Color.yellow;
            displayedCount = 0;
        }
        if (count != null)
        {
            count.gameObject.SetActive(showCount);
            if (showCount)
            {
                if (displayedCount != away.Count)
                {
                    displayedCount = away.Count;
                    count.text = ModTranslation.GetString("LobbyAfkCount", displayedCount);
                    count.ForceMeshUpdate(true);
                }
                PositionCount(lobby.StartButton.transform.position);
            }
        }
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

    private static void CreateButton(HudManager hud)
    {
        var sprite = AssetManager.GetAsset<Sprite>("AFKButton");
        if (sprite == null) return;
        button = new GameObject("SNRAfkButton");
        button.layer = hud.gameObject.layer;
        button.transform.SetParent(hud.transform, false);
        var icon = button.AddComponent<SpriteRenderer>();
        icon.sprite = sprite;
        float scale = 0.95f / Mathf.Max(sprite.bounds.size.x, sprite.bounds.size.y);
        button.transform.localScale = Vector3.one * scale;
        var hit = button.AddComponent<CircleCollider2D>();
        hit.offset = sprite.bounds.center;
        hit.radius = 0.475f / scale;
        var click = button.AddComponent<PassiveButton>();
        click.Colliders = new Collider2D[] { hit };
        click.OnClick = new();
        click.OnClick.AddListener((UnityAction)LobbyAfk.Click);
        click.OnMouseOver = new();
        click.OnMouseOut = new();
        var label = MakeText(hud, button.transform, 1.6f);
        label.text = "AFK";
        label.transform.localScale = Vector3.one / scale;
        label.transform.localPosition = new Vector3(0, -0.43f / scale, -1);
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
            // 左右反転するコスメの外側で、アニメーションの原点を右上に固定する。
            var anchor = new GameObject("SNRAfkAnchor");
            anchor.transform.SetParent(player.transform, false);
            anchor.transform.localPosition = new Vector3(0.77f, 0.80f, -0.5f);
            anchor.transform.localScale = Vector3.one * 0.34f;
            var effect = Object.Instantiate(effectPrefab, anchor.transform);
            effect.transform.localPosition = Vector3.zero;
            effect.SetActive(true);
            Effects.Add(owner, anchor);
        }
    }
}
