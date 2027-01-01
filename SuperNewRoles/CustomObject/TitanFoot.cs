using System;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.CustomObject;

/// <summary>着弾を0秒として、描画・判定・復帰で同じ時刻を使う。</summary>
internal readonly record struct TitanStompFrame(float SinceLanding)
{
    private const float FallDuration = 0.2f;
    private const float HoldDuration = 0.7f;
    private const float RetractDuration = 0.35f;
    private const float ReturnStart = 0.5f;
    private const float ReturnEnd = 0.9f;

    // 待ち時間0秒や通信遅延の大きな端末でも、落下する動きだけは残す。
    public static float LandingDelay(float delay, float latency) => Math.Max(FallDuration, delay - latency);
    public bool ShouldReturn => SinceLanding >= ReturnStart;
    public bool CameraReturned => SinceLanding >= ReturnEnd;
    public float CameraProgress
    {
        get
        {
            float t = Math.Clamp((SinceLanding - ReturnStart) / (ReturnEnd - ReturnStart), 0f, 1f);
            return t * (2f - t);
        }
    }

    // 元の視点に着いてから、足が消えるまでの最後の0.15秒で自分と影を同時に戻す。
    public float ViewOpacity
    {
        get
        {
            float t = Math.Clamp((SinceLanding - ReturnEnd) / (HoldDuration + RetractDuration - ReturnEnd), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
    public bool Finished => SinceLanding >= HoldDuration + RetractDuration;
    public bool CanCrush => SinceLanding >= 0f && !Finished;
    public float Retract => Math.Clamp((SinceLanding - HoldDuration) / RetractDuration, 0f, 1f);
    public float Length
    {
        get
        {
            if (SinceLanding >= 0f) return 1f - Retract * Retract;
            float fall = Math.Max(0f, 1f + SinceLanding / FallDuration);
            return fall * fall;
        }
    }
}

/// <summary>タイタンの足と影。能力側で着弾の判定と同じフレームに更新する。</summary>
internal sealed class TitanFoot
{
    private const string LegSprite = "titan_leg.png";
    private const string ShadowSprite = "titan_leg_shadow.png";
    internal const string StompSound = "TitanSE.wav";
    private const string RumbleSound = "TitanRumble.wav";
    // 影の画像は縁がぼけているため、見た目の縁が着弾範囲と揃うように補正する。
    private const float ShadowVisibleEdge = 0.9f;
    // 足の上側をぼかす長さ(着弾範囲の高さに対する割合)
    private const float FadeRatio = 0.34f;

    private const float FootDepth = -4.5f;
    private const float ShadowDepthOffset = 0.05f;
    private const float FootHeight = 2.4f;
    private const float FootOffsetY = 0.2f;
    // 影の画像自体が半透明なので、最も濃いときは画像そのままの濃さにする。
    private const float MinShadowAlpha = 0.5f;
    private const float MaxShadowAlpha = 1f;

    private static Sprite _fadedLegSprite;

    private readonly GameObject _root = new("TitanFoot");
    private readonly SpriteRenderer _foot;
    private readonly SpriteRenderer _shadow;
    private readonly AudioClip _sound;
    private readonly float _radius;
    private readonly float _delay;
    private readonly float _landingTime;
    private AudioSource _rumble;
    private bool _landed;
    public Vector2 Position { get; }

    public TitanFoot(Vector2 position, float radius, float delay, int colorId)
    {
        Position = position;
        _radius = radius;
        _delay = delay;
        _landingTime = Time.time + delay;
        _root.transform.position = position;
        _sound = AssetManager.GetAsset<AudioClip>(StompSound);

        _shadow = CreateRenderer("Shadow", AssetManager.GetAsset<Sprite>(ShadowSprite));
        // プレイヤーより奥、床より手前。プレイヤーのzは y / 1000。
        _shadow.transform.position = new Vector3(position.x, position.y, (position.y + radius) / 1000f + ShadowDepthOffset);
        float shadowScale = radius / (_shadow.sprite.bounds.extents.x * ShadowVisibleEdge);
        _shadow.transform.localScale = new Vector3(shadowScale, shadowScale, 1f);
        SetShadowAlpha(MinShadowAlpha);

        // 上端を固定して下へ伸ばすため、画像の上端を基点にする。
        _foot = CreateRenderer("Foot", GetFadedLegSprite());
        _foot.drawMode = SpriteDrawMode.Sliced;
        _foot.transform.localScale = new Vector3(radius, radius, 1f);
        // 影と判定の中心は動かさず、足裏だけを円の下端から一定量上げる。
        _foot.transform.position = new Vector3(position.x, position.y - radius + FootHeight * radius + FootOffsetY, FootDepth);
        _foot.sharedMaterial = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
        PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(_foot, false);
        PlayerMaterial.SetColors(colorId, _foot);
        SetFoot(0f);
    }

    private SpriteRenderer CreateRenderer(string name, Sprite sprite)
    {
        var child = new GameObject(name);
        child.transform.SetParent(_root.transform, false);
        var renderer = child.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        return renderer;
    }

    public TitanStompFrame Update()
    {
        var frame = new TitanStompFrame(Time.time - _landingTime);
        // 接地したまま静止している間も、能力側のキル判定は継続する。
        if (frame.Finished || (_landed && frame.Retract == 0f)) return frame;
        if (!frame.CanCrush)
        {
            float progress = Mathf.Clamp01(1f + frame.SinceLanding / _delay);
            SetShadowAlpha(Mathf.Lerp(MinShadowAlpha, MaxShadowAlpha, progress));
            UpdateRumble(progress);
        }
        else
        {
            if (!_landed)
            {
                _landed = true;
                if (_rumble != null) _rumble.Stop();
                if (_sound != null && Constants.ShouldPlaySfx())
                    SoundManager.Instance.PlaySound(_sound, loop: false);
            }
            SetShadowAlpha(MaxShadowAlpha * (1f - frame.Retract));
        }
        SetFoot(frame.Length);
        return frame;
    }

    public void Destroy() => UnityEngine.Object.Destroy(_root);

    // 影の外からすぐに減衰させ、影の端から本人の視界の0.8倍で無音にする。
    internal static float RumbleVolume(float distance, float radius, float vision)
    {
        if (distance <= radius) return 1f;
        float range = 0.8f * vision;
        if (distance >= radius + range) return 0f;
        float falloff = 1f - (distance - radius) / range;
        return falloff * falloff;
    }

    internal static (float Volume, float Pitch) RumblePlayback(float progress, float delay)
    {
        // 素材がループしても、着弾までの進み具合で音量と再生速度を上げ続ける。
        float rise = 0.5f * progress * (1f + progress * progress);
        // 開始直後と着弾直前の15msだけ音量を滑らかに変える。
        float fade = Math.Clamp(Math.Min(progress, 1f - progress) * delay / 0.015f, 0f, 1f);
        return ((0.18f + 0.82f * rise) * fade, 0.85f + 0.65f * rise);
    }

    private void UpdateRumble(float progress)
    {
        var (gain, pitch) = RumblePlayback(progress, _delay);
        var local = PlayerControl.LocalPlayer;
        float volume = 0f;
        if (local != null && local.lightSource != null && Constants.ShouldPlaySfx())
        {
            float distance = Vector2.Distance(Position, local.GetTruePosition());
            volume = RumbleVolume(distance, _radius, local.lightSource.ViewDistance) * gain;
        }
        if (_rumble == null)
        {
            if (volume <= 0f) return;
            // 足ごとに音源を持たせ、同時に踏んだ別のタイタンの予兆音には触れない。
            var clip = AssetManager.GetAsset<AudioClip>(RumbleSound);
            if (clip == null) return;
            _rumble = ModHelpers.PlaySound(_root.transform, clip, true, volume, SoundManager.Instance.SfxChannel);
        }
        else
        {
            _rumble.volume = volume;
        }
        _rumble.pitch = pitch;
    }

    /// <param name="length">0で見えない、1で完全に踏み込んだ状態</param>
    private void SetFoot(float length)
    {
        _foot.enabled = length > 0f;
        _foot.size = new Vector2(2f, FootHeight * length);
        _foot.color = new Color(1f, 1f, 1f, Mathf.Clamp01(length * 3f));
    }

    private void SetShadowAlpha(float alpha)
        => _shadow.color = new Color(1f, 1f, 1f, alpha);

    /// <summary>
    /// 素材は上端が切れているため、上へ伸ばしてからぼかす。
    /// 正方形の画像を作り、描画時に足裏を固定して脚の長さを調整する。
    /// </summary>
    internal static Sprite GetFadedLegSprite()
    {
        if (_fadedLegSprite != null) return _fadedLegSprite;

        var leg = AssetManager.GetAsset<Sprite>(LegSprite);
        int size = leg.texture.width;
        int legHeight = leg.texture.height;
        int fadeHeight = (int)(size * FadeRatio);

        var texture = CopyToReadableTexture(leg.texture, size);
        var pixels = texture.GetPixels32();
        for (int y = Math.Min(legHeight, size - fadeHeight); y < size; y++)
        {
            // 素材より上は、素材の一番上の行をそのまま伸ばす。
            int source = Mathf.Min(y, legHeight - 1) * size;
            float opacity = Mathf.SmoothStep(0f, 1f, (size - 1 - y) / (float)fadeHeight);
            for (int x = 0; x < size; x++)
            {
                var color = pixels[source + x];
                color.a = (byte)(color.a * opacity);
                pixels[y * size + x] = color;
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);

        // 落下中に長さを変えても、足裏とぼかしの形が潰れないようにする。
        var border = new Vector4(0f, leg.border.y, 0f, fadeHeight);
        _fadedLegSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 1f), size / 2f, 0, SpriteMeshType.FullRect, border);
        texture.hideFlags |= HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
        _fadedLegSprite.hideFlags |= HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
        return _fadedLegSprite;
    }

    // AssetBundleの画像はCPUから読めないため、一度描画してから読み取る。
    private static Texture2D CopyToReadableTexture(Texture2D source, int size)
    {
        var renderTexture = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
        var previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, renderTexture);
            RenderTexture.active = renderTexture;
            Texture2D copy = new(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            copy.ReadPixels(new Rect(0f, 0f, source.width, source.height), 0, 0);
            return copy;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(renderTexture);
        }
    }
}
