using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.Data;
using HarmonyLib;
using PowerTools;
using SuperNewRoles.CustomCosmetics.UI;
using SuperNewRoles.Modules;
using UnityEngine;
using static CosmeticsLayer;

namespace SuperNewRoles.CustomCosmetics.CosmeticsPlayer;
public class CustomHatLayer : MonoBehaviour
{
    public int LayerNumber;
    public CosmeticsLayer CosmeticLayer;
    public SpriteRenderer BackLayer;

    public SpriteRenderer FrontLayer;

    public SpriteRenderer Parent;

    private PlayerMaterial.Properties matProperties;

    private bool shouldFaceLeft;
    private bool spriteFacingLeft;
    private bool climbing;
    private bool frontAdaptive;
    private bool backAdaptive;
    private bool materialsInitialized;

    private const float ClimbZOffset = -0.02f;
    public SpriteAnimNodeSync spriteSyncNode;

    public Dictionary<CustomOutfitType, ICosmeticData> Hats = new();
    public CustomOutfitType CurrentHatType = CustomOutfitType.Default;

    public ICustomCosmeticHat CustomCosmeticHat => Hats.TryGetValue(CurrentHatType, out var hat) ? hat as ICustomCosmeticHat : null;
    public ICosmeticData Hat => CustomCosmeticHat == null ? null : CustomCosmeticHat as ICosmeticData;

    public ICosmeticData DefaultHat => Hats.TryGetValue(CustomOutfitType.Default, out var hat) ? hat as ICosmeticData : null;

    public bool Visible
    {
        set
        {
            if (!AreRenderersReady()) return;
            FrontLayer.gameObject.SetActive(value);
            BackLayer.gameObject.SetActive(value);
        }
    }

    public Color SpriteColor
    {
        set
        {
            if (!AreRenderersReady()) return;
            BackLayer.color = value;
            FrontLayer.color = value;
        }
    }

    public bool FlipX
    {
        set
        {
            if (!AreRenderersReady()) return;
            BackLayer.flipX = value;
            FrontLayer.flipX = value;
        }
    }

    public bool HasHat()
    {
        if (Hat != null)
        {
            return Hat.ProdId != HatData.EmptyId;
        }
        return false;
    }

    private bool attachedToExileHat;

    internal void AttachToExileHat()
    {
        attachedToExileHat = true;
        RefreshUpdateState();
        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;
        FrontLayer.transform.localRotation = Quaternion.identity;
        BackLayer.transform.localRotation = Quaternion.identity;
    }

    internal void RefreshUpdateState()
    {
        // GameObject の表示状態はキル演出などでも制御されるため変更しない。
        // 空装備では MonoBehaviour と同期ノードの更新だけを停止する。
        bool hasHat = HasHat();
        enabled = hasHat;
        if ((!hasHat || attachedToExileHat) && spriteSyncNode != null)
            spriteSyncNode.enabled = false;
        count = 0;
    }

    public void SetShapeshiftHat(string hatId, int color)
    {
        if (DestroyableSingleton<HatManager>.InstanceExists)
        {
            Hats[CustomOutfitType.Shapeshifter] = ResolveHat(hatId);
            CurrentHatType = CustomOutfitType.Shapeshifter;
            SetSprites(null, null);
            SetHat(color);
        }
    }

