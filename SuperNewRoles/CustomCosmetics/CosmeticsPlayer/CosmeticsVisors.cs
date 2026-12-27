using System.Collections.Generic;
using System.Linq;
using AmongUs.Data;
using HarmonyLib;
using Innersloth.Assets;
using PowerTools;
using SuperNewRoles.CustomCosmetics.UI;
using SuperNewRoles.Modules;
using UnityEngine;
using static CosmeticsLayer;

namespace SuperNewRoles.CustomCosmetics.CosmeticsPlayer;

public class CustomVisorLayer : MonoBehaviour
{
    public CosmeticsLayer CosmeticLayer;
    //

    private const float BackZLayer = -1.5f;

    private const float FrontZLayer = -3f;

    private const float ClimbZOffset = -0.01f;

    public SpriteRenderer Image;

    public SpriteAnimNodeSync nodeSync;
    private bool attachedToKillOverlay;

    private PlayerMaterial.Properties matProperties;

    public float ZIndexSpacing { get; set; } = 0.0001f;


    private float LocalZFrontLayer => ZIndexSpacing * -3f;

    private float LocalZBackLayer => ZIndexSpacing * -1.5f;

    public List<SpriteAnimNodeSync> vanillaNodeSyncs = new();

    // SetLocalZ拡張メソッドの代わりに使用するメソッド
    public void SetLocalZ(float zPosition)
    {
        Vector3 pos = transform.localPosition;
        pos.z = zPosition;
        transform.localPosition = pos;
        Logger.Info($"CustomVisorLayer.SetLocalZ: {transform.localPosition}");
    }

    public bool Visible
    {
        set
        {
            if (!IsRendererReady()) return;
            Image.enabled = value;
        }
    }

    public float Alpha
    {
        set
        {
            if (!IsRendererReady()) return;
            Image.color = Image.color.SetAlpha(value);
        }
    }

    public Dictionary<CustomOutfitType, ICosmeticData> Visors = new();
    public CustomOutfitType CurrentVisorType = CustomOutfitType.Default;

    public ICustomCosmeticVisor CustomCosmeticVisor => Visors.TryGetValue(CurrentVisorType, out var visor) ? visor as ICustomCosmeticVisor : null;
    public ICosmeticData Visor => CustomCosmeticVisor == null ? null : CustomCosmeticVisor as ICosmeticData;

    public ICosmeticData DefaultVisor => Visors.TryGetValue(CustomOutfitType.Default, out var visor) ? visor as ICosmeticData : null;

    internal void RefreshUpdateState()
    {
        // 空装備でも装着・表示切替は呼べるように、GameObject はそのまま残す。
        ICosmeticData visor = Visor;
        bool hasVisor = visor != null && visor.ProdId != VisorData.EmptyId;
        enabled = hasVisor && !attachedToKillOverlay;
        if (!enabled && nodeSync != null)
            nodeSync.enabled = false;
        count = 0;
    }

    internal void AttachToKillOverlay(Transform anchor, bool faceLeft)
    {
        if (!attachedToKillOverlay)
        {
            attachedToKillOverlay = true;
            // 通常のノード同期と親 Transform による追従を二重に適用しない。
            RefreshUpdateState();
            transform.SetParent(anchor, false);
            transform.localPosition = new Vector3(0f, 0f, transform.localPosition.z);
            transform.localRotation = Quaternion.identity;
            transform.localScale = Vector3.one;
        }
        // 読み込み完了時に PopulateFromViewData がこの向きでスプライトを選ぶ。
        Image.flipX = faceLeft;
    }

    public void SetVisor(string visorId, int colorId)
    {
        if (DestroyableSingleton<HatManager>.InstanceExists)
            SetVisor(ResolveVisor(visorId), colorId);
    }

    public void SetShapeshiftVisor(string visorId, int colorId)
    {
        if (!DestroyableSingleton<HatManager>.InstanceExists) return;

        CurrentVisorType = CustomOutfitType.Shapeshifter;
        SetVisor(ResolveVisor(visorId), colorId);
    }

    public void StartCamouflage(int colorId)
    {
        CurrentVisorType = CustomOutfitType.Camouflager;
        SetVisor(ResolveVisor(VisorData.EmptyId), colorId);
    }

    public void FinishShapeshift(int colorId, string defaultVisorId = null)
    {
        if (IsRendererReady())
            Image.sprite = null;
        CurrentVisorType = CustomOutfitType.Default;
        var visor = defaultVisorId != null && DestroyableSingleton<HatManager>.InstanceExists
            ? ResolveVisor(defaultVisorId)
            : DefaultVisor;
        SetVisor(visor, colorId);
    }

