using SuperNewRoles.Modules;
using UnityEngine;
using TMPro;
using UnityEngine.Events;
using System.Linq;
using System.Collections.Generic;
using AmongUs.Data;
using System;
using Innersloth.Assets;
using SuperNewRoles.CustomCosmetics.CosmeticsPlayer;

namespace SuperNewRoles.CustomCosmetics.UI;

public enum CostumeTabType
{
    Visor1,
    Hat1,
    Visor2,
    Hat2,
    Skin,
}

// 共通インターフェース
public interface ICosmeticData
{
    string ProdId { get; }
    bool PreviewCrewmateColor { get; }
    string Package { get; }
    string Package_EN { get; }
    Sprite Asset { get; }
    Sprite Asset_Back { get; }
    void SetPreview(SpriteRenderer renderer, int colorId);
    string GetItemName();
    string Author { get; }
    void LoadAsync(Action onSuccess);
    void SetDoUnload();
}
public interface ICustomCosmeticHat
{
    CustomCosmeticsHatOptions Options { get; }
    Sprite Climb { get; }
    Sprite ClimbLeft { get; }
    Sprite Front { get; }
    Sprite Back { get; }
    Sprite Flip { get; }
    Sprite FlipBack { get; }
    bool BlocksVisors { get; }
    void SetDontUnload();
    void SetDoUnload();
}
public interface ICustomCosmeticVisor
{
    CustomCosmeticsVisorOptions Options { get; }
    Sprite Climb { get; }
    Sprite Idle { get; }
    Sprite IdleLeft { get; }
    void SetDontUnload();
    void SetDoUnload();
}

// 標準のCosmeticDataをラップするクラス
public abstract class CosmeticDataWrapper : ICosmeticData
{
    protected readonly CosmeticData _data;

    public CosmeticDataWrapper(CosmeticData data)
    {
        _data = data;
    }

    public abstract string Package { get; }
    public abstract string Package_EN { get; }
    public string ProdId => _data.ProdId;
    public bool PreviewCrewmateColor => _data.PreviewCrewmateColor;
    public string Author => "Vanilla";
    public abstract Sprite Asset { get; }
    public abstract Sprite Asset_Back { get; }

    public void SetPreview(SpriteRenderer renderer, int colorId)
    {
        if (renderer == null)
            return;

        _data.SetPreview(renderer, colorId);
        ApplyPreviewMaterial(renderer, colorId);
    }

    internal void ApplyPreviewMaterial(SpriteRenderer renderer, int colorId)
    {
        if (!DestroyableSingleton<HatManager>.InstanceExists)
            return;

        if (PreviewCrewmateColor)
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(renderer, false);
            PlayerMaterial.SetColors(colorId, renderer);
        }
        else
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
    }

    public string GetItemName()
    {
        return _data.GetItemName();
    }

    // CosmeticDataに変換するメソッド
    public CosmeticData ToCosmeticData()
    {
        return _data;
    }
    public abstract void LoadAsync(Action onSuccess);
    public abstract void SetDoUnload();
}
public class CosmeticDataWrapperHat : CosmeticDataWrapper, ICustomCosmeticHat
{
    public CosmeticDataWrapperHat(HatData data) : base(data)
    {
        _options = CreateOptions(data, null);
    }

    private static CustomCosmeticsHatOptions CreateOptions(HatData hat, HatViewData view)
    {
        var color = hat.PreviewCrewmateColor ? HatOptionType.Adaptive : HatOptionType.NoAdaptive;
        return new(
            front: color,
            back: !hat.InFront || view?.BackImage != null || view?.LeftBackImage != null ? color : HatOptionType.None,
            flip: view?.LeftMainImage != null ? color : HatOptionType.None,
            flip_back: view?.LeftBackImage != null ? color : HatOptionType.None,
            climb: view?.ClimbImage != null || view?.LeftClimbImage != null ? color : HatOptionType.None,
            hideBody: false,
            behind: !hat.InFront);
    }
    public void SetDontUnload()
    {
        // なんもなくていいとおもう
    }
    public override void SetDoUnload()
    {
        if (hatViewData == null) return;
        hatViewData.Unload();
    }

    public override string Package => "バニラハット";
    public override string Package_EN => "Vanilla Hats";

    public bool BlocksVisors => (_data as HatData).BlocksVisors;
    private CustomCosmeticsHatOptions _options;
    public CustomCosmeticsHatOptions Options => _options;

    public Sprite Climb => hatViewData?.GetAsset()?.ClimbImage;
    public Sprite ClimbLeft => hatViewData?.GetAsset()?.LeftClimbImage;
    public Sprite Front => hatViewData?.GetAsset()?.MainImage;
    public Sprite Back => hatViewData?.GetAsset()?.BackImage;
    public Sprite Flip => hatViewData?.GetAsset()?.LeftMainImage;
    public Sprite FlipBack => hatViewData?.GetAsset()?.LeftBackImage;

    private AddressableAsset<HatViewData> hatViewData;
    public override Sprite Asset => hatViewData?.GetAsset()?.MainImage;
    public override Sprite Asset_Back => hatViewData?.GetAsset()?.BackImage;
    public override void LoadAsync(Action onSuccess)
    {

        if (_data is HatData hat)
        {
            if (hatViewData == null)
                hatViewData = hat.CreateAddressableAsset();
            if (hatViewData != null)
                hatViewData.LoadAsync((Il2CppSystem.Action)(() =>
                {
                    _options = CreateOptions(hat, hatViewData.GetAsset());
                    onSuccess();
                }));
        }
    }
}
public class CosmeticDataWrapperVisor : CosmeticDataWrapper, ICustomCosmeticVisor
{
    public CosmeticDataWrapperVisor(VisorData data) : base(data)
    {
        _options = new(adaptive: data.PreviewCrewmateColor, flip: false, isSNR: false);
    }
    private AddressableAsset<VisorViewData> visorViewData;
    public override Sprite Asset => visorViewData?.GetAsset()?.IdleFrame;
    public override Sprite Asset_Back => null;
    public CustomCosmeticsVisorOptions Options => _options;
    private CustomCosmeticsVisorOptions _options;
    public Sprite Climb => visorViewData?.GetAsset()?.ClimbFrame;
    public Sprite Idle => visorViewData?.GetAsset()?.IdleFrame;
    public Sprite IdleLeft => visorViewData?.GetAsset()?.LeftIdleFrame;

    public override string Package => "バニラバイザー";
    public override string Package_EN => "Vanilla Visors";

    public void SetDontUnload()
    {
        // なんもなくていいとおもう
    }
    public override void SetDoUnload()
    {
        if (visorViewData == null) return;
        visorViewData.Unload();
    }
    public override void LoadAsync(Action onSuccess)
    {
        if (_data is VisorData visor)
        {
            if (visorViewData == null)
                visorViewData = visor.CreateAddressableAsset();
            if (visorViewData != null)
                visorViewData.LoadAsync((Il2CppSystem.Action)(() =>
                {
                    onSuccess();
                    _options.climb = visorViewData?.GetAsset()?.ClimbFrame != null;
                }));
        }
    }
}
public class CosmeticDataWrapperSkin : CosmeticDataWrapper
{
    public CosmeticDataWrapperSkin(SkinData data) : base(data)
    {
    }
    private AddressableAsset<SkinViewData> skinViewData;
    public override Sprite Asset => skinViewData?.GetAsset()?.IdleFrame;
    public override Sprite Asset_Back => null;

