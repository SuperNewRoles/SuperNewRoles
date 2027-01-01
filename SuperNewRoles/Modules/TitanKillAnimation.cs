using SuperNewRoles.CustomObject;
using SuperNewRoles.Roles.Ability;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.Modules;

/// <summary>踏み潰された本人と、賢者に反射されたタイタン本人のキルカットイン。</summary>
internal sealed class TitanKillAnimation : ICustomKillAnimation
{
    private const float Impact = 0.27f;
    private const float ShieldStart = Impact - 0.08f;
    private const float LegHeight = 3.1f;
    // 折れたすねが横を向いても、不透明な部分だけで横長の画面の端まで届かせる。
    private const float ShinStretch = 16f;
    private const float Break = Impact + 0.22f;
    private const float LiftStart = Impact + 0.40f;
    private const float LiftEnd = LiftStart + 0.25f;
    private const float FlattenedHold = 0.25f;
    private const float AfterBreak = 1.12f;
    private const float Floor = -0.8f;
    private readonly int _colorId;
    private readonly PlayerControl _guard;
    private readonly bool _reflected;
    private Transform _actor;
    private Transform _foot;
    private Transform _shin;
    private RoleEffectAnimation _shield;
    private SpriteRenderer _flash;
    private SpriteRenderer _crack;
    private float _time;
    public bool PlayDefaultStinger => false;

    public TitanKillAnimation(ExPlayerControl titan, ExPlayerControl guard = null)
    {
        _colorId = titan.TryGetAbility<TitanAbility>(out var ability) ? ability.FootColorId : 6;
        _guard = guard?.Player;
        _reflected = _guard != null;
    }

    public static void ShowStomp(ExPlayerControl titan, ExPlayerControl victim)
    {
        if (MeetingHud.Instance != null) return;
        var animation = new TitanKillAnimation(titan);
        // 死体生成・幽霊への切り替えとカットインの生成を同じフレームに集中させない。
        new LateTask(() =>
        {
            var overlay = HudManager.Instance?.KillOverlay;
            if (overlay == null || MeetingHud.Instance != null || victim.Player == null || !victim.IsDead()) return;
            CustomKillAnimationManager.SetCurrentCustomKillAnimation(animation);
            overlay.ShowKillAnimation(victim.Data, victim.Data);
        }, 0f, "TitanStompOverlay", log: false);
    }

    public void Initialize(OverlayKillAnimation overlay, KillOverlayInitData initData)
    {
        // 本体が選ぶキル演出ごとに開始位置が違うため、共通の KillOverlay の中央に揃える。
        var root = overlay.transform;
        root.localPosition = new Vector3(0f, 0f, root.localPosition.z);
        _actor = new GameObject("TitanVictim").transform;
        _actor.SetParent(root, false);
        var player = Object.Instantiate(HudManager.Instance.IntroPrefab.PlayerPrefab, _actor);
        player.gameObject.SetActive(true);
        player.UpdateFromEitherPlayerDataOrCache((_guard != null ? _guard : PlayerControl.LocalPlayer).Data,
            PlayerOutfitType.Default, PlayerMaterial.MaskType.None, false);
        player.cosmetics.showColorBlindText = false;
        player.cosmetics.isNameVisible = false;
        player.cosmetics.UpdateNameVisibility();
        // 帽子やバイザーの大きさに左右されず、立っている体の中心を基準にする。
        player.transform.localScale = Vector3.one;
        player.transform.localPosition -= _actor.InverseTransformPoint(player.cosmetics.currentBodySprite.BodySprite.bounds.center);
        foreach (var renderer in player.GetComponentsInChildren<SpriteRenderer>(true))
            renderer.gameObject.layer = 5;

        _flash = AddSprite(root, AssetManager.GetAsset<Sprite>(_reflected ? "TitanParry.png" : "TitanImpact.png"), 40);
        _flash.enabled = false;
        var leg = TitanFoot.GetFadedLegSprite();
        if (_reflected)
        {
            _foot = AddLeg(root, SplitLeg(leg, upper: false));
            _shin = AddLeg(root, SplitLeg(leg, upper: true));
            _crack = AddSprite(root, AssetManager.GetAsset<Sprite>("TitanFracture.png"), 35);
            _crack.enabled = false;
            _shield = Object.Instantiate(RoleManager.Instance.protectAnim, root);
            _shield.gameObject.SetActive(false);
        }
        else
        {
            _foot = AddLeg(root, leg);
            var renderer = _foot.GetComponent<SpriteRenderer>();
            renderer.drawMode = SpriteDrawMode.Sliced;
            renderer.size = new Vector2(2f, LegHeight);
        }
        Draw(0f);
    }

