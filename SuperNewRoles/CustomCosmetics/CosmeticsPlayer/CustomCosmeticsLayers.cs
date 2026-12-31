using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime;
using PowerTools;
using SuperNewRoles.CustomCosmetics;
using SuperNewRoles.Modules;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace SuperNewRoles.CustomCosmetics.CosmeticsPlayer;

public enum CustomOutfitType
{
    None,
    Default,
    Camouflager,
    Shapeshifter,
}
public static class CustomCosmeticsLayers
{
    public static Dictionary<int, CustomCosmeticsLayer> layers = new();
    public static Dictionary<int, CustomVisorLayer> visorLayer1s = new();
    public static Dictionary<int, CustomVisorLayer> visorLayer2s = new();
    public static bool Exists(CosmeticsLayer cosmeticsLayer, out CustomCosmeticsLayer layer)
    {
        layer = null;
        return cosmeticsLayer != null && layers != null && layers.TryGetValue(cosmeticsLayer.GetInstanceID(), out layer) && layer != null;
    }
    public static CustomCosmeticsLayer ExistsOrInitialize(CosmeticsLayer cosmeticsLayer)
    {
        if (Exists(cosmeticsLayer, out var layer))
            return layer;

        // 緊急会議・死体通報の演出には装備の表示先を持たないモデルもあり、
        // 本体はそのモデルにも通常と同じ衣装設定を呼ぶ。投票欄や通常のキル演出は対象外。
        if (cosmeticsLayer != null && cosmeticsLayer.hat == null && cosmeticsLayer.visor == null
            && cosmeticsLayer.GetComponentInParent(Il2CppType.Of<MeetingCalledAnimation>(), true) != null)
            return null;

        return Initialize(cosmeticsLayer);
    }
    public static CustomCosmeticsLayer Initialize(CosmeticsLayer cosmeticsLayer)
    {
        if (cosmeticsLayer == null)
        {
            Logger.Error("Initialize failed cosmeticsLayer is null");
            Logger.Error(new System.Diagnostics.StackTrace().ToString());
            return null;
        }
        if (layers == null)
        {
            Logger.Error("Initialize failed layers is null");
            Logger.Error(new System.Diagnostics.StackTrace().ToString());
            return null;
        }
        if (cosmeticsLayer.hat == null || cosmeticsLayer.visor == null)
        {
            Logger.Error("Initialize failed hat or visor is null");
            Logger.Error(new System.Diagnostics.StackTrace().ToString());
            return null;
        }
        try
        {
            CustomCosmeticsLayerOwner owner = cosmeticsLayer.gameObject.GetComponent<CustomCosmeticsLayerOwner>();
            if (owner == null)
                owner = cosmeticsLayer.gameObject.AddComponent<CustomCosmeticsLayerOwner>();
            owner.CosmeticsLayer = cosmeticsLayer;
            owner.VisorInstanceId = cosmeticsLayer.visor.GetInstanceID();
            return layers[cosmeticsLayer.GetInstanceID()] = new CustomCosmeticsLayer(cosmeticsLayer);
        }
        catch (Exception e)
        {
            Logger.Error("Initialize failed: " + e.Message);
            // キャッシュを残さないように削除する
            Unregister(cosmeticsLayer);
            return null;
        }
    }
    public static (CustomVisorLayer layer1, CustomVisorLayer layer2) GetVisorLayers(VisorLayer visorLayer)
    {
        return (visorLayer1s.TryGetValue(visorLayer.GetInstanceID(), out var layer1) ? layer1 : null, visorLayer2s.TryGetValue(visorLayer.GetInstanceID(), out var layer2) ? layer2 : null);
    }

    private static void RemoveLayer(int id)
    {
        if (layers.Remove(id, out var layer))
            layer?.VoteClip?.Dispose();
    }

    public static void Unregister(CosmeticsLayer cosmeticsLayer)
    {
        // Unity の破棄済みオブジェクトは == null だが参照は残る。OnDestroy から外せるように is null だけ見る。
        if (cosmeticsLayer is null)
            return;

        RemoveLayer(cosmeticsLayer.GetInstanceID());
        TryRemoveVisorEntries(cosmeticsLayer);
    }