    private static ICosmeticData ResolveVisor(string visorId)
    {
        if (string.IsNullOrEmpty(visorId))
            visorId = VisorData.EmptyId;

        if (visorId.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            var visor = CustomCosmeticsLoader.GetModdedVisorData(visorId);
            if (visor != null)
                return visor;
            visorId = VisorData.EmptyId;
        }

        return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(visorId));
    }

    public void SetVisor(ICosmeticData data, int color)
    {
        if (IsRendererReady() && (data != Visor || data == null || data.ProdId == VisorData.EmptyId))
            Image.sprite = null;
        Visors[CurrentVisorType] = data;
        RefreshUpdateState();
        SetMaterialColor(color);
        var visor = Visor;
        if (visor == null || visor.ProdId == VisorData.EmptyId) return;

        visor.LoadAsync(() =>
        {
            if (this != null && ReferenceEquals(Visor, visor))
                PopulateFromViewData();
        });
    }

    private void PopulateFromViewData()
    {
        if (!IsRendererReady())
            return;

        UpdateMaterial();
        if (Visor != null && (bool)Visor.Asset && !this.IsDestroyedOrNull() && !base.gameObject.IsDestroyedOrNull())
        {
            SetFlipX(Image.flipX);
        }
    }

    public void SetFlipX(bool flipX)
    {
        if (!IsRendererReady()) return;
        Image.flipX = flipX;
        if (Visor != null)
        {
            if (flipX && (bool)CustomCosmeticVisor.IdleLeft)
            {
                Image.sprite = CustomCosmeticVisor.IdleLeft;
            }
            else
            {
                Image.sprite = CustomCosmeticVisor.Idle;
            }
        }
    }

    public void SetLocalPlayer(bool localPlayer)
    {
        matProperties.IsLocalPlayer = localPlayer;
        UpdateMaterial();
    }

    public void SetIdleAnim(int colorId)
    {
        if (CustomCosmeticVisor != null)
        {
            SetVisor(Visor, colorId);
        }
    }

    public void SetClimbAnim(PlayerBodyTypes bodyType)
    {
        /*if (!options.HideDuringClimb && bodyType != PlayerBodyTypes.Horse)
        {
            base.transform.localPosition = new Vector3(base.transform.localPosition.x, base.transform.localPosition.y, -0.01f);
            Image.sprite = CustomCosmeticVisor.Climb;
        }*/
        if (IsRendererReady() && CustomCosmeticVisor != null)
        {
            Image.sprite = CustomCosmeticVisor.Climb;
        }
    }

    public void SetMaskType(PlayerMaterial.MaskType maskType)
    {
        if (matProperties.MaskType == maskType)
            return;

        matProperties.MaskType = maskType;
        UpdateMaterial();
    }

    public void SetMaterialColor(int color)
    {
        if (matProperties.ColorId == color)
            return;

        matProperties.ColorId = color;
        UpdateMaterial();
    }

    public void SetMaskLayer(int layer)
    {
        if (matProperties.MaskLayer == layer)
            return;

        matProperties.MaskLayer = layer;
        UpdateMaterial();
    }

    private void UpdateMaterial()
    {
        if (!IsRendererReady() || !DestroyableSingleton<HatManager>.InstanceExists)
            return;

        PlayerMaterial.MaskType maskType = matProperties.MaskType;
        if (Visor != null && Visor.PreviewCrewmateColor)
        {
            if (maskType == PlayerMaterial.MaskType.ComplexUI || maskType == PlayerMaterial.MaskType.ScrollingUI)
            {
                Image.sharedMaterial = DestroyableSingleton<HatManager>.Instance.MaskedPlayerMaterial;
            }
            else
            {
                Image.sharedMaterial = DestroyableSingleton<HatManager>.Instance.PlayerMaterial;
            }
        }
        else if (maskType == PlayerMaterial.MaskType.ComplexUI || maskType == PlayerMaterial.MaskType.ScrollingUI)
        {
            Image.sharedMaterial = DestroyableSingleton<HatManager>.Instance.MaskedMaterial;
        }
        else
        {
            Image.sharedMaterial = DestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
        switch (maskType)
        {
            case PlayerMaterial.MaskType.SimpleUI:
                Image.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
                break;
            case PlayerMaterial.MaskType.Exile:
                Image.maskInteraction = SpriteMaskInteraction.VisibleOutsideMask;
                break;
            default:
                Image.maskInteraction = SpriteMaskInteraction.None;
                break;
        }
        Image.material.SetInt(PlayerMaterial.MaskLayer, matProperties.MaskLayer);
        if (Visor != null && Visor.PreviewCrewmateColor)
        {
            PlayerMaterial.SetColors(matProperties.ColorId, Image);
        }
        if (matProperties.MaskLayer <= 0)
        {
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(Image, matProperties.IsLocalPlayer);
        }
    }

    private bool IsRendererReady()
    {
        return Image != null;
    }

    public void SetVisorColor(Color color)
    {
        Image.color = color;
    }

    private int count = 0;

    public void Update()
    {
        count--;
        if (count <= 0 && nodeSync != null)
        {
            count = 30;
            var parentsync = vanillaNodeSyncs.FirstOrDefault(x => x.enabled);
            if (parentsync == null)
            {
                nodeSync.enabled = false;
            }
            else
            {
                nodeSync.Parent = parentsync.Parent;
                nodeSync.ParentRenderer = parentsync.ParentRenderer;
                nodeSync.Renderer = parentsync.Renderer;
                nodeSync.enabled = true;
            }
        }
    }

    private void UnloadAsset()
    {
        CustomCosmeticVisor?.SetDoUnload();
    }

}