    public override string Package => "バニラスキン";
    public override string Package_EN => "Vanilla Skins";

    public override void LoadAsync(Action onSuccess)
    {
        if (_data is SkinData skin)
        {
            if (skinViewData == null)
                skinViewData = skin.CreateAddressableAsset();
            if (skinViewData != null)
                skinViewData.LoadAsync((Il2CppSystem.Action)onSuccess);
        }
    }
    public override void SetDoUnload()
    {
        if (skinViewData == null) return;
        skinViewData.Unload();
    }
}
public class CosmeticDataWrapperNamePlate : CosmeticDataWrapper
{
    public CosmeticDataWrapperNamePlate(NamePlateData data) : base(data)
    {
    }
    private AddressableAsset<NamePlateViewData> namePlateViewData;
    public override Sprite Asset => namePlateViewData?.GetAsset()?.Image;
    public override Sprite Asset_Back => null;

    public override string Package => "バニラスキン";
    public override string Package_EN => "Vanilla Skins";

    public override void LoadAsync(Action onSuccess)
    {
        if (_data is NamePlateData namePlate)
        {
            if (namePlateViewData == null)
                namePlateViewData = namePlate.CreateAddressableAsset();
            if (namePlateViewData != null)
                namePlateViewData.LoadAsync((Il2CppSystem.Action)onSuccess);
        }
    }
    public override void SetDoUnload()
    {
        if (namePlateViewData == null) return;
        namePlateViewData.Unload();
    }
}

// ModdedHatDataをラップするクラス
public class ModdedHatDataWrapper : ICosmeticData, ICustomCosmeticHat
{
    private readonly CustomCosmeticsHat _data;
    public CustomCosmeticsHatOptions Options => _data.options;
    public string Author => _data.author;

    public string Package => _data.package.name;
    public string Package_EN => _data.package.name_en;

    public ModdedHatDataWrapper(CustomCosmeticsHat data)
    {
        if (data == null)
            throw new Exception("data is null");
        _data = data;
    }
    public void SetDontUnload()
    {
        // なんもなくていいとおもう
    }
    public void SetDoUnload()
    {
        _data.UnloadSprites();
    }
    public bool BlocksVisors => Options.blockVisors;
    public Sprite Climb => _data.LoadClimbSprite();
    public Sprite ClimbLeft => _data.LoadClimbLeftSprite();
    public Sprite Front => _data.LoadFrontSprite();
    public Sprite Back => _data.LoadBackSprite();
    public Sprite Flip => _data.LoadFlipSprite();
    public Sprite FlipBack => _data.LoadFlipBackSprite();

    public string ProdId => _data.ProdId;
    public bool PreviewCrewmateColor => _data.options.front == HatOptionType.Adaptive; // 通常はハットはクルーメイトの色を反映する

    public Sprite Asset => _data.LoadFrontSprite();
    public Sprite Asset_Back => _data.LoadBackSprite();

    public void SetPreview(SpriteRenderer renderer, int colorId)
    {
        // ModdedHatDataのプレビュー設定ロジック
        Sprite frontSprite = Asset;
        renderer.sprite = frontSprite;
        if (frontSprite != null && PreviewCrewmateColor)
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(renderer, false);
            PlayerMaterial.SetColors(colorId, renderer);
        }
        else if (frontSprite != null)
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
        else
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
    }

    public string GetItemName()
    {
        return FastDestroyableSingleton<TranslationController>.Instance.currentLanguage.languageID == SupportedLangs.Japanese ? _data.name : _data.name_en;
    }

    public void LoadAsync(Action onSuccess)
    {
        SetDontUnload();
        onSuccess();
    }
}

// ModdedVisorDataをラップするクラス
public class ModdedVisorDataWrapper : ICosmeticData, ICustomCosmeticVisor
{
    private readonly CustomCosmeticsVisor _data;
    public CustomCosmeticsVisorOptions Options => _data.options;
    public string Author => _data.author;

    public string Package => _data.package.name;
    public string Package_EN => _data.package.name_en;

    public ModdedVisorDataWrapper(CustomCosmeticsVisor data)
    {
        if (data == null)
            throw new Exception("data is null");
        _data = data;
    }
    public void SetDontUnload()
    {
        _data.LoadIdleSprite()?.DontUnload();
        _data.LoadLeftIdleSprite()?.DontUnload();
        _data.LoadClimbSprite()?.DontUnload();
    }
    public void SetDoUnload()
    {
        _data.UnloadSprites();
    }
    public bool BlocksVisors => false;
    public Sprite Climb => _data.LoadClimbSprite()?.DontUnload();
    public Sprite ClimbLeft => null;
    public Sprite Idle => _data.LoadIdleSprite()?.DontUnload();
    public Sprite IdleLeft => _data.LoadLeftIdleSprite()?.DontUnload();

    public string ProdId => _data.ProdId;
    public bool PreviewCrewmateColor => _data.options.adaptive; // バイザーがクルーメイトの色を反映するかどうか

    public Sprite Asset => _data.LoadIdleSprite();
    public Sprite Asset_Back => null;

    public void SetPreview(SpriteRenderer renderer, int colorId)
    {
        // ModdedVisorDataのプレビュー設定ロジック
        Sprite idleSprite = _data.LoadIdleSprite();
        renderer.sprite = idleSprite;

        if (idleSprite != null && PreviewCrewmateColor)
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
            PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(renderer, false);
            PlayerMaterial.SetColors(colorId, renderer);
        }
        else if (idleSprite != null)
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
        else
        {
            renderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
        }
    }

    public string GetItemName()
    {
        return FastDestroyableSingleton<TranslationController>.Instance.currentLanguage.languageID == SupportedLangs.Japanese ? _data.name : _data.name_en;
    }

    public void LoadAsync(Action onSuccess)
    {
        SetDontUnload();
        onSuccess?.Invoke();
    }
}

public class ModdedNamePlateDataWrapper : ICosmeticData
{
    private readonly CustomCosmeticsNamePlate _data;
    public string Author => _data.author;

    public string Package => _data.package.name;
    public string Package_EN => _data.package.name_en;

    public ModdedNamePlateDataWrapper(CustomCosmeticsNamePlate data)
    {
        if (data == null)
            throw new Exception("data is null");
        _data = data;
    }

    public string ProdId => _data.ProdId;
    public bool PreviewCrewmateColor => false;

    public Sprite Asset => _data.LoadSprite();
    public Sprite Asset_Back => null;

    public void SetPreview(SpriteRenderer renderer, int colorId)
    {
        renderer.sprite = Asset;
    }

    public string GetItemName()
    {
        return _data.name + "\nby " + _data.author;
    }

    public void LoadAsync(Action onSuccess)
    {
        onSuccess?.Invoke();
    }

    public void SetDoUnload()
    {
        _data.UnloadSprites();
    }
}