    public void StartCamouflage(int colorId)
    {
        Hats[CustomOutfitType.Camouflager] = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(HatData.EmptyId));
        CurrentHatType = CustomOutfitType.Camouflager;
        SetSprites(null, null);
        SetHat(colorId);
    }

    public void FinishShapeshift(int color, string defaultHatId = null)
    {
        CurrentHatType = CustomOutfitType.Default;
        SetSprites(null, null);
        if (defaultHatId != null)
            SetHat(defaultHatId, color);
        else
            SetHat(color);
    }

    public void SetHat(string hatId, int color)
    {
        if (DestroyableSingleton<HatManager>.InstanceExists)
            SetHat(ResolveHat(hatId), color);
    }

    internal void SetDefaultHat(string hatId, int color)
    {
        if (!DestroyableSingleton<HatManager>.InstanceExists) return;

        var hat = ResolveHat(hatId);
        if (CurrentHatType == CustomOutfitType.Default)
            SetHat(hat, color);
        else
            Hats[CustomOutfitType.Default] = hat;
    }

    private static ICosmeticData ResolveHat(string hatId)
    {
        var manager = FastDestroyableSingleton<HatManager>.Instance;
        if (string.IsNullOrEmpty(hatId))
            hatId = HatData.EmptyId;

        if (hatId.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            var hat = CustomCosmeticsLoader.GetModdedHatData(hatId);
            if (hat != null)
                return hat;
            hatId = HatData.EmptyId;
        }

        return new CosmeticDataWrapperHat(manager.GetHatById(hatId));
    }

    public void SetHat(ICosmeticData hat, int color)
    {
        if (hat == null || hat != Hat)
            SetSprites(null, null);
        Hats[CurrentHatType] = hat;
        SetHat(color);
    }

    private void SetHat(int color)
    {
        RefreshUpdateState();
        var hat = Hat;
        bool hasHat = HasHat();

        var clayer = CustomCosmeticsLayers.ExistsOrInitialize(CosmeticLayer);

        // レイヤー番号に応じた設定を行う
        switch (LayerNumber)
        {
            case 1:
                clayer.HideBody.hat1 = hasHat && (CustomCosmeticHat.Options?.HideBody ?? false);
                break;
            case 2:
                clayer.HideBody.hat2 = hasHat && (CustomCosmeticHat.Options?.HideBody ?? false);
                break;
            default:
                throw new Exception("Invalid layer number");
        }

        // BodySpriteの表示状態を更新（どちらかが隠れる設定の場合は非表示）
        if (CosmeticLayer.currentBodySprite != null)
            CosmeticLayer.currentBodySprite.BodySprite.enabled = !(clayer.HideBody.hat1 || clayer.HideBody.hat2) && CosmeticLayer.Visible;

        if (!hasHat)
            return;

        SetMaterialColor(color);
        hat.LoadAsync(() =>
        {
            if (this != null && ReferenceEquals(Hat, hat))
                PopulateFromViewData();
        });
    }

    public void SetIdleAnim(int colorId)
    {
        climbing = false;
        if (Hat != null)
        {
            SetHat(colorId);
            base.transform.SetLocalZ(0f);
        }
    }

    public void SetShouldFaceLeft(bool leftFacingVictim)
    {
        shouldFaceLeft = leftFacingVictim;
    }

    public void SetFloorAnim()
    {
        if (!AreRenderersReady() || Hat == null)
            return;

        BackLayer.enabled = false;
        FrontLayer.enabled = true;
        FrontLayer.flipX = false;
        FrontLayer.sprite = Hat.Asset;
        climbing = false;
        SetAdaptiveOptions(CustomCosmeticHat.Options.front, HatOptionType.None);
    }

    public void SetClimbAnim()
    {
        if (!AreRenderersReady() || CustomCosmeticHat == null)
            return;

        climbing = true;
        base.transform.SetLocalZ(ClimbZOffset);
        BackLayer.enabled = false;
        SetClimbSprite((Parent != null && Parent.flipX) || shouldFaceLeft);
        SetAdaptiveOptions(CustomCosmeticHat.Options.climb, HatOptionType.None);
    }

    private void SetClimbSprite(bool facingLeft)
    {
        spriteFacingLeft = facingLeft;
        var hat = CustomCosmeticHat;
        Sprite climbSprite = facingLeft ? hat.ClimbLeft : null;
        if (climbSprite == null)
            climbSprite = hat.Climb;
        FrontLayer.sprite = climbSprite;
        FrontLayer.enabled = climbSprite != null;
    }

    public void SetLocalPlayer(bool localPlayer)
    {
        if (matProperties.IsLocalPlayer == localPlayer)
            return;

        matProperties.IsLocalPlayer = localPlayer;
        UpdateMaterial();
    }

    public void SetMaterialColor(int color)
    {
        if (matProperties.ColorId == color)
            return;

        matProperties.ColorId = color;
        UpdateMaterial();
    }

    public void SetMaskType(PlayerMaterial.MaskType maskType)
    {
        if (matProperties.MaskType == maskType)
            return;

        matProperties.MaskType = maskType;
        UpdateMaterial();
    }

    public void SetMaskLayer(int layer)
    {
        if (matProperties.MaskLayer == layer)
            return;

        matProperties.MaskLayer = layer;
        UpdateMaterial();
    }

    private void UnloadAsset()
    {
        CustomCosmeticHat?.SetDoUnload();
    }
    private void DontUnloadAsset()
    {
        CustomCosmeticHat?.SetDontUnload();
    }

    private void UpdateMaterial(bool updateFront = true, bool updateBack = true)
    {
        if (materialsInitialized && !updateFront && !updateBack)
            return;
        if (!AreRenderersReady() || !DestroyableSingleton<HatManager>.InstanceExists)
        {
            materialsInitialized = false;
            return;
        }

        if (!materialsInitialized || updateFront)
            ApplyMaterial(FrontLayer, frontAdaptive);
        if (!materialsInitialized || updateBack)
            ApplyMaterial(BackLayer, backAdaptive);
        materialsInitialized = true;
    }

    private void ApplyMaterial(SpriteRenderer renderer, bool adaptive)
    {
        var manager = DestroyableSingleton<HatManager>.Instance;
        var maskType = matProperties.MaskType;
        bool masked = maskType is PlayerMaterial.MaskType.ComplexUI or PlayerMaterial.MaskType.ScrollingUI;
        if (adaptive)
            renderer.sharedMaterial = masked ? manager.MaskedPlayerMaterial : manager.PlayerMaterial;
        else
            renderer.sharedMaterial = masked ? manager.MaskedMaterial : manager.DefaultShader;

        renderer.maskInteraction = maskType switch
        {
            PlayerMaterial.MaskType.SimpleUI => SpriteMaskInteraction.VisibleInsideMask,
            PlayerMaterial.MaskType.Exile => SpriteMaskInteraction.VisibleOutsideMask,
            _ => SpriteMaskInteraction.None
        };
        renderer.material.SetInt(PlayerMaterial.MaskLayer, matProperties.MaskLayer);
        if (adaptive)
            PlayerMaterial.SetColors(matProperties.ColorId, renderer);
        if (matProperties.MaskLayer <= 0)
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(renderer, matProperties.IsLocalPlayer);
    }

    private void PopulateFromViewData()
    {
        if (!AreRenderersReady())
            return;

        if (!HasHat()) return;
        if (climbing)
        {
            SetClimbAnim();
            return;
        }

        SpriteAnimNodeSync spriteAnimNodeSync = spriteSyncNode ?? GetComponent<SpriteAnimNodeSync>();
        if ((bool)spriteAnimNodeSync)
        {
            spriteAnimNodeSync.NodeId = !CustomCosmeticHat.Options.front.HasFlag(HatOptionType.Bounce) ? 1 : 0;
        }
        SetIdleSprites((Parent != null && Parent.flipX) || shouldFaceLeft);
    }

    private void SetIdleSprites(bool facingLeft)
    {
        spriteFacingLeft = facingLeft;
        var hat = CustomCosmeticHat;
        var options = hat.Options;
        bool flipFront = facingLeft && !options.flip.HasFlag(HatOptionType.None);
        bool flipBack = facingLeft && !options.flip_back.HasFlag(HatOptionType.None);
        var frontOption = flipFront ? options.flip : options.front;
        var backOption = flipBack ? options.flip_back : options.back;
        Sprite front = frontOption.HasFlag(HatOptionType.None) ? null : (flipFront ? hat.Flip : hat.Front);
        Sprite back = backOption.HasFlag(HatOptionType.None) ? null : (flipBack ? hat.FlipBack : hat.Back);
        if (options.behind && hat.Back == null && back == null)
        {
            back = front;
            backOption = frontOption;
            front = null;
        }
        SetSprites(front, back);
        SetAdaptiveOptions(frontOption, backOption);
    }

    private void SetAdaptiveOptions(HatOptionType front, HatOptionType back)
    {
        bool nextFrontAdaptive = front.HasFlag(HatOptionType.Adaptive);
        bool nextBackAdaptive = back.HasFlag(HatOptionType.Adaptive);
        bool updateFront = frontAdaptive != nextFrontAdaptive;
        bool updateBack = backAdaptive != nextBackAdaptive;
        frontAdaptive = nextFrontAdaptive;
        backAdaptive = nextBackAdaptive;
        UpdateMaterial(updateFront, updateBack);
    }

    private void SetSprites(Sprite front, Sprite back)
    {
        if (!AreRenderersReady())
            return;

        bool visible = !HideHat();
        FrontLayer.sprite = front;
        BackLayer.sprite = back;
        FrontLayer.enabled = visible && front != null;
        BackLayer.enabled = visible && back != null;
    }

    public void UpdateBounceHatZipline()
    {
        SpriteAnimNodeSync spriteAnimNodeSync = spriteSyncNode ?? GetComponent<SpriteAnimNodeSync>();
        if ((bool)spriteAnimNodeSync)
        {
            spriteAnimNodeSync.NodeId = 1;
        }
    }

    public List<SpriteAnimNodeSync> vanillaNodeSyncs = new();

    public bool HideHat()
    {
        return false;
    }

    private int count = 0;

    public void LateUpdate()
    {
        if (!AreRenderersReady() || Parent == null || !HasHat())
        {
            return;
        }

        if (!attachedToExileHat && spriteSyncNode != null && --count <= 0)
        {
            count = 30;
            var parentsync = vanillaNodeSyncs.FirstOrDefault(x => x.enabled);
            if (parentsync != null)
            {
                spriteSyncNode.Parent = parentsync.Parent;
                spriteSyncNode.ParentRenderer = parentsync.ParentRenderer;
                spriteSyncNode.Renderer = parentsync.Renderer;
                spriteSyncNode.enabled = true;
            }
            else
            {
                Logger.Error("parentsync is null");
                spriteSyncNode.enabled = false;
            }
        }

        Parent = CosmeticLayer.hat.Parent;

        var clayer = CustomCosmeticsLayers.ExistsOrInitialize(CosmeticLayer);
        if (clayer == null)
            Logger.Error("clayer is null");
        else
        {
            // BodySprite の表示状態を更新
            bool shouldHideBody = clayer.HideBody.hat1 || clayer.HideBody.hat2;
            if (CosmeticLayer.currentBodySprite != null)
                CosmeticLayer.currentBodySprite.BodySprite.enabled = !shouldHideBody && CosmeticLayer.Visible;
        }

        // 向き (左右反転) の更新
        FlipX = Parent.flipX;

        // Climb 状態でない場合、通常のハット表示を更新
        bool facingLeft = Parent.flipX || shouldFaceLeft;
        if (!climbing)
        {
            if (spriteFacingLeft != facingLeft)
                SetIdleSprites(facingLeft);
        }
        // Climb 状態の場合は、spriteSyncNode の NodeId を更新
        else
        {
            if (spriteFacingLeft != facingLeft)
                SetClimbSprite(facingLeft);
            var syncNode = spriteSyncNode ?? GetComponent<SpriteAnimNodeSync>();
            if (syncNode != null)
            {
                syncNode.NodeId = 0;
            }
        }
    }

    private bool AreRenderersReady()
    {
        return BackLayer != null && FrontLayer != null;
    }

}