    private void ShowShield()
    {
        // 守護天使のガード音と円形バリアを使い、横からの攻撃用の出だしだけ飛ばす。
        _shield.gameObject.SetActive(true);
        _shield.SetMaskLayerBasedOnWhoShouldSee(true);
        _shield.Play(_guard, null, false, RoleEffectAnimation.SoundType.Global);
        _shield.Animator.SetTime(0.30f);
        _shield.gameObject.layer = 5;
        _shield.Renderer.sortingOrder = 20;
        _shield.transform.localPosition = new Vector3(-0.12f, 0.01f, -0.2f);
    }

    private static SpriteRenderer AddSprite(Transform parent, Sprite sprite, int order)
    {
        var obj = new GameObject(sprite.name) { layer = 5 };
        obj.transform.SetParent(parent, false);
        var renderer = obj.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.sortingOrder = order;
        return renderer;
    }

    private Transform AddLeg(Transform parent, Sprite sprite)
    {
        var renderer = AddSprite(parent, sprite, 30);
        renderer.name = "TitanLeg";
        renderer.sharedMaterial = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
        PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(renderer, false);
        PlayerMaterial.SetColors(_colorId, renderer);
        return renderer.transform;
    }

    // マップで生成済みの脚を、亀裂に沿った上下のメッシュで共有する。テクスチャの再読込は不要。
    private static Sprite _upper, _lower;
    private static Sprite SplitLeg(Sprite leg, bool upper)
    {
        ref var cached = ref (upper ? ref _upper : ref _lower);
        if (cached != null) return cached;
        var texture = leg.texture;
        cached = Sprite.Create(texture, leg.rect, new Vector2(0.5f, 0.375f), leg.pixelsPerUnit, 0, SpriteMeshType.FullRect);
        Vector2[] seam = [new(0, 192), new(94, 222), new(154, 169), new(221, 247),
            new(291, 161), new(366, 210), new(429, 176), new(512, 213)];
        var vertices = new Vector2[seam.Length * 2];
        var indices = new ushort[(seam.Length - 1) * 6];
        for (int i = 0; i < seam.Length; i++)
        {
            int v = i * 2;
            var edge = new Vector2(seam[i].x, upper ? 512 : 0);
            // すねだけを縦に伸ばしても、足首と接する亀裂の形は変えない。
            var joint = seam[i];
            if (upper) joint.y = 192f + (joint.y - 192f) / ShinStretch;
            vertices[v] = (upper ? joint : edge) * (texture.width / 512f);
            vertices[v + 1] = (upper ? edge : joint) * (texture.width / 512f);
            if (i == seam.Length - 1) break;
            int j = i * 6;
            indices[j] = (ushort)v;
            indices[j + 1] = indices[j + 3] = (ushort)(v + 1);
            indices[j + 2] = indices[j + 5] = (ushort)(v + 2);
            indices[j + 4] = (ushort)(v + 3);
        }
        cached.OverrideGeometry(vertices, indices);
        cached.hideFlags = HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
        return cached;
    }

