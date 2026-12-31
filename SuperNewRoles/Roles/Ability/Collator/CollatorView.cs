using System;
using System.Collections.Generic;
using SuperNewRoles.Modules;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.Roles.Ability;

internal sealed class CollatorView(CollatorSamples samples, Action<byte> select)
{
    private const float HoldSeconds = 0.4f;
    private readonly List<(SpriteRenderer Glass, SpriteRenderer Liquid)> tubes = new();
    private readonly Dictionary<byte, SpriteRenderer> buttons = new();
    private GameObject root;
    private TextMeshPro tooltip;
    private TextMeshPro remaining;
    private Sprite empty;
    private Sprite filled;
    private int bouncing = -1;
    private float bounceStart;
    private int finger = -1;
    private int pressed = -1;
    private float pressedAt;
    private bool buttonsVisible;
    private byte? displayedSelection;
    private (float Width, float Height, bool Meeting) layout;
    private float step;
    private const int TaskColumns = 8;
    private const float TaskTubeSize = 0.615f;
    private const float RowHeight = 0.72f;

    internal static bool CanInteract => MeetingHud.Instance != null &&
        MeetingHud.Instance.state is (MeetingHud.MeetingStates.Discussion or MeetingHud.MeetingStates.NotVoted or MeetingHud.MeetingStates.Voted) &&
        !ExileController.Instance && HudManager.Instance?.Chat != null && !HudManager.Instance.Chat.IsOpenOrOpening &&
        ExPlayerControl.LocalPlayer?.GetAbility<GuesserAbility>()?.IsRoleSelectionOpen != true;

    private void Create(HudManager hud)
    {
        tubes.Clear();
        layout = default;
        root = new GameObject("CollatorTubes") { layer = hud.gameObject.layer };
        root.transform.SetParent(hud.transform, false);
        empty = AssetManager.GetAsset<Sprite>("CollatorEmptyTestTube.png");
        filled = AssetManager.GetAsset<Sprite>("CollatorUsedTestTube.png");
        var liquid = AssetManager.GetAsset<Sprite>("CollatorSample.png");
        for (int i = 0; i < samples.Capacity; i++)
        {
            var glass = MakeRenderer("Tube", root.transform, empty);
            var sample = MakeRenderer("Sample", glass.transform, liquid);
            sample.transform.localPosition = new(0, 0, -0.01f);
            sample.sortingOrder = glass.sortingOrder + 1;
            sample.sharedMaterial = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(sample, false);
            tubes.Add((glass, sample));
        }
        tooltip = CreateTooltip(hud);
        Refresh();
    }

    private static SpriteRenderer MakeRenderer(string name, Transform parent, Sprite sprite)
    {
        var obj = new GameObject(name) { layer = parent.gameObject.layer };
        obj.transform.SetParent(parent, false);
        var renderer = obj.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        return renderer;
    }

    private TextMeshPro CreateTooltip(HudManager hud)
    {
        var label = Object.Instantiate(hud.TaskPanel.taskText, root.transform);
        label.gameObject.name = "SampleName";
        label.richText = false;
        label.transform.localScale = Vector3.one;
        label.alignment = TextAlignmentOptions.Center;
        label.enableWordWrapping = false;
        label.enableAutoSizing = false;
        label.fontSize = 1.5f;
        label.color = Color.white;
        label.enabled = true;
        label.gameObject.SetActive(false);
        return label;
    }

    public void OpenMeeting()
    {
        DestroyMeetingUI();
        remaining = Object.Instantiate(HudManager.Instance.KillButton.cooldownTimerText, MeetingHud.Instance.transform);
        remaining.gameObject.name = "CollatorChecksLeft";
        remaining.enableWordWrapping = false;
        remaining.alignment = TextAlignmentOptions.Left;
        remaining.transform.localScale = Vector3.one * 0.5f;
        // ゲッサーを兼ねる場合だけ残り発数の下にずらす。
        bool hasGuesser = ExPlayerControl.LocalPlayer.HasAbility<GuesserAbility>();
        remaining.transform.localPosition = new(-3.58f, hasGuesser ? 2.01f : 2.27f, -10f);
        remaining.gameObject.SetActive(true);
        if (samples.CanCompare) CreateVerificationButtons();
        Refresh();
    }

