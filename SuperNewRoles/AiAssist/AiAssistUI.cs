using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace SuperNewRoles.AiAssist;

[HarmonyPatch(typeof(HudManager), nameof(HudManager.Start))]
public static class AiAssistHudStartPatch
{
    public static void Postfix(HudManager __instance)
    {
        try { AiAssistUI.Create(__instance); }
        catch (Exception e) { Logger.Error("[AiAssist] ボタンを作れませんでした: " + e); }
    }
}

[HarmonyPatch(typeof(HudManager), nameof(HudManager.Update))]
public static class AiAssistHudUpdatePatch
{
    public static void Postfix()
    {
        AiAssistMcp.RunPending();
        AiAssistUI.Update();
    }
}

/// <summary>
/// ロビー右上の「AI」ボタンと、その設定パネル。部屋主・開始前の画面だけで出す。
/// </summary>
public static class AiAssistUI
{
    private const float RefreshInterval = 0.5f;
    private const int MaxLogs = 4;

    public static bool Enabled { get; private set; }
    public static string LastAiMessage = "";
    private static readonly List<string> logs = new();

    private static GameObject button;
    private static SpriteRenderer buttonRenderer;
    private static bool buttonHovered;
    private static GameObject panel;
    private static TextMeshPro bodyText;
    private static TextMeshPro toggleLabel;
    private static float nextRefresh;
    private static string toast = "";
    private static float toastUntil;

    // 絵は一度だけ作って使い回す（シーンが変わっても捨てられないようにする）
    private static Sprite buttonSprite, panelSprite, smallButtonSprite;

    private static readonly Color HoverColor = new(0.8f, 1f, 0.85f);
    private static readonly Color EnabledColor = new(0.75f, 1f, 0.8f);

    public static bool InLobby
    {
        get
        {
            try
            {
                return LobbyBehaviour.Instance != null && AmongUsClient.Instance != null
                    && AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Joined;
            }
            catch { return false; }
        }
    }

    public static void AddLog(string text)
    {
        logs.Add($"{DateTime.Now:HH:mm} {text}");
        if (logs.Count > MaxLogs) logs.RemoveRange(0, logs.Count - MaxLogs);
        nextRefresh = 0f;
    }

    private static string Tr(string key) => ModTranslation.GetString("AiAssist." + key);
    private static string Tr(string key, object arg) => ModTranslation.GetString("AiAssist." + key, arg);

    // ───────── 作る ─────────

    public static void Create(HudManager hud)
    {
        if (buttonSprite == null) buttonSprite = MakeButtonSprite();
        if (panelSprite == null) panelSprite = MakeRoundedSprite(600, 380, 22, new Color32(110, 113, 117, 255), new Color32(24, 26, 28, 245), 6, 100f);
        if (smallButtonSprite == null) smallButtonSprite = MakeRoundedSprite(150, 46, 12, new Color32(140, 143, 147, 255), new Color32(70, 73, 77, 255), 3, 100f);

        // AI ボタン（右上の「？」ボタンの左どなり）
        button = new GameObject("AiAssistButton");
        button.layer = hud.gameObject.layer;
        button.transform.SetParent(hud.transform, false);
        buttonRenderer = button.AddComponent<SpriteRenderer>();
        buttonRenderer.sprite = buttonSprite;
        var aspect = button.AddComponent<AspectPosition>();
        aspect.Alignment = AspectPosition.EdgeAlignments.RightTop;
        aspect.DistanceFromEdge = new Vector3(5.48f, 0.48f, -25f);
        aspect.OnEnable();

        var label = MakeText(button.transform, "AI", 3.4f, new Color32(30, 30, 30, 255), new Vector3(0f, 0.01f, -0.1f), new Vector2(1f, 1f), TextAlignmentOptions.Center);
        label.fontStyle = FontStyles.Bold;

        var collider = button.AddComponent<BoxCollider2D>();
        collider.size = new Vector2(0.85f, 0.85f);
        SetupButton(button, collider, TogglePanel, buttonRenderer, true);
        button.SetActive(false);

        // パネル（画面の真ん中）
        panel = new GameObject("AiAssistPanel");
        panel.layer = hud.gameObject.layer;
        panel.transform.SetParent(hud.transform, false);
        panel.transform.localPosition = new Vector3(0f, 0.25f, -60f);
        panel.AddComponent<SpriteRenderer>().sprite = panelSprite;
        // パネルの後ろをクリックしても下の物が反応しないようにする
        panel.AddComponent<BoxCollider2D>().size = new Vector2(6f, 3.8f);

        bodyText = MakeText(panel.transform, "", 1.45f, Color.white, new Vector3(0f, 0.3f, -0.1f), new Vector2(5.5f, 2.9f), TextAlignmentOptions.TopLeft);
        bodyText.enableWordWrapping = true;
        bodyText.richText = true;

        const float y = -1.45f;
        toggleLabel = MakeSmallButton(panel.transform, Tr("TurnOn"), new Vector3(-2.1f, y, -0.1f), ToggleServer);
        MakeSmallButton(panel.transform, Tr("CopyUrl"), new Vector3(-0.7f, y, -0.1f), CopyUrl);
        MakeSmallButton(panel.transform, Tr("Undo"), new Vector3(0.7f, y, -0.1f), UndoFromPanel);
        MakeSmallButton(panel.transform, Tr("Close"), new Vector3(2.1f, y, -0.1f), () => panel.SetActive(false));
        panel.SetActive(false);
    }