    public bool FixedUpdate()
    {
        if (_foot == null || _actor == null) return false;
        float previous = _time;
        _time += Time.deltaTime;
        if (_shield != null && _guard != null && previous < ShieldStart && _time >= ShieldStart)
            ShowShield();
        if (!_reflected && previous < Impact && _time >= Impact && Constants.ShouldPlaySfx())
        {
            var sound = AssetManager.GetAsset<AudioClip>(TitanFoot.StompSound);
            if (sound != null) SoundManager.Instance.PlaySound(sound, false, 0.72f);
        }
        Draw(_time);
        return _time < (_reflected ? Break + AfterBreak : LiftEnd + FlattenedHold);
    }

    private void Draw(float time)
    {
        float fall = Mathf.InverseLerp(0.04f, Impact, time);
        float age = Mathf.Max(0f, time - Impact);
        float kick = Mathf.Sin(age * 43f) * Mathf.Exp(-age * 12f);
        float ground = _reflected ? 1.16f : Floor + 0.11f;
        float sole = Mathf.Lerp(3.08f, ground, fall * fall);
        float squash = _reflected ? 0f : Mathf.InverseLerp(Floor + 1.6f, ground, sole);
        float height = 0.8f - 0.72f * squash;
        float shake = 0.09f * kick;
        _actor.localPosition = new Vector3(shake, Floor + height, 0f);
        _actor.localScale = new Vector3(0.8f + 0.62f * squash, height, 1f);
        _actor.localEulerAngles = new Vector3(0f, 0f, 8f * Mathf.Sin(fall * Mathf.PI));
        float width = (_reflected ? 1.36f : 1.78f) + kick * 0.23f;
        float scaleY = (_reflected ? 1.32f : 1.8f) - kick * 0.32f;
        _foot.localScale = new Vector3(width, scaleY, 1f);
        // 最後に脚を持ち上げ、踏み潰された姿を一瞬見せる。
        float lift = _reflected ? 0f : Mathf.SmoothStep(0f, 4.2f, Mathf.InverseLerp(LiftStart, LiftEnd, time));
        _foot.localPosition = new Vector3(shake, sole + lift + scaleY * (_reflected ? 0.75f : LegHeight), -0.3f);
        if (_reflected) DrawFracture(time, width, scaleY);

        float flash = Mathf.Clamp01(age / 0.24f);
        _flash.enabled = flash > 0f && flash < 1f;
        if (!_flash.enabled) return;
        _flash.transform.localPosition = new Vector3(0f, ground, -0.5f);
        _flash.transform.localScale = new Vector3(1f + 1.4f * flash, 1.05f - 0.54f * flash, 1f);
        _flash.color = new Color(1f, 1f, 1f, 1f - flash * flash);
    }

    private void DrawFracture(float time, float width, float height)
    {
        var joint = _foot.localPosition;
        if (_shield != null && time >= ShieldStart && time < Impact + 0.1f)
            _shield.transform.localScale = Vector3.one * Mathf.SmoothStep(0.55f, 0.92f, Mathf.InverseLerp(ShieldStart, Impact, time));
        _shin.localScale = new Vector3(width, height * ShinStretch, 1f);
        _shin.localPosition = joint;
        _crack.enabled = time >= Impact && time < Break;
        if (_crack.enabled)
        {
            _crack.transform.localPosition = joint + new Vector3(0f, -height / 16f, -0.1f);
            _crack.transform.localScale = new Vector3(width, height, 1f);
        }
        float t = time - Break;
        if (t <= 0f) return;
        _foot.localPosition = joint + new Vector3(-5.2f * t, 2.3f * t - 13f * t * t, 0f);
        _foot.localEulerAngles = new Vector3(0f, 0f, -305f * t);
        _shin.localPosition = joint + new Vector3(4.5f * t, 5.5f * t - 9f * t * t, 0f);
        _shin.localEulerAngles = new Vector3(0f, 0f, -175f * t);
    }
}