    internal static void Unregister(CosmeticsLayer cosmeticsLayer, int visorInstanceId)
    {
        // 親の OnDestroy 時点で visor が先に破棄されても、所有者が保持したIDで解除する。
        if (cosmeticsLayer is null)
            return;

        RemoveLayer(cosmeticsLayer.GetInstanceID());
        if (visorInstanceId != 0)
        {
            visorLayer1s.Remove(visorInstanceId);
            visorLayer2s.Remove(visorInstanceId);
        }
        else
            TryRemoveVisorEntries(cosmeticsLayer);
    }

    private static void TryRemoveVisorEntries(CosmeticsLayer cosmeticsLayer)
    {
        // 破棄済みなら visor に触れない（?. は Unity の偽 null を見ない）。
        if (cosmeticsLayer == null)
            return;
        VisorLayer visor = cosmeticsLayer.visor;
        if (visor == null)
            return;
        int visorId = visor.GetInstanceID();
        visorLayer1s.Remove(visorId);
        visorLayer2s.Remove(visorId);
    }

    public static void RemoveDestroyedEntries()
    {
        RemoveLayerEntries(entry => entry.Value == null || entry.Value.cosmeticsLayer == null);
        RemoveDestroyedVisorEntries(visorLayer1s);
        RemoveDestroyedVisorEntries(visorLayer2s);
    }

    public static void RemoveEntriesExceptLivingPlayers()
    {
        var keepLayerIds = new HashSet<int>();
        var keepVisorIds = new HashSet<int>();
        var allPlayerLayerIds = new HashSet<int>();
        if (PlayerControl.AllPlayerControls != null)
        {
            foreach (var player in PlayerControl.AllPlayerControls)
            {
                if (player == null || player.cosmetics == null)
                    continue;
                allPlayerLayerIds.Add(player.cosmetics.GetInstanceID());
                if (player.Data != null && player.Data.Disconnected)
                    continue;
                keepLayerIds.Add(player.cosmetics.GetInstanceID());
                if (player.cosmetics.visor != null)
                    keepVisorIds.Add(player.cosmetics.visor.GetInstanceID());
            }
        }

        // プレイヤーに属さない生存レイヤーはロビープレビューなので残す
        foreach (var entry in layers)
        {
            if (allPlayerLayerIds.Contains(entry.Key))
                continue;
            var cosmeticsLayer = entry.Value != null ? entry.Value.cosmeticsLayer : null;
            if (cosmeticsLayer == null)
                continue;
            keepLayerIds.Add(entry.Key);
            if (cosmeticsLayer.visor != null)
                keepVisorIds.Add(cosmeticsLayer.visor.GetInstanceID());
        }

        RemoveLayerEntries(entry => !keepLayerIds.Contains(entry.Key));
        RemoveVisorEntriesExcept(visorLayer1s, keepVisorIds);
        RemoveVisorEntriesExcept(visorLayer2s, keepVisorIds);
    }

    private static void RemoveLayerEntries(Func<KeyValuePair<int, CustomCosmeticsLayer>, bool> shouldRemove)
    {
        List<int> removeIds = null;
        foreach (var entry in layers)
        {
            if (!shouldRemove(entry))
                continue;
            removeIds ??= new List<int>();
            removeIds.Add(entry.Key);
            var layer = entry.Value;
            layer?.DestroyDisplayRoots();
            TryRemoveVisorEntries(layer != null ? layer.cosmeticsLayer : null);
        }
        if (removeIds == null)
            return;
        foreach (var id in removeIds)
            RemoveLayer(id);
    }

    private static void RemoveDestroyedVisorEntries(Dictionary<int, CustomVisorLayer> visorLayers)
    {
        List<int> removeIds = null;
        foreach (var entry in visorLayers)
        {
            if (entry.Value != null)
                continue;
            removeIds ??= new List<int>();
            removeIds.Add(entry.Key);
        }
        if (removeIds == null)
            return;
        foreach (var id in removeIds)
            visorLayers.Remove(id);
    }