    private void CreateVerificationButtons()
    {
        // 死亡済みの投票欄も対象。投票欄がない切断者は試験管から選択する。
        foreach (var area in MeetingHud.Instance.playerStates)
        {
            if (area == null || area.Buttons == null) continue;
            byte id = area.PlayerId;
            if (!samples.HasSample(id) || buttons.ContainsKey(id)) continue;
            var template = area.Buttons.transform.Find("CancelButton");
            if (template == null) continue;
            var obj = Object.Instantiate(template.gameObject, area.transform);
            obj.name = "CollatorVerification";
            // モディファイアのゲッサーが使う左側のボタンと重ねない。
            obj.transform.localPosition = new(1.04f, 0.03f, -1.3f);
            var sprite = obj.GetComponent<SpriteRenderer>();
            sprite.sprite = AssetManager.GetAsset<Sprite>("CollatorButtonVerification.png");
            // 元の CancelButton とは画像の単位サイズが異なる。判定範囲も表示に合わせる。
            if (sprite.sprite != null)
            {
                var size = sprite.sprite.bounds.size;
                float scale = 0.45f / Mathf.Max(size.x, size.y);
                obj.transform.localScale = new(scale, scale, 1f);
                var collider = obj.GetComponent<BoxCollider2D>();
                if (collider != null) collider.size = size;
            }
            var button = obj.GetComponent<PassiveButton>();
            button.OnClick = new();
            button.OnClick.AddListener((Action)(() => select(id)));
            buttons.Add(id, sprite);
        }
    }

    public void CloseMeeting()
    {
        DestroyMeetingUI();
        Refresh();
    }

    private void DestroyMeetingUI()
    {
        if (remaining != null)
        {
            remaining.gameObject.SetActive(false);
            Object.Destroy(remaining.gameObject);
            remaining = null;
        }
        foreach (var sprite in buttons.Values)
        {
            if (sprite == null) continue;
            sprite.gameObject.SetActive(false);
            Object.Destroy(sprite.gameObject);
        }
        buttons.Clear();
        buttonsVisible = false;
    }

    public void Refresh(bool animateLast = false)
    {
        // 照合で左詰めされた後、押下中の指で別の人を選択しない。
        finger = pressed = -1;
        displayedSelection = samples.Selected;
        buttonsVisible = samples.CanCompare && CanInteract;
        foreach (var (id, sprite) in buttons)
        {
            if (sprite == null) continue;
            sprite.gameObject.SetActive(buttonsVisible && samples.HasSample(id));
            sprite.color = id == samples.Selected ? Color.yellow : Color.white;
        }
        if (remaining != null)
            remaining.text = ModTranslation.GetString("CollatorRemaining", samples.Remaining, samples.GameRemaining);
        if (root == null) return;
        tooltip.gameObject.SetActive(false);
        for (int i = 0; i < tubes.Count; i++)
        {
            var (glass, liquid) = tubes[i];
            var sample = i < samples.Tubes.Count ? samples.Tubes[i] : null;
            glass.sprite = sample == null ? empty : filled;
            glass.color = sample != null && sample.Id == samples.Selected ? Color.yellow : Color.white;
            liquid.enabled = sample != null;
            if (sample != null) PlayerMaterial.SetColors(sample.ColorId, liquid);
        }
        if (bouncing >= 0) layout = default;
        bouncing = animateLast ? samples.Tubes.Count - 1 : -1;
        bounceStart = Time.unscaledTime;
    }

    public void Hide()
    {
        if (root != null && root.activeSelf) root.SetActive(false);
        if (remaining != null && remaining.gameObject.activeSelf) remaining.gameObject.SetActive(false);
        if (buttonsVisible)
        {
            foreach (var button in buttons.Values)
                if (button != null) button.gameObject.SetActive(false);
            buttonsVisible = false;
        }
        finger = pressed = -1;
    }

    public void Update(bool taskHudVisible)
    {
        var hud = HudManager.Instance;
        bool meeting = samples.InMeeting;
        if (hud == null || hud.UICamera == null || ExileController.Instance ||
            (meeting ? !CanInteract : !taskHudVisible || MeetingHud.Instance))
        {
            Hide();
            return;
        }
        if (root == null) Create(hud);
        if (!root.activeSelf) root.SetActive(true);
        if (remaining != null && !remaining.gameObject.activeSelf) remaining.gameObject.SetActive(true);
        if (displayedSelection != samples.Selected || (meeting && !buttonsVisible && samples.CanCompare))
            Refresh();

        var camera = hud.UICamera;
        UpdateLayout(camera);
        int index = samples.Tubes.Count == 0 ? -1 : Application.isMobilePlatform
            ? HandleTouch(camera)
            : HitTest(camera, Input.mousePosition);
        if (tooltip.gameObject.activeSelf != (index >= 0)) tooltip.gameObject.SetActive(index >= 0);
        if (index < 0) return;
        ShowName(index);
        if (meeting && !Application.isMobilePlatform && Input.GetMouseButtonDown(0)) select(samples.Tubes[index].Id);
    }