    private static TextMeshPro MakeSmallButton(Transform parent, string text, Vector3 pos, Action onClick)
    {
        var go = new GameObject("AiAssistPanelButton");
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = smallButtonSprite;
        var tmp = MakeText(go.transform, text, 1.4f, Color.white, new Vector3(0f, 0f, -0.1f), new Vector2(1.5f, 0.46f), TextAlignmentOptions.Center);
        var col = go.AddComponent<BoxCollider2D>();
        col.size = new Vector2(1.5f, 0.46f);
        SetupButton(go, col, onClick, sr, false);
        return tmp;
    }

    private static void SetupButton(GameObject go, BoxCollider2D collider, Action onClick, SpriteRenderer hoverTarget, bool isMainButton)
    {
        var pb = go.AddComponent<PassiveButton>();
        pb.Colliders = new Collider2D[] { collider };
        pb.OnClick = new();
        pb.OnMouseOver = new();
        pb.OnMouseOut = new();
        pb.OnClick.AddListener((UnityAction)(() => onClick()));
        pb.OnMouseOver.AddListener((UnityAction)(() =>
        {
            if (isMainButton) buttonHovered = true;
            hoverTarget.color = HoverColor;
        }));
        pb.OnMouseOut.AddListener((UnityAction)(() =>
        {
            if (isMainButton) buttonHovered = false;
            hoverTarget.color = Color.white;
        }));
    }

    private static TextMeshPro MakeText(Transform parent, string text, float size, Color color, Vector3 pos, Vector2 box, TextAlignmentOptions align)
    {
        var go = new GameObject("Text");
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        var tmp = go.AddComponent<TextMeshPro>();
        // 日本語などが出るように、ゲームのタスク欄と同じフォントを使う
        var template = HudManager.Instance?.TaskPanel?.taskText;
        if (template != null)
        {
            tmp.font = template.font;
            tmp.fontSharedMaterial = template.fontSharedMaterial;
        }
        tmp.text = text;
        tmp.fontSize = size;
        tmp.color = color;
        tmp.alignment = align;
        tmp.enableWordWrapping = false;
        tmp.rectTransform.sizeDelta = box;
        return tmp;
    }

    // ───────── 毎フレーム ─────────

    public static void Update()
    {
        if (button == null) return;
        bool show = InLobby && AmongUsClient.Instance.AmHost;
        if (button.activeSelf != show) button.SetActive(show);
        if (!show)
        {
            if (panel != null && panel.activeSelf) panel.SetActive(false);
            return;
        }
        // ボタンの色で状態を見せる（オン＝緑がかる）
        if (!buttonHovered) buttonRenderer.color = Enabled ? EnabledColor : Color.white;

        if (panel.activeSelf && Time.time >= nextRefresh)
        {
            nextRefresh = Time.time + RefreshInterval;
            RefreshPanel();
        }
    }

