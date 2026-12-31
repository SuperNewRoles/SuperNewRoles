using Epic.OnlineServices.Inventory;
using HarmonyLib;
using UnityEngine;
using Result = Epic.OnlineServices.Result;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(InventoryManager))]
internal static class InventoryStarPatch
{
    // StoreMenu.Instance は画面がないと空の GameObject に StoreMenu を追加してしまう。
    // 本物のショップがあれば本体に任せる。後から開いた場合は StoreMenu.Open が残高を再表示する。
    private static bool HasStoreMenu() =>
        StoreMenu.InstanceExists || Object.FindObjectOfType<StoreMenu>() != null;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(InventoryManager.CheckStars))]
    private static bool BeforeCheckStars(InventoryManager __instance, InventoryItem __0)
    {
        if (HasStoreMenu()) return true;

        if (ReadStarBalance(__instance, __0) is int balance)
            __instance.UnusedStars = balance;
        return false;
    }

    private static int? ReadStarBalance(InventoryManager inventory, InventoryItem root)
    {
        if (root is null || !inventory.TryFollowPath(root, "stars/normal", out var stars) || stars is null)
            return null;

        var options = new InventoryItemGetValueAsInt64Options();
        var result = stars.GetValueAsInt64(ref options, out var amount);
        return ParseStarBalance(result, amount);
    }

    // 取得失敗を残高ゼロと区別し、Int64 からの変換で負数に折り返さないようにする。
    internal static int? ParseStarBalance(Result result, long amount) =>
        result == Result.Success && amount is >= 0 and <= int.MaxValue ? (int)amount : null;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(InventoryManager.UpdateStarCount))]
    private static bool BeforeUpdateStarCount(InventoryManager __instance, int __0)
    {
        if (HasStoreMenu()) return true;
        __instance.UnusedStars += __0;
        return false;
    }
}
