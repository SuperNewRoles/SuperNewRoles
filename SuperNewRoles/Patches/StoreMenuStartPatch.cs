using AmongUs.Data;
using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch]
internal static class StoreMenuStartPatch
{
    private static StoreMenu pendingMenu;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(StoreMenu), nameof(StoreMenu.Start))]
    private static bool BeforeStart(StoreMenu __instance)
    {
        pendingMenu = null;
        var data = ReferenceDataManager.InstanceExists ? ReferenceDataManager.Instance : null;
        if (data != null && data.StoreTabVersions != null && DataManager.Player?.Store != null &&
            HasTabIcons(__instance)) return true;

        // Start のうち参照データを必要としない部分は通常どおり一度だけ実行する。
        __instance.BundleTitles = new Il2CppSystem.Collections.Generic.List<TMPro.TextMeshPro>();
        __instance.gameObject.SetActive(false);
        if (__instance.OpenAllInEShopButton != null)
            __instance.OpenAllInEShopButton.gameObject.SetActive(false);

        pendingMenu = __instance;
        RefreshPendingIcons(data);
        return false;
    }

    private static bool HasTabIcons(StoreMenu menu)
    {
        var tabs = menu.Tabs;
        if (tabs == null) return false;
        foreach (var tab in tabs)
            if (tab == null || tab.NewItemIcon == null) return false;
        return true;
    }

    // Start 内の SetActive(false) から呼ばれる。保存対象のない間は Save を呼べない。
    [HarmonyPrefix]
    [HarmonyPatch(typeof(StoreMenu), nameof(StoreMenu.OnDisable))]
    private static bool BeforeDisable() => DataManager.Player != null;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(ReferenceDataManager), nameof(ReferenceDataManager.SetStoreVersions))]
    private static void AfterStoreVersions(ReferenceDataManager __instance)
        => RefreshPendingIcons(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(StoreMenu), nameof(StoreMenu.Open))]
    private static void BeforeOpen(StoreMenu __instance)
    {
        if (pendingMenu == __instance && ReferenceDataManager.InstanceExists)
            RefreshPendingIcons(ReferenceDataManager.Instance);
    }

    private static void RefreshPendingIcons(ReferenceDataManager data)
    {
        var menu = pendingMenu;
        if (menu == null)
        {
            pendingMenu = null;
            return;
        }
        if (data == null || data.StoreTabVersions == null || menu.Tabs == null) return;
        var store = DataManager.Player?.Store;
        if (store == null) return;

        // Start を再実行すると開いているショップまで閉じてしまう。
        pendingMenu = null;
        var versions = data.StoreTabVersions;
        var culture = Constants.CultureInfo?.Cast<Il2CppSystem.IFormatProvider>();
        foreach (var tab in menu.Tabs)
        {
            if (tab == null || tab.NewItemIcon == null) continue;
            if (!versions.TryGetValue(tab.storeTab, out var version) || string.IsNullOrEmpty(version)) continue;
            if (!Il2CppSystem.DateTime.TryParse(version, culture,
                Il2CppSystem.Globalization.DateTimeStyles.None, out var updated)) continue;
            if (updated.Ticks <= store.GetStoreTabViewDate(tab.storeTab).Ticks)
                tab.NewItemIcon.SetActive(false);
        }
    }
}