    private static void RefreshPanel()
    {
        string none = $"<color=#888>{Tr("None")}</color>";
        string state = !Enabled ? $"<color=#aaa>{Tr("Off")}</color>"
            : AiAssistMcp.Running ? $"<color=#6f6>{Tr("On")}</color>"
            : $"<color=#f66>{Tr("ServerFailed")}</color>";
        string last = AiAssistMcp.LastRequestUtc == DateTime.MinValue
            ? Tr("Never")
            : Tr("SecondsAgo", (int)(DateTime.UtcNow - AiAssistMcp.LastRequestUtc).TotalSeconds) + (AiAssistMcp.ClientName != "" ? $"（{Escape(AiAssistMcp.ClientName)}）" : "");
        string msg = string.IsNullOrEmpty(LastAiMessage) ? none : Escape(LastAiMessage.Length > 160 ? LastAiMessage[..160] + "…" : LastAiMessage);

        var sb = new StringBuilder(512);
        sb.Append("<b><size=130%>").Append(Tr("Title")).Append("</size></b>\n");
        sb.Append("<size=85%><color=#ccc>").Append(Tr("Description")).Append("</color></size>\n");
        sb.Append(Tr("State")).Append(": ").Append(state);
        if (Enabled && AiAssistMcp.Running) sb.Append("   ").Append(Tr("Endpoint")).Append(": <color=#8cf>").Append(AiAssistMcp.Url).Append("</color>");
        sb.Append('\n').Append(Tr("LastContact")).Append(": ").Append(last).Append('\n');
        sb.Append("<b>").Append(Tr("AiMessage")).Append("</b>\n<size=90%>").Append(msg).Append("</size>\n");
        sb.Append("<b>").Append(Tr("ChangeLog")).Append("</b>");
        if (AiAssistUndo.HasSnapshot) sb.Append(" <size=80%><color=#fc6>").Append(Tr("Undoable")).Append("</color></size>");
        sb.Append("\n<size=85%>").Append(logs.Count == 0 ? none : Escape(string.Join("\n", logs))).Append("</size>");
        if (!string.IsNullOrEmpty(AiAssistMcp.LastError))
            sb.Append("\n<size=80%><color=#f88>").Append(Tr("Error", Escape(AiAssistMcp.LastError))).Append("</color></size>");
        if (Time.time < toastUntil) sb.Append("\n<color=#ff8>").Append(toast).Append("</color>");

        bodyText.text = sb.ToString();
        toggleLabel.text = Tr(Enabled ? "TurnOff" : "TurnOn");
    }

    private static string Escape(string s) => s.Replace("<", "＜").Replace(">", "＞");

    // ───────── ボタンの動き ─────────

    private static void TogglePanel()
    {
        if (!InLobby || !AmongUsClient.Instance.AmHost) return;
        panel.SetActive(!panel.activeSelf);
        nextRefresh = 0f;
    }

    private static void ToggleServer()
    {
        Enabled = !Enabled;
        if (Enabled)
        {
            AiAssistMcp.Start();
            if (AiAssistMcp.Running)
            {
                GUIUtility.systemCopyBuffer = AiAssistMcp.Url;
                Toast(Tr("Copied"));
            }
            else Toast(Tr("ServerFailedDetail", AiAssistMcp.LastError));
        }
        else
        {
            AiAssistMcp.Stop();
            Toast(Tr("TurnedOff"));
        }
    }

    private static void CopyUrl()
    {
        if (!AiAssistMcp.Running) { Toast(Tr("TurnOnFirst")); return; }
        GUIUtility.systemCopyBuffer = AiAssistMcp.Url;
        Toast(Tr("CopiedShort"));
    }

    private static void UndoFromPanel() => Toast(AiAssistUndo.Restore());

    private static void Toast(string text)
    {
        toast = text;
        toastUntil = Time.time + 6f;
        nextRefresh = 0f;
    }

    // ───────── 絵を作る ─────────

    /// <summary>本来のボタンに合わせた、灰色のふち＋明るい四角の「AI」ボタン</summary>
    private static Sprite MakeButtonSprite()
    {
        const int size = 128;
        var outer = new Color32(92, 96, 100, 255);
        var ring = new Color32(20, 20, 20, 255);
        var inner = new Color32(184, 186, 190, 255);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Color32 c = default;
                if (InRounded(x, y, size, size, 18, 8)) c = inner;
                else if (InRounded(x, y, size, size, 10, 18)) c = ring;
                else if (InRounded(x, y, size, size, 0, 26)) c = outer;
                pixels[y * size + x] = c;
            }
        }
        return ToSprite(pixels, size, size, 150f);
    }

    private static Sprite MakeRoundedSprite(int w, int h, int radius, Color32 border, Color32 fill, int borderWidth, float ppu)
    {
        var pixels = new Color32[w * h];
        int innerRadius = Math.Max(1, radius - borderWidth);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Color32 c = default;
                if (InRounded(x, y, w, h, borderWidth, innerRadius)) c = fill;
                else if (InRounded(x, y, w, h, 0, radius)) c = border;
                pixels[y * w + x] = c;
            }
        }
        return ToSprite(pixels, w, h, ppu);
    }

    private static Sprite ToSprite(Color32[] pixels, int w, int h, float ppu)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        // 1 ピクセルずつ SetPixel するより、まとめて渡すほうがずっと速い
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        tex.hideFlags = HideFlags.HideAndDontSave;
        var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), ppu);
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }

    /// <summary>(x,y) が、外から inset だけ内側の、角の丸い四角の中にあるか</summary>
    private static bool InRounded(int x, int y, int w, int h, int inset, int r)
    {
        int left = inset, right = w - 1 - inset, bottom = inset, top = h - 1 - inset;
        if (x < left || x > right || y < bottom || y > top) return false;
        int dx = x - Math.Clamp(x, left + r, right - r);
        int dy = y - Math.Clamp(y, bottom + r, top - r);
        return dx * dx + dy * dy <= r * r;
    }
}