    private static void RemoveVisorEntriesExcept(Dictionary<int, CustomVisorLayer> visorLayers, HashSet<int> keepIds)
    {
        List<int> removeIds = null;
        foreach (var id in visorLayers.Keys)
        {
            if (keepIds.Contains(id))
                continue;
            removeIds ??= new List<int>();
            removeIds.Add(id);
        }
        if (removeIds == null)
            return;
        foreach (var id in removeIds)
            visorLayers.Remove(id);
    }
}

/// <summary>
/// 親 CosmeticsLayer の破棄を監視する。子の hat/visor の破棄では登録を解除しない。
/// </summary>
internal sealed class CustomCosmeticsLayerOwner : MonoBehaviour
{
    public CosmeticsLayer CosmeticsLayer;
    public int VisorInstanceId;

    private void OnDestroy()
    {
        CustomCosmeticsLayers.Unregister(CosmeticsLayer, VisorInstanceId);
    }
}

public class CustomCosmeticsLayer
{
    public CosmeticsLayer cosmeticsLayer;
    public GameObject ModdedCosmetics;
    private GameObject visorRoot;
    internal bool HasExileHats { get; private set; }
    internal bool HasAttachedVisors => visorRoot != null;
    internal VoteAreaCosmeticsClip VoteClip;
    public CustomHatLayer hat1;
    public CustomHatLayer hat2;
    public CustomVisorLayer visor1;
    public CustomVisorLayer visor2;
    public (bool hat1, bool hat2) HideBody = (false, false);

    internal void SetDisplayActive(bool visible)
    {
        ModdedCosmetics.SetActive(visible);
        if (visorRoot != null)
            visorRoot.SetActive(visible);
    }

    internal void DestroyDisplayRoots()
    {
        if (ModdedCosmetics != null)
            UnityEngine.Object.Destroy(ModdedCosmetics);
        if (visorRoot != null)
            UnityEngine.Object.Destroy(visorRoot);
    }

    internal void AttachExileCosmetics()
    {
        if (HasExileHats) return;

        // 追放演出ではマップごとに標準の帽子とバイザーが別々に動く。
        // バイザーを分離し、帽子だけが残ったルートを標準の帽子に追従させる。
        AttachVisors();
        ModdedCosmetics.transform.SetParent(cosmeticsLayer.hat.transform, false);
        ModdedCosmetics.transform.localPosition = Vector3.zero;
        ModdedCosmetics.transform.localRotation = Quaternion.identity;
        hat1.AttachToExileHat();
        hat2.AttachToExileHat();
        HasExileHats = true;
    }

    internal void AttachKillOverlayVisors(bool faceLeft)
    {
        AttachVisors();
        // キル演出では読み込み完了時に指定の向きでスプライトを選ぶ。
        visor1.Image.flipX = faceLeft;
        visor2.Image.flipX = faceLeft;
    }

    private void AttachVisors()
    {
        if (HasAttachedVisors) return;
        var visor = cosmeticsLayer.visor.transform;
        visorRoot = new GameObject("AttachedVisors") { layer = ModdedCosmetics.layer };
        visorRoot.transform.SetParent(visor, false);
        // 初期フレームの拡縮に依存せず、元の描画順を保つ。
        visorRoot.transform.localPosition = new Vector3(0f, 0f, ModdedCosmetics.transform.localPosition.z - visor.localPosition.z);
        visorRoot.SetActive(ModdedCosmetics.activeSelf);
        visor1.AttachToVisor(visorRoot.transform);
        visor2.AttachToVisor(visorRoot.transform);
    }

    internal void SetMaterialColor(int color)
    {
        if ((uint)color >= Palette.PlayerColors.Length) return;

        hat1?.SetMaterialColor(color);
        hat2?.SetMaterialColor(color);
        visor1?.SetMaterialColor(color);
        visor2?.SetMaterialColor(color);
    }