    private void UpdateLayout(Camera camera)
    {
        float halfHeight = camera.orthographicSize;
        float halfWidth = halfHeight * camera.aspect;
        bool meeting = samples.InMeeting;
        if (layout != (halfWidth, halfHeight, meeting))
            Arrange(halfWidth, halfHeight, meeting);
        if (bouncing < 0) return;
        float progress = Mathf.Clamp01((Time.unscaledTime - bounceStart) / 0.15f);
        var tube = tubes[bouncing].Glass.transform;
        var position = tube.localPosition;
        position.y = bouncing / TaskColumns * RowHeight + Mathf.Sin(progress * Mathf.PI) * 0.10f;
        tube.localPosition = position;
        if (progress >= 1f) bouncing = -1;
    }

    private void Arrange(float halfWidth, float halfHeight, bool meeting)
    {
        layout = (halfWidth, halfHeight, meeting);
        // 会議中はスキップとタイマーの間に配置し、下端の Ping 表示を避ける。
        float span = Mathf.Min(3.9f, halfWidth * 0.8f);
        step = meeting ? Mathf.Min(0.36f, span / tubes.Count) : 0.28f;
        int columns = meeting ? tubes.Count : TaskColumns;
        float center = (columns - 1) * step / 2;
        float left = meeting ? -center - 0.2f : -halfWidth + 0.32f;
        root.transform.localPosition = new(left, -halfHeight + (meeting ? 0.78f : 0.5f), meeting ? -40f : -5f);
        // 試験管の正方形スプライトには左右に透明な余白がある。
        float size = meeting ? Mathf.Min(step * 1.32f, 0.42f) : TaskTubeSize;
        float scale = empty == null ? 1f : size / empty.bounds.size.y;
        for (int i = 0; i < tubes.Count; i++)
        {
            var t = tubes[i].Glass.transform;
            t.localPosition = new(i % columns * step, i / columns * RowHeight, 0);
            t.localScale = Vector3.one * scale;
        }
    }

    private int HitTest(Camera camera, Vector2 screen)
    {
        Vector3 point = root.transform.InverseTransformPoint(camera.ScreenToWorldPoint(screen));
        // 採取演出で動くスプライトとは独立に、配置時の行と列から判定する。
        bool meeting = samples.InMeeting;
        int row = meeting ? 0 : Mathf.RoundToInt(point.y / RowHeight);
        float dy = point.y - row * RowHeight;
        if (row < 0 || Mathf.Abs(dy) > (meeting ? 0.21f : TaskTubeSize / 2)) return -1;

        // 傾きを補正し、隣り合う列の境界は右側の試験管だけに割り当てる。
        float x = meeting ? point.x : point.x - dy * 0.55f;
        int column = Mathf.FloorToInt(x / step + 0.5f);
        int columns = meeting ? tubes.Count : TaskColumns;
        if (column < 0 || column >= columns) return -1;
        int index = row * columns + column;
        return index < samples.Tubes.Count ? index : -1;
    }

    private void ShowName(int index)
    {
        tooltip.text = samples.Tubes[index].Name;
        var pos = tubes[index].Glass.transform.localPosition;
        if (!samples.InMeeting)
        {
            pos.x = Mathf.Max(pos.x, 0.7f);
            pos.y = Mathf.Max(pos.y, (tubes.Count - 1) / TaskColumns * RowHeight);
        }
        tooltip.transform.localPosition = pos + new Vector3(0, samples.InMeeting ? 0.34f : 0.46f, -0.1f);
    }

    private int HandleTouch(Camera camera)
    {
        for (int i = 0; i < Input.touchCount; i++)
        {
            var touch = Input.GetTouch(i);
            if (finger == -1 && touch.phase == TouchPhase.Began)
            {
                pressed = HitTest(camera, touch.position);
                if (pressed < 0) continue;
                finger = touch.fingerId;
                pressedAt = Time.unscaledTime;
            }
            if (touch.fingerId != finger) continue;
            if (touch.phase == TouchPhase.Canceled || HitTest(camera, touch.position) != pressed)
                break;
            bool held = Time.unscaledTime - pressedAt >= HoldSeconds;
            if (touch.phase == TouchPhase.Ended)
            {
                if (samples.InMeeting && !held) select(samples.Tubes[pressed].Id);
                break;
            }
            return held ? pressed : -1;
        }
        finger = pressed = -1;
        return -1;
    }

    public void Dispose()
    {
        Hide();
        if (root != null) Object.Destroy(root);
        root = null;
        tubes.Clear();
        DestroyMeetingUI();
    }
}