public class CustomCosmeticsCostumeMenu : CustomCosmeticsMenuBase<CustomCosmeticsCostumeMenu>
{
    public override CustomCosmeticsMenuType MenuType => CustomCosmeticsMenuType.costume;
    private GameObject kisekae;

    // ボタンの参照を保持
    private GameObject visorButton01;
    private GameObject hatButton01;
    private GameObject visorButton02;
    private GameObject hatButton02;
    private GameObject skinButton;

    private GameObject CurrentCostumeTab;
    private CostumeTabType CurrentCostumeTabType;

    public override void Initialize()
    {
        // CosmeticMenuKisekae
        var obj = PlayerCustomizationMenu.Instance;
        if (obj == null)
        {
            Logger.Error("PlayerCustomizationMenu.Instance is null in Initialize.");
            return;
        }
        kisekae = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CosmeticMenuKisekae"), obj.transform);
        kisekae.transform.localPosition = new(0.31f, -0.085f, -15f);
        kisekae.transform.localScale = Vector3.one * 0.28f;

        // ボタンのセットアップ
        SetupButtons(obj);
        ApplyPreviewColor(obj);

        slots = new();
        activeSlots = new();
    }

    internal static int GetPreviewColorId()
    {
        if (PlayerControl.LocalPlayer != null)
            return PlayerControl.LocalPlayer.CurrentOutfit.ColorId;

        return DataManager.Player.Customization.Color;
    }

    private static int GetDefaultColorId()
    {
        if (PlayerControl.LocalPlayer != null)
            return PlayerControl.LocalPlayer.Data.DefaultOutfit.ColorId;

        return DataManager.Player.Customization.Color;
    }

    private static void ApplyPreviewColor(PlayerCustomizationMenu obj)
    {
        if (obj?.PreviewArea == null) return;
        obj.PreviewArea.SetBodyColor(GetPreviewColorId());
        obj.PreviewArea.SetPetColor(GetPreviewColorId());
    }

    private static void PreviewVanillaHatIfAvailable(PlayerCustomizationMenu obj, ICosmeticData cosmetic)
    {
        if (obj?.PreviewArea?.cosmetics == null || cosmetic == null) return;
        if (cosmetic.ProdId.StartsWith(CustomCosmeticsLoader.ModdedPrefix)) return;
        obj.PreviewArea.cosmetics.SetHat(cosmetic.ProdId, GetPreviewColorId());
    }

    private static void PreviewVanillaVisorIfAvailable(PlayerCustomizationMenu obj, ICosmeticData cosmetic)
    {
        if (obj?.PreviewArea?.cosmetics == null || cosmetic == null) return;
        if (cosmetic.ProdId.StartsWith(CustomCosmeticsLoader.ModdedPrefix)) return;
        obj.PreviewArea.cosmetics.SetVisor(cosmetic.ProdId, GetPreviewColorId());
    }