    public CustomCosmeticsLayer(CosmeticsLayer cosmeticsLayer)
    {
        cosmeticsLayer.transform.parent.gameObject.AddComponent<SortingGroup>();
        this.cosmeticsLayer = cosmeticsLayer;

        if (cosmeticsLayer.bodySprites != null)
        {
            foreach (var bodySprite in cosmeticsLayer.bodySprites)
            {
                if (bodySprite?.BodySprite != null)
                    bodySprite.BodySprite.sortingOrder = 6;
            }
        }
        if (cosmeticsLayer.skin != null)
        {
            foreach (var spriteRenderer in cosmeticsLayer.skin.GetComponentsInChildren<SpriteRenderer>())
            {
                spriteRenderer.sortingOrder = 7;
            }
        }
        if (cosmeticsLayer.nameTextContainer != null)
        {
            foreach (var textMeshPro in cosmeticsLayer.nameTextContainer.GetComponentsInChildren<TextMeshPro>())
            {
                textMeshPro.sortingOrder = 500;
            }
        }

        ModdedCosmetics = new GameObject("ModdedCosmetics");
        ModdedCosmetics.transform.parent = cosmeticsLayer.transform;
        ModdedCosmetics.transform.localPosition = new(0, 0, -0.0001f);
        ModdedCosmetics.transform.localScale = Vector3.one;
        ModdedCosmetics.transform.localRotation = Quaternion.identity;
        ModdedCosmetics.layer = cosmeticsLayer.gameObject.layer;
        ModdedCosmetics.SetActive(CustomCosmeticsLoader.IsRuntimeEnabled);

        cosmeticsLayer.transform.localPosition = new(0, 0, -0.0001f);

        var hat = cosmeticsLayer.hat;
        // プレイヤーのハットはアニメーションで親のZが本体に同期する。
        // Backをさらに奥に置くとデッキに隠れるため、前後関係はsortingOrderだけで決める。
        bool isPlayer = cosmeticsLayer.transform.parent.GetComponent<PlayerControl>() != null;
        visor1 = CreateVisorLayer(cosmeticsLayer, "visor1", -0.8f, 11);
        hat1 = CreateHatLayer(cosmeticsLayer, hat, "hat1", isPlayer ? 0f : 0.7f, 10, 4);
        hat1.LayerNumber = 1;
        visor2 = CreateVisorLayer(cosmeticsLayer, "visor2", -0.51f, 9);
        hat2 = CreateHatLayer(cosmeticsLayer, hat, "hat2", isPlayer ? 0f : 0.6f, 8, 5);
        hat2.LayerNumber = 2;

        CustomCosmeticsLayers.visorLayer1s[cosmeticsLayer.visor.GetInstanceID()] = visor1;
        CustomCosmeticsLayers.visorLayer2s[cosmeticsLayer.visor.GetInstanceID()] = visor2;
    }
    private CustomVisorLayer CreateVisorLayer(CosmeticsLayer cosmeticsLayer, string visorName, float z, int sortingOrder)
    {
        CustomVisorLayer visorLayer = new GameObject(visorName).AddComponent<CustomVisorLayer>();
        visorLayer.CosmeticLayer = cosmeticsLayer;
        visorLayer.transform.parent = ModdedCosmetics.transform;
        visorLayer.transform.localScale = Vector3.one;
        visorLayer.transform.localRotation = Quaternion.identity;
        visorLayer.gameObject.layer = cosmeticsLayer.gameObject.layer;
        visorLayer.Image = visorLayer.gameObject.AddComponent<SpriteRenderer>();
        visorLayer.Image.sortingOrder = sortingOrder;

        // 位置を設定する前に親子関係を確立
        visorLayer.transform.localPosition = Vector3.zero;
        // 明示的にワールド座標をリセット
        visorLayer.transform.position = cosmeticsLayer.transform.position;
        // その後、ローカル座標を設定
        visorLayer.transform.localPosition = new Vector3(cosmeticsLayer.visor.transform.localPosition.x, cosmeticsLayer.visor.transform.localPosition.y, z);

        visorLayer.SetLocalZ(z);

        var nodes = cosmeticsLayer.currentBodySprite.BodySprite.GetComponent<SpriteAnimNodes>();
        var anims = cosmeticsLayer.transform.parent.GetComponentInChildren<PlayerAnimations>();
        if (nodes != null && anims != null)
        {
            SpriteAnimNodeSync nodeSync = visorLayer.gameObject.AddComponent<SpriteAnimNodeSync>();
            nodeSync.Parent = nodes;
            nodeSync.ParentRenderer = cosmeticsLayer.currentBodySprite.BodySprite;
            nodeSync.Renderer = cosmeticsLayer.currentBodySprite.BodySprite;
            nodeSync.NodeId = 1;
            anims.group.NodeSyncs.Add(nodeSync);
            visorLayer.nodeSync = nodeSync;
        }
        visorLayer.vanillaNodeSyncs = cosmeticsLayer.visor.GetComponents<SpriteAnimNodeSync>().ToList();
        visorLayer.RefreshUpdateState();
        // if (cosmeticsLayer.visor)
        return visorLayer;
    }
    private CustomHatLayer CreateHatLayer(CosmeticsLayer baseLayer, HatParent hatParent, string hatName, float backOffsetZ, int sortingOrder, int sortingOrderBack)
    {
        // 新しいCustomHatLayerの生成と共通設定の適用
        CustomHatLayer hatLayer = new GameObject(hatName).AddComponent<CustomHatLayer>();
        hatLayer.transform.parent = ModdedCosmetics.transform;
        hatLayer.transform.localPosition = new Vector3(hatParent.transform.localPosition.x, hatParent.transform.localPosition.y, -0.5999f);
        hatLayer.transform.localScale = Vector3.one;
        hatLayer.Parent = hatParent.Parent;
        hatLayer.gameObject.layer = baseLayer.gameObject.layer;
        hatLayer.CosmeticLayer = baseLayer;

        if (hatParent.SpriteSyncNode == null)
            hatParent.SpriteSyncNode = hatParent.GetComponent<SpriteAnimNodeSync>();
        if (hatParent.SpriteSyncNode != null)
        {
            SpriteAnimNodeSync nodeSync = hatLayer.gameObject.AddComponent<SpriteAnimNodeSync>();
            nodeSync.Parent = baseLayer.currentBodySprite.BodySprite.GetComponent<SpriteAnimNodes>();
            nodeSync.ParentRenderer = baseLayer.currentBodySprite.BodySprite;
            nodeSync.Renderer = baseLayer.currentBodySprite.BodySprite;
            nodeSync.NodeId = 1;
            // ここで cosmeticsLayer ではなく baseLayer を使用するのが正しい
            baseLayer.transform.parent.GetComponentInChildren<PlayerAnimations>()?.group?.NodeSyncs?.Add(nodeSync);
            hatLayer.spriteSyncNode = nodeSync;
        }
        hatLayer.vanillaNodeSyncs = cosmeticsLayer.hat.GetComponents<SpriteAnimNodeSync>().ToList();

        // バックレイヤーの作成と設定
        hatLayer.BackLayer = new GameObject("back").AddComponent<SpriteRenderer>();
        hatLayer.BackLayer.transform.parent = hatLayer.transform;
        hatLayer.BackLayer.transform.localPosition = new Vector3(0f, 0f, backOffsetZ);
        hatLayer.BackLayer.transform.localScale = Vector3.one;
        hatLayer.BackLayer.gameObject.layer = baseLayer.gameObject.layer;
        hatLayer.BackLayer.material = hatParent.BackLayer.material;
        hatLayer.BackLayer.sortingOrder = sortingOrderBack;
        // フロントレイヤーの作成と設定
        hatLayer.FrontLayer = new GameObject("front").AddComponent<SpriteRenderer>();
        hatLayer.FrontLayer.transform.parent = hatLayer.transform;
        hatLayer.FrontLayer.transform.localPosition = Vector3.zero;
        hatLayer.FrontLayer.transform.localScale = Vector3.one;
        hatLayer.FrontLayer.gameObject.layer = baseLayer.gameObject.layer;
        hatLayer.FrontLayer.material = hatParent.FrontLayer.material;
        hatLayer.FrontLayer.sortingOrder = sortingOrder;

        hatLayer.RefreshUpdateState();

        return hatLayer;
    }
}