    private void SetupButtons(PlayerCustomizationMenu obj)
    {
        obj.SetItemName("");
        // VisorButton01のセットアップ
        visorButton01 = kisekae.transform.Find("Buttons/VisorButton01").gameObject;
        SetupButton(visorButton01, "VisorButton01", GetTabName(CostumeTabType.Visor1), () =>
        {
            // VisorButton01がクリックされたときの処理
            Logger.Info("VisorButton01 clicked");
            List<ICosmeticData> combinedCosmetics = new();
            foreach (var cosmetic in FastDestroyableSingleton<HatManager>.Instance.GetUnlockedVisors())
            {
                combinedCosmetics.Add(new CosmeticDataWrapperVisor(cosmetic));
            }
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                foreach (var moddedVisor in CustomCosmeticsLoader.LoadedPackages.SelectMany(package => package.visors))
                {
                    combinedCosmetics.Add(new ModdedVisorDataWrapper(moddedVisor));
                }
            }
            ICosmeticData getVisor()
            {
                if (!DataManager.Player.Customization.Visor.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
                    return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(DataManager.Player.Customization.Visor));
                if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
                {
                    var moddedVisor = CustomCosmeticsLoader.GetModdedVisor(DataManager.Player.Customization.Visor);
                    if (moddedVisor != null)
                        return new ModdedVisorDataWrapper(moddedVisor);
                }
                return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_NoVisor"));
            }
            ShowCostumeTab(CostumeTabType.Visor1, obj, combinedCosmetics, getVisor, (cosmetic) =>
            {
                DataManager.Player.Customization.Visor = cosmetic.ProdId;
                if (PlayerControl.LocalPlayer != null)
                    PlayerControl.LocalPlayer.RpcSetVisor(cosmetic.ProdId);
                DataManager.Player.Save();

                // プレビュー画像を更新
                UpdateButtonPreview(visorButton01, cosmetic);
            }, (cosmetic) =>
            {
                ApplyPreviewColor(obj);
                PreviewVanillaVisorIfAvailable(obj, cosmetic);
                CustomCosmeticsLayers.ExistsOrInitialize(obj.PreviewArea.cosmetics).visor1.SetVisor(cosmetic.ProdId, GetPreviewColorId());
            }, () => new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(VisorData.EmptyId)));
        });

        // HatButton01のセットアップ
        hatButton01 = kisekae.transform.Find("Buttons/HatButton01").gameObject;
        SetupButton(hatButton01, "HatButton01", GetTabName(CostumeTabType.Hat1), () =>
        {
            // HatButton01がクリックされたときの処理
            Logger.Info("HatButton01 clicked");
            List<ICosmeticData> combinedCosmetics = new();
            foreach (var cosmetic in FastDestroyableSingleton<HatManager>.Instance.GetUnlockedHats())
            {
                combinedCosmetics.Add(new CosmeticDataWrapperHat(cosmetic));
            }
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                foreach (var moddedHat in CustomCosmeticsLoader.LoadedPackages.SelectMany(package => package.hats))
                {
                    combinedCosmetics.Add(new ModdedHatDataWrapper(moddedHat));
                }
            }
            ICosmeticData getHat()
            {
                if (!DataManager.Player.Customization.Hat.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
                    return new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(DataManager.Player.Customization.Hat));
                if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
                {
                    var moddedHat = CustomCosmeticsLoader.GetModdedHat(DataManager.Player.Customization.Hat);
                    if (moddedHat != null)
                        return new ModdedHatDataWrapper(moddedHat);
                }
                return new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
            }
            ShowCostumeTab(CostumeTabType.Hat1, obj, combinedCosmetics, getHat, (cosmetic) =>
            {
                DataManager.Player.Customization.Hat = cosmetic.ProdId;
                if (PlayerControl.LocalPlayer != null)
                    PlayerControl.LocalPlayer.RpcSetHat(cosmetic.ProdId);
                DataManager.Player.Save();

                // プレビュー画像を更新
                UpdateButtonPreview(hatButton01, cosmetic);
            }, (cosmetic) =>
            {
                ApplyPreviewColor(obj);
                PreviewVanillaHatIfAvailable(obj, cosmetic);
                CustomCosmeticsLayers.ExistsOrInitialize(obj.PreviewArea.cosmetics).hat1.SetHat(cosmetic.ProdId, GetPreviewColorId());
            }, () => new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(HatData.EmptyId)));
        });

        // VisorButton02のセットアップ
        visorButton02 = kisekae.transform.Find("Buttons/VisorButton02").gameObject;
        SetupButton(visorButton02, "VisorButton02", GetTabName(CostumeTabType.Visor2), () =>
        {
            // VisorButton02がクリックされたときの処理
            Logger.Info("VisorButton02 clicked");
            List<ICosmeticData> combinedCosmetics = new();
            foreach (var cosmetic in FastDestroyableSingleton<HatManager>.Instance.GetUnlockedVisors())
            {
                combinedCosmetics.Add(new CosmeticDataWrapperVisor(cosmetic));
            }
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                foreach (var moddedVisor in CustomCosmeticsLoader.LoadedPackages.SelectMany(package => package.visors))
                {
                    combinedCosmetics.Add(new ModdedVisorDataWrapper(moddedVisor));
                }
            }

            ICosmeticData getVisor()
            {
                if (string.IsNullOrEmpty(CustomCosmeticsSaver.CurrentVisor2Id))
                    return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_NoVisor"));
                else
                {
                    if (CustomCosmeticsSaver.CurrentVisor2Id.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
                    {
                        if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
                        {
                            var moddedVisor = CustomCosmeticsLoader.GetModdedVisor(CustomCosmeticsSaver.CurrentVisor2Id);
                            if (moddedVisor != null)
                                return new ModdedVisorDataWrapper(moddedVisor);
                        }
                        return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_NoVisor"));
                    }
                    else
                        return new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(CustomCosmeticsSaver.CurrentVisor2Id));
                }
            }
            ShowCostumeTab(CostumeTabType.Visor2, obj, combinedCosmetics, getVisor, (cosmetic) =>
            {
                CustomCosmeticsSaver.SetVisor2Id(cosmetic.ProdId);
                if (PlayerControl.LocalPlayer != null)
                    PlayerControlRpcExtensions.RpcCustomSetCosmetics(PlayerControl.LocalPlayer.PlayerId, CostumeTabType.Visor2, cosmetic.ProdId, GetDefaultColorId());

                // プレビュー画像を更新
                UpdateButtonPreview(visorButton02, cosmetic);
            }, (cosmetic) =>
            {
                ApplyPreviewColor(obj);
                CustomCosmeticsLayers.ExistsOrInitialize(obj.PreviewArea.cosmetics).visor2.SetVisor(cosmetic.ProdId, GetPreviewColorId());
            }, () => new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(VisorData.EmptyId)));
        });

        // HatButton02のセットアップ
        hatButton02 = kisekae.transform.Find("Buttons/HatButton02").gameObject;
        SetupButton(hatButton02, "HatButton02", GetTabName(CostumeTabType.Hat2), () =>
        {
            // HatButton02がクリックされたときの処理
            Logger.Info("HatButton02 clicked");
            // ModdedデータとAmongUs標準のCosmeticDataを混合するための処理
            List<ICosmeticData> combinedCosmetics = new();

            // 標準のコスメティックを追加
            foreach (var cosmetic in FastDestroyableSingleton<HatManager>.Instance.GetUnlockedHats())
            {
                combinedCosmetics.Add(new CosmeticDataWrapperHat(cosmetic));
            }

            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                foreach (var moddedHat in CustomCosmeticsLoader.moddedHats.Values)
                {
                    combinedCosmetics.Add(new ModdedHatDataWrapper(moddedHat));
                }
            }
            ICosmeticData getHat()
            {
                if (string.IsNullOrEmpty(CustomCosmeticsSaver.CurrentHat2Id))
                    return new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
                else
                {
                    if (CustomCosmeticsSaver.CurrentHat2Id.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
                    {
                        if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
                        {
                            var moddedHat = CustomCosmeticsLoader.GetModdedHat(CustomCosmeticsSaver.CurrentHat2Id);
                            if (moddedHat != null)
                                return new ModdedHatDataWrapper(moddedHat);
                        }
                        return new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
                    }
                    else
                        return new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(CustomCosmeticsSaver.CurrentHat2Id));
                }
            }
            ShowCostumeTab(CostumeTabType.Hat2, obj, combinedCosmetics, getHat, (cosmetic) =>
                {
                    CustomCosmeticsSaver.SetHat2Id(cosmetic.ProdId);
                    if (PlayerControl.LocalPlayer != null)
                        PlayerControlRpcExtensions.RpcCustomSetCosmetics(PlayerControl.LocalPlayer.PlayerId, CostumeTabType.Hat2, cosmetic.ProdId, GetDefaultColorId());

                    // プレビュー画像を更新
                    UpdateButtonPreview(hatButton02, cosmetic);
                }, (cosmetic) =>
                {
                    ApplyPreviewColor(obj);
                    CustomCosmeticsLayers.ExistsOrInitialize(obj.PreviewArea.cosmetics).hat2.SetHat(cosmetic.ProdId, GetPreviewColorId());
                }, () => new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(HatData.EmptyId)));
        });

        // SkinButtonのセットアップ
        skinButton = kisekae.transform.Find("Buttons/SkinButton").gameObject;
        SetupButton(skinButton, "SkinButton", GetTabName(CostumeTabType.Skin), () =>
        {
            ShowCostumeTab(CostumeTabType.Skin, obj, FastDestroyableSingleton<HatManager>.Instance.GetUnlockedSkins().Select(skin => new CosmeticDataWrapperSkin(skin) as ICosmeticData).ToList(), () => new CosmeticDataWrapperSkin(FastDestroyableSingleton<HatManager>.Instance.GetSkinById(DataManager.Player.Customization.Skin)), (cosmetic) =>
            {
                DataManager.Player.Customization.Skin = cosmetic.ProdId;
                if (PlayerControl.LocalPlayer != null)
                    PlayerControl.LocalPlayer.RpcSetSkin(cosmetic.ProdId);

                // プレビュー画像を更新
                UpdateButtonPreview(skinButton, cosmetic);
            }, (cosmetic) =>
            {
                obj.PreviewArea.SetSkin(cosmetic.ProdId, GetPreviewColorId());
            }, () => new CosmeticDataWrapperSkin(FastDestroyableSingleton<HatManager>.Instance.GetSkinById(SkinData.EmptyId)));
        });

        ControllerManager.Instance.SetCurrentSelected(visorButton02.GetComponent<PassiveButton>());
        visorButton02.GetComponent<PassiveButton>().ReceiveMouseOver();

        // 初期プレビューの設定
        InitializeButtonPreviews();
    }

    private void SetupButton(GameObject button, string buttonName, string translated, System.Action onClick)
    {
        if (button == null)
        {
            Logger.Error($"{buttonName} not found in CosmeticMenuKisekae");
            return;
        }

        // テキスト設定（もしテキストコンポーネントがあれば）
        var textComponent = button.transform.Find("Text")?.GetComponent<TextMeshPro>();
        if (textComponent != null)
        {
            textComponent.text = translated;
        }

        // ボタンイベント設定
        var passiveButton = button.AddComponent<PassiveButton>();
        if (button.GetComponent<BoxCollider2D>() != null)
        {
            passiveButton.Colliders = new Collider2D[] { button.GetComponent<BoxCollider2D>() };
        }

        passiveButton.OnClick = new();
        passiveButton.OnClick.AddListener((UnityAction)(() => onClick()));

        ControllerManager.Instance.AddSelectableUiElement(passiveButton);

        // ハイライト処理
        GameObject selectedObject = button.transform.Find("Selected")?.gameObject;
        if (selectedObject != null)
        {
            passiveButton.OnMouseOver = new();
            passiveButton.OnMouseOver.AddListener((UnityAction)(() =>
            {
                selectedObject.SetActive(true);
            }));

            passiveButton.OnMouseOut = new();
            passiveButton.OnMouseOut.AddListener((UnityAction)(() =>
            {
                selectedObject.SetActive(false);
            }));

            // 初期状態では非表示
            selectedObject.SetActive(false);
        }
    }

    private List<Transform> slots;
    private Scroller scroller;

    public Func<ICosmeticData> currentCosmeticFunc_cached;

    public SortedDictionary<string, List<ICosmeticData>> packagedCosmetics;
    public Func<ICosmeticData> emptyCosmeticFunc;
    public Action<ICosmeticData> onSet;
    public Action<ICosmeticData> onPreview;

    private float lastInnerY;
    private int lastFirstVisibleRow = -1;
    private List<Transform> activeSlots;

    private class VirtualCosmeticSlotData
    {
        public ICosmeticData Cosmetic;
        public int SlotIndex;
        public bool IsEmpty;
    }

    private readonly List<VirtualCosmeticSlotData> virtualSlotData = new();
    private readonly List<CustomCosmeticsCostumeSlot> slotPool = new();
    private readonly Dictionary<CustomCosmeticsCostumeSlot, int> boundSlotIndices = new();
    private CustomCosmeticsCostumeSlot virtualSlotPrefab;
    private Transform virtualInner;
    private int virtualItemsPerRow;
    private float virtualOffsetY;
    private float virtualRowHeight;
    private float virtualColumnWidth;
    private float virtualStartX;
    private float virtualSlotScale;
    private string currentCosmeticIdCached = string.Empty;

    private void ShowCostumeTab(CostumeTabType tabType, PlayerCustomizationMenu obj, List<ICosmeticData> unlockedCosmetics, Func<ICosmeticData> currentCosmeticFunc, Action<ICosmeticData> onSet, Action<ICosmeticData> onPreview, Func<ICosmeticData> emptyCosmeticFunc)
    {
        if (tabType != CostumeTabType.Skin)
        {
            CustomCosmeticsUIStart.SetFrameType(CustomCosmeticsUIStart.FrameType.Category);
            obj.PreviewArea.transform.localPosition = new(0.2f, -0.25f, -3f);
            obj.itemName.transform.localPosition = new(0.25f, -1.74f, -5f);
        }

        ClearVirtualizedSlots();
        currentCosmeticIdCached = currentCosmeticFunc()?.ProdId ?? string.Empty;
        slots = [];
        activeSlots = [];
        kisekae.SetActive(false);
        if (CurrentCostumeTab != null)
        {
            GameObject.Destroy(CurrentCostumeTab);
            CurrentCostumeTab = null;
        }
        CurrentCostumeTabType = tabType;
        CurrentCostumeTab = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CosmeticMenuList"), kisekae.transform.parent);
        CurrentCostumeTab.transform.localPosition = new(0, -0.085f, -10);
        CurrentCostumeTab.transform.localScale = Vector3.one * 0.27f;
        CurrentCostumeTab.transform.Find("LeftArea/Scroller/Inner/CategoryText").GetComponent<TextMeshPro>().text = GetTabName(tabType);

        this.emptyCosmeticFunc = emptyCosmeticFunc;
        this.currentCosmeticFunc_cached = currentCosmeticFunc;
        this.onSet = onSet;
        this.onPreview = onPreview;

        var categoryScroller = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CategoryScroller"), CurrentCostumeTab.transform);
        categoryScroller.transform.localPosition = new(-0.05f, -0.085f, -20);
        categoryScroller.transform.localScale = Vector3.one * 1.05f;
        var categoryScrollerscroller = categoryScroller.GetComponentInChildren<Scroller>();
        if (tabType == CostumeTabType.Skin)
        {
            categoryScroller.transform.localPosition = new(10f, -0.085f, -20);
        }

        var slotBase = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CosmeticItemSlot"), CurrentCostumeTab.transform);
        slotBase.SetActive(false);
        if (slotBase.GetComponent<PassiveButton>() == null)
            slotBase.AddComponent<PassiveButton>();
        virtualSlotPrefab = slotBase.AddComponent<CustomCosmeticsCostumeSlot>();
        virtualSlotPrefab.Awake();

        virtualItemsPerRow = tabType != CostumeTabType.Skin ? 6 : 7;
        virtualOffsetY = tabType != CostumeTabType.Skin ? 1.3f : 1.1f;
        virtualRowHeight = tabType != CostumeTabType.Skin ? 2.68f : 2.6f;
        virtualColumnWidth = tabType != CostumeTabType.Skin ? 2.77f : 2.63f;
        virtualStartX = tabType != CostumeTabType.Skin ? -15.69f : -15.78f;
        virtualSlotScale = tabType != CostumeTabType.Skin ? 0.85f : 0.8f;

        scroller = CurrentCostumeTab.transform.Find("LeftArea/Scroller").GetComponent<Scroller>();
        virtualInner = scroller.transform.Find("Inner");

        packagedCosmetics = new();
        foreach (var cosmetic in unlockedCosmetics)
        {
            if (packagedCosmetics.ContainsKey(cosmetic.Package))
                packagedCosmetics[cosmetic.Package].Add(cosmetic);
            else
                packagedCosmetics[cosmetic.Package] = [cosmetic];
        }

        int allI = virtualItemsPerRow;
        int packageIndex = 0;
        var packageKeys = packagedCosmetics.Keys.ToList();
        foreach (var package in packagedCosmetics)
        {
            Logger.Info($"Package!!!: {package.Key} {package.Value.Count}");
            int firstRow = allI / virtualItemsPerRow;

            GameObject packageText = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CosmeticPackageText"), CurrentCostumeTab.transform);
            packageText.transform.SetParent(virtualInner);
            packageText.transform.localScale = Vector3.one * (tabType != CostumeTabType.Skin ? 0.78f : 0.7f);
            TextMeshPro textMesh = packageText.GetComponent<TextMeshPro>();
            textMesh.fontSize = 1.8f;
            textMesh.alignment = TextAlignmentOptions.TopLeft;
            textMesh.text = FastDestroyableSingleton<TranslationController>.Instance.currentLanguage.languageID == SupportedLangs.Japanese ? package.Key : package.Value.First().Package_EN;
            textMesh.color = Color.white;
            textMesh.enableWordWrapping = false;
            textMesh.rectTransform.sizeDelta = new Vector2(35f, 2f);
            packageText.transform.localPosition = new(tabType != CostumeTabType.Skin ? -5.8f : -6.7f, 2.63f - firstRow * virtualRowHeight + 2.4f + virtualOffsetY, -10);

            AddVirtualSlotsForPackage(package.Value, ref allI);

            var category = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("CategoryTubButton"), categoryScrollerscroller.Inner);
            category.transform.localScale = Vector3.one * 0.98f;
            category.transform.localPosition = new(1.95f, 4.6f - packageIndex * 2.6f, -10);
            category.transform.Find("Text").GetComponent<TextMeshPro>().text = package.Key;
            PassiveButton categoryButton = category.AddComponent<PassiveButton>();
            categoryButton.Colliders = new Collider2D[] { category.GetComponentInChildren<BoxCollider2D>() };
            categoryButton.OnClick = new();
            categoryButton.OnClick.AddListener((UnityAction)(() =>
            {
                Logger.Info($"Category clicked: {package.Key}");
                scroller.Inner.transform.localPosition = new(0, -(2.63f - firstRow * virtualRowHeight + virtualOffsetY) + 3.5f, 0);
                scroller.velocity = Vector2.zero;
                UpdateVirtualizedSlots(force: true);
            }));
            categoryButton.OnMouseOut = new();
            categoryButton.OnMouseOver = new();
            if (tabType == CostumeTabType.Skin)
                category.SetActive(false);

            packageIndex++;
            if (packageIndex < packageKeys.Count)
            {
                if (allI % virtualItemsPerRow == 0)
                    allI += virtualItemsPerRow;
                else
                    allI += (virtualItemsPerRow * 2) - (allI % virtualItemsPerRow);
            }
        }

        if (packagedCosmetics.Count > 6)
        {
            categoryScrollerscroller.ContentYBounds.max = (packagedCosmetics.Count - 6) * 2.65f + 0.6f;
        }
        EnsureSlotPool();
        UpdateScrollerBounds();
        UpdateVirtualizedSlots(force: true);
    }

    private void AddVirtualSlotsForPackage(List<ICosmeticData> cosmetics, ref int allI)
    {
        var emptyCosmetic = emptyCosmeticFunc?.Invoke();
        if (emptyCosmetic != null && !cosmetics.Any(x => x.ProdId == emptyCosmetic.ProdId))
        {
            virtualSlotData.Add(new VirtualCosmeticSlotData
            {
                Cosmetic = emptyCosmetic,
                SlotIndex = allI++,
                IsEmpty = true
            });
        }

        foreach (var cosmetic in cosmetics)
        {
            virtualSlotData.Add(new VirtualCosmeticSlotData
            {
                Cosmetic = cosmetic,
                SlotIndex = allI++,
                IsEmpty = false
            });
        }
    }

    private void EnsureSlotPool()
    {
        int visibleRowsWithBuffer = 9;
        int poolSize = Mathf.Min(virtualSlotData.Count, virtualItemsPerRow * visibleRowsWithBuffer);
        for (int i = slotPool.Count; i < poolSize; i++)
        {
            var slot = GameObject.Instantiate(virtualSlotPrefab, virtualInner);
            slot.Awake();
            slot.transform.localScale = Vector3.one * virtualSlotScale;
            slot.button.Colliders = new Collider2D[] { slot.GetComponent<BoxCollider2D>() };
            slot.gameObject.SetActive(false);
            slotPool.Add(slot);
            slots.Add(slot.transform);
            ControllerManager.Instance.AddSelectableUiElement(slot.button);
            SetupSlotEvents(slot);
        }
    }

    private void SetupSlotEvents(CustomCosmeticsCostumeSlot slot)
    {
        slot.button.OnClick = new();
        slot.button.OnClick.AddListener((UnityAction)(() =>
        {
            if (!boundSlotIndices.TryGetValue(slot, out int currentIndex)) return;
            var currentData = virtualSlotData[currentIndex].Cosmetic;
            if (selectedButton != null)
            {
                selectedButton.SelectButton(false);
                selectedButton.transform.Find("Selected")?.gameObject.SetActive(false);
            }
            slot.button.SelectButton(true);
            selectedButton = slot.button;
            selectedButton.transform.Find("Selected")?.gameObject.SetActive(true);
            currentCosmeticIdCached = currentData.ProdId;
            SetCosmetic(currentData, onSet);
            PreviewCosmetic(currentData, PlayerCustomizationMenu.Instance, onPreview);
        }));

        slot.button.OnMouseOver = new();
        slot.button.OnMouseOver.AddListener((UnityAction)(() =>
        {
            if (!boundSlotIndices.TryGetValue(slot, out int currentIndex)) return;
            if (selectedButton != slot.button)
                slot.transform.Find("Selected")?.gameObject.SetActive(true);
            PreviewCosmetic(virtualSlotData[currentIndex].Cosmetic, PlayerCustomizationMenu.Instance, onPreview);
        }));

        slot.button.OnMouseOut = new();
        slot.button.OnMouseOut.AddListener((UnityAction)(() =>
        {
            if (selectedButton != slot.button)
                slot.transform.Find("Selected")?.gameObject.SetActive(false);
            PreviewCosmetic(currentCosmeticFunc_cached(), PlayerCustomizationMenu.Instance, onPreview);
        }));
    }

    private void UpdateVirtualizedSlots(bool force = false)
    {
        if (scroller == null || virtualInner == null || virtualSlotData.Count == 0 || slotPool.Count == 0)
            return;

        float currentInnerY = scroller.Inner.transform.localPosition.y;
        if (!force && Mathf.Approximately(currentInnerY, lastInnerY))
            return;
        lastInnerY = currentInnerY;

        int firstVisibleRow = Mathf.Max(0, Mathf.FloorToInt((currentInnerY - 1f) / virtualRowHeight));
        if (!force && firstVisibleRow == lastFirstVisibleRow)
            return;
        lastFirstVisibleRow = firstVisibleRow;
        int lastVisibleRow = firstVisibleRow + 8;

        int firstSlotIndex = firstVisibleRow * virtualItemsPerRow;
        int lastSlotIndex = (lastVisibleRow + 1) * virtualItemsPerRow - 1;

        int visibleStart = BinarySearchFirstGE(firstSlotIndex);
        int visibleEnd = BinarySearchLastLE(lastSlotIndex);

        selectedButton = null;
        foreach (var slot in slotPool)
        {
            if (boundSlotIndices.TryGetValue(slot, out int dataIndex) &&
                (dataIndex < visibleStart || dataIndex > visibleEnd))
            {
                boundSlotIndices.Remove(slot);
                slot.ClearPreview();
                slot.gameObject.SetActive(false);
            }
        }

        // 同じデータには同じ枠を使い、スクロールで新しく入った行だけを読み込む。
        for (int dataIndex = visibleStart; dataIndex <= visibleEnd; dataIndex++)
        {
            BindVirtualSlot(slotPool[dataIndex % slotPool.Count], dataIndex);
        }
    }

    private int BinarySearchFirstGE(int targetSlotIndex)
    {
        int lo = 0, hi = virtualSlotData.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (virtualSlotData[mid].SlotIndex < targetSlotIndex)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private int BinarySearchLastLE(int targetSlotIndex)
    {
        int lo = 0, hi = virtualSlotData.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (virtualSlotData[mid].SlotIndex <= targetSlotIndex)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo - 1;
    }

    private void BindVirtualSlot(CustomCosmeticsCostumeSlot slot, int dataIndex)
    {
        var data = virtualSlotData[dataIndex];
        var cosmetic = data.Cosmetic;
        bool isNewBinding = !boundSlotIndices.TryGetValue(slot, out int currentIndex) || currentIndex != dataIndex;
        if (isNewBinding)
        {
            int col = data.SlotIndex % virtualItemsPerRow;
            int row = data.SlotIndex / virtualItemsPerRow;
            slot.transform.localPosition = new(virtualStartX + col * virtualColumnWidth, 2.63f - row * virtualRowHeight + virtualOffsetY, -10);
            slot.gameObject.SetActive(true);
            boundSlotIndices[slot] = dataIndex;
        }

        var selected = slot.transform.Find("Selected")?.gameObject;
        bool isCurrent = cosmetic.ProdId == currentCosmeticIdCached;
        selected?.SetActive(isCurrent);
        slot.button.SelectButton(isCurrent);
        if (isCurrent)
            selectedButton = slot.button;

        if (!isNewBinding)
            return;

        slot.ClearPreview();
        if (!data.IsEmpty)
            slot.LoadPreview(cosmetic, GetPreviewColorId());
    }

    private void ClearVirtualizedSlots()
    {
        foreach (var slot in slotPool)
        {
            if (slot != null)
                GameObject.Destroy(slot.gameObject);
        }
        ControllerManager.Instance.ClearDestroyedSelectableUiElements();
        slotPool.Clear();
        boundSlotIndices.Clear();
        virtualSlotData.Clear();
        virtualSlotPrefab = null;
        virtualInner = null;
        lastFirstVisibleRow = -1;
        // プールの GameObject を破棄したので、selectedButton もクリアする。
        // クリアしないと破棄済みオブジェクトを指したままになり、次回メニューを開いたときに
        // SetupSlotEvents の OnClick で selectedButton.SelectButton(false) が破棄済みオブジェクトにアクセスしてしまう。
        selectedButton = null;
    }

    private static PassiveButton selectedButton;

    private void PreviewCosmetic(ICosmeticData cosmetic, PlayerCustomizationMenu obj, Action<ICosmeticData> onPreview)
    {
        if (cosmetic != null)
        {
            ApplyPreviewColor(obj);
            onPreview(cosmetic);
            if (cosmetic.ProdId.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
            {
                obj.SetItemName(cosmetic.GetItemName() + "\n by " + cosmetic.Author);
            }
            else
                obj.SetItemName(cosmetic.GetItemName());
        }
    }

    private void SetCosmetic(ICosmeticData cosmetic, Action<ICosmeticData> onSet)
    {
        if (cosmetic != null)
        {
            onSet(cosmetic);
        }
    }

    private static string GetTabName(CostumeTabType tabType)
    {
        switch (tabType)
        {
            case CostumeTabType.Visor1:
                return FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.Visor) + " 1";
            case CostumeTabType.Hat1:
                return FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.HatLabel) + " 1";
            case CostumeTabType.Visor2:
                return FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.Visor) + " 2";
            case CostumeTabType.Hat2:
                return FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.HatLabel) + " 2";
            case CostumeTabType.Skin:
                return FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.SkinLabel);
            default:
                throw new Exception($"Invalid costume tab type: {tabType}");
        }
    }

    public override void Update()
    {
        if (scroller == null) return;
        UpdateVirtualizedSlots();
    }

    private void UpdateScrollerBounds()
    {
        if (scroller == null) return;
        float offSetY = CurrentCostumeTabType != CostumeTabType.Skin ? 1.3f : 1.1f;
        int itemsPerRow = CurrentCostumeTabType != CostumeTabType.Skin ? 6 : 7;

        int totalPotentialItems = itemsPerRow;
        string emptyProdId = emptyCosmeticFunc?.Invoke()?.ProdId;
        int pkgIndex = 0;
        int pkgCount = packagedCosmetics.Count;
        foreach (var package in packagedCosmetics)
        {
            totalPotentialItems += package.Value.Count + (package.Value.Any(x => x.ProdId == emptyProdId) ? 0 : 1);
            if (pkgIndex < pkgCount - 1)
            {
                if (totalPotentialItems % itemsPerRow == 0)
                    totalPotentialItems += itemsPerRow;
                else
                    totalPotentialItems += (itemsPerRow * 2) - (totalPotentialItems % itemsPerRow);
            }
            pkgIndex++;
        }

        float contentYBounds = 0;
        if (totalPotentialItems > 35)
        {
            int extraRows = Mathf.CeilToInt((totalPotentialItems - 35) / (float)itemsPerRow);
            float rowHeight = (CurrentCostumeTabType != CostumeTabType.Skin ? 2.7f : 2.6f);
            contentYBounds = extraRows * rowHeight - 1f;
        }
        scroller.ContentYBounds = new(0, contentYBounds > 0 ? contentYBounds : 0);
    }

    public override void Hide()
    {
        ClearVirtualizedSlots();
        GameObject.Destroy(kisekae);
        kisekae = null;
        if (CurrentCostumeTab != null)
        {
            GameObject.Destroy(CurrentCostumeTab);
            CurrentCostumeTab = null;
        }
        HashSet<string> usingCosmetics = new();
        if (PlayerControl.LocalPlayer != null)
        {
            foreach (PlayerControl player in PlayerControl.AllPlayerControls)
            {
                CustomCosmeticsLayer customCosmeticsLayer = CustomCosmeticsLayers.ExistsOrInitialize(player.cosmetics);
                if (customCosmeticsLayer == null) continue;
                usingCosmetics.Add(customCosmeticsLayer.hat1?.Hat?.ProdId);
                usingCosmetics.Add(customCosmeticsLayer.hat2?.Hat?.ProdId);
                usingCosmetics.Add(customCosmeticsLayer.visor1?.Visor?.ProdId);
                usingCosmetics.Add(customCosmeticsLayer.visor2?.Visor?.ProdId);
            }
        }
        if (this.packagedCosmetics != null)
        {
            foreach (var cosmeticList in this.packagedCosmetics.Values)
            {
                foreach (var cosmetic in cosmeticList)
                {
                    if (!usingCosmetics.Contains(cosmetic.ProdId))
                        cosmetic.SetDoUnload();
                }
            }
            this.packagedCosmetics.Clear();
            this.packagedCosmetics = null;
        }
        slots = null;
        activeSlots = null;
        PlayerCustomizationMenu.Instance.PreviewArea.transform.localPosition = new(0f, -0.25f, -3f);
        PlayerCustomizationMenu.Instance.itemName.transform.localPosition = new(0f, -1.74f, -5f);
        Resources.UnloadUnusedAssets();
    }

    // ボタンのプレビュー画像を更新するメソッド
    private void UpdateButtonPreview(GameObject button, ICosmeticData cosmetic)
    {
        var previewRenderer = button.transform.Find("Preview")?.GetComponent<SpriteRenderer>();
        var previewRendererBack = button.transform.Find("PreviewBack")?.GetComponent<SpriteRenderer>();
        Logger.Info($"UpdateButtonPreview: {button.name}, {cosmetic.ProdId}");
        if (previewRenderer != null && previewRendererBack != null && cosmetic != null)
        {
            // アセットを非同期ロード
            cosmetic.LoadAsync(() =>
            {
                // ロード完了後にスプライトを設定
                previewRenderer.sprite = cosmetic.Asset;
                previewRendererBack.sprite = cosmetic.Asset_Back;
                // 色適応が必要な場合は色を設定
                if (cosmetic.PreviewCrewmateColor)
                {
                    previewRenderer.material = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
                    PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(previewRenderer, false);
                    PlayerMaterial.SetColors(GetPreviewColorId(), previewRenderer);
                    previewRendererBack.material = FastDestroyableSingleton<HatManager>.Instance.PlayerMaterial;
                    PlayerMaterial.SetMaskLayerBasedOnLocalPlayer(previewRendererBack, false);
                    PlayerMaterial.SetColors(GetPreviewColorId(), previewRendererBack);
                }
                else
                {
                    previewRenderer.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
                    previewRendererBack.material = FastDestroyableSingleton<HatManager>.Instance.DefaultShader;
                }
            });
        }
    }

    // 初期プレビューの設定
    private void InitializeButtonPreviews()
    {
        // Visor1のプレビュー初期化
        ICosmeticData visor1Data;
        if (DataManager.Player.Customization.Visor.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                var moddedVisor = CustomCosmeticsLoader.GetModdedVisor(DataManager.Player.Customization.Visor);
                if (moddedVisor != null)
                    visor1Data = new ModdedVisorDataWrapper(moddedVisor);
                else
                    visor1Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_NoVisor"));
            }
            else
            {
                visor1Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_NoVisor"));
            }
        }
        else
        {
            visor1Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(DataManager.Player.Customization.Visor));
        }
        UpdateButtonPreview(visorButton01, visor1Data);

        // Hat1のプレビュー初期化
        ICosmeticData hat1Data;
        if (DataManager.Player.Customization.Hat.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                var moddedHat = CustomCosmeticsLoader.GetModdedHat(DataManager.Player.Customization.Hat);
                if (moddedHat != null)
                    hat1Data = new ModdedHatDataWrapper(moddedHat);
                else
                    hat1Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
            }
            else
            {
                hat1Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
            }
        }
        else
        {
            hat1Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(DataManager.Player.Customization.Hat));
        }
        UpdateButtonPreview(hatButton01, hat1Data);

        // Visor2のプレビュー初期化
        ICosmeticData visor2Data;
        if (string.IsNullOrEmpty(CustomCosmeticsSaver.CurrentVisor2Id))
        {
            visor2Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_EmptyVisor"));
        }
        else if (CustomCosmeticsSaver.CurrentVisor2Id.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                var moddedVisor = CustomCosmeticsLoader.GetModdedVisor(CustomCosmeticsSaver.CurrentVisor2Id);
                if (moddedVisor != null)
                    visor2Data = new ModdedVisorDataWrapper(moddedVisor);
                else
                    visor2Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_EmptyVisor"));
            }
            else
            {
                visor2Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById("visor_EmptyVisor"));
            }
        }
        else
        {
            visor2Data = new CosmeticDataWrapperVisor(FastDestroyableSingleton<HatManager>.Instance.GetVisorById(CustomCosmeticsSaver.CurrentVisor2Id));
        }
        UpdateButtonPreview(visorButton02, visor2Data);

        // Hat2のプレビュー初期化
        ICosmeticData hat2Data;
        if (string.IsNullOrEmpty(CustomCosmeticsSaver.CurrentHat2Id))
        {
            hat2Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
        }
        else if (CustomCosmeticsSaver.CurrentHat2Id.StartsWith(CustomCosmeticsLoader.ModdedPrefix))
        {
            if (CustomCosmeticsLoader.ShouldShowModdedCosmetics)
            {
                var moddedHat = CustomCosmeticsLoader.GetModdedHat(CustomCosmeticsSaver.CurrentHat2Id);
                if (moddedHat != null)
                    hat2Data = new ModdedHatDataWrapper(moddedHat);
                else
                    hat2Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
            }
            else
            {
                hat2Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById("hat_NoHat"));
            }
        }
        else
        {
            hat2Data = new CosmeticDataWrapperHat(FastDestroyableSingleton<HatManager>.Instance.GetHatById(CustomCosmeticsSaver.CurrentHat2Id));
        }
        UpdateButtonPreview(hatButton02, hat2Data);

        // Skinのプレビュー初期化
        var skinData = new CosmeticDataWrapperSkin(FastDestroyableSingleton<HatManager>.Instance.GetSkinById(DataManager.Player.Customization.Skin));
        UpdateButtonPreview(skinButton, skinData);
    }
}
public class CustomCosmeticsCostumeSlot : MonoBehaviour
{
    public PassiveButton button;
    public SpriteRenderer spriteRenderer;
    private AddressableAsset<PreviewViewData> previewAsset;
    private int previewRequest;

    // 本体のSetPreviewは呼ぶたびにAddressableAssetHandlerを追加する。
    // 再利用する枠ではアセットを1件だけ所有し、変更・破棄時に解放する。
    internal void LoadPreview(ICosmeticData cosmetic, int colorId)
    {
        int request = previewRequest;
        if (cosmetic is CosmeticDataWrapper vanilla)
        {
            var reference = vanilla.ToCosmeticData().PreviewData;
            if (reference == null || !reference.RuntimeKeyIsValid())
                return;

            var asset = new AddressableAsset<PreviewViewData>(reference);
            previewAsset = asset;
            asset.LoadAsync((Il2CppSystem.Action)(() =>
            {
                if (this == null || request != previewRequest || spriteRenderer == null)
                    return;

                spriteRenderer.sprite = asset.GetAsset()?.PreviewSprite;
                vanilla.ApplyPreviewMaterial(spriteRenderer, colorId);
            }), null, (Il2CppSystem.Action)(() =>
            {
                // ロード中に枠が再利用された場合、完了してから参照を解放する。
                if (this == null || request != previewRequest)
                    asset.Unload();
            }));
            return;
        }

        cosmetic.LoadAsync(() =>
        {
            if (this != null && request == previewRequest && spriteRenderer != null)
                cosmetic.SetPreview(spriteRenderer, colorId);
        });
    }

    public void ClearPreview()
    {
        previewRequest++;
        if (spriteRenderer != null)
            spriteRenderer.sprite = null;
        // ロード中のDestroyは本体の完了コールバックを壊すため、完了側に解放を任せる。
        if (previewAsset != null && !previewAsset.IsLoading())
            previewAsset.Unload();
        previewAsset = null;
    }

    public void OnDestroy()
    {
        ClearPreview();
    }

    public void Awake()
    {
        if (button == null)
            button = GetComponent<PassiveButton>();
        if (spriteRenderer == null)
            spriteRenderer = transform.Find("Slot").GetComponent<SpriteRenderer>();
    }
}
