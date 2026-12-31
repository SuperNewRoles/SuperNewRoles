using System;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using static SuperNewRoles.Roles.CustomRoleManager;

namespace SuperNewRoles.CustomOptions;
public class RoleOptionSettings
{
    private const float DefaultRate = 4.5f;
    private const float DefaultLastY = 4f;
    private const float ElementXPosition = -0.22f;
    private const float ElementZPosition = -5f;
    private const float ElementScale = 2f;
    private const float RoleDetailButtonYPosition = 8.35f;
    public const int ShiftSelection = 4;

    private static GameObject CreateOptionElement(Transform parent, string optionName, ref float lastY, string prefabName)
    {
        var optionPrefab = AssetManager.GetAsset<GameObject>(prefabName);
        var optionInstance = UnityEngine.Object.Instantiate(optionPrefab, parent);
        optionInstance.transform.localPosition = new Vector3(ElementXPosition, lastY, ElementZPosition);
        lastY -= DefaultRate;
        optionInstance.transform.localScale = Vector3.one * ElementScale;
        optionInstance.transform.Find("Text").GetComponent<TextMeshPro>().text = optionName;
        return optionInstance;
    }

    private static void ConfigurePassiveButton(PassiveButton button, Action onClick, SpriteRenderer spriteRenderer = null)
    {
        var panel = RoleOptionMenu.RoleOptionMenuObjectData.SettingsOptionsParent;
        UIHelper.ConfigurePassiveButton(button, (UnityAction)(() =>
        {
            // 役職切り替え後に旧パネルの入力が残っていても反映しない。
            if (panel != null && panel == RoleOptionMenu.RoleOptionMenuObjectData?.SettingsOptionsParent &&
                button != null && button.isActiveAndEnabled)
                onClick();
        }), spriteRenderer);
    }

    private static void CreateCheckBox(Transform parent, CustomOption option, ref float lastY)
    {
        GameObject optionInstance = CreateOptionElement(parent, ModTranslation.GetString(option.Name), ref lastY, "Option_Check");
        var passiveButton = optionInstance.AddComponent<PassiveButton>();
        var checkMark = optionInstance.transform.Find("CheckMark");

        SetupCheckBoxButton(passiveButton, checkMark, option);
        passiveButton.Colliders = new[] { optionInstance.GetComponent<BoxCollider2D>() };

        RoleOptionMenu.RoleOptionMenuObjectData.CurrentOptionDisplays.Add((option, optionInstance, null, checkMark.gameObject));
    }

    private static void UpdateOptionsActive(RoleOptionMenuObjectData data)
    {
        // 同名の設定を区別し、子の表示判定中に別の行を有効化・無効化しない。
        foreach (var (option, row, _, _) in data.CurrentOptionDisplays)
        {
            if (row == null) continue;
            bool visible = option.ShouldDisplay();
            if (row.activeSelf != visible)
                row.SetActive(visible);
        }
    }

    private static void SetupCheckBoxButton(PassiveButton passiveButton, Transform checkMark, CustomOption option)
    {
        checkMark.gameObject.SetActive((bool)option.Value);
        var spriteRenderer = passiveButton.GetComponent<SpriteRenderer>();

        ConfigurePassiveButton(passiveButton, () =>
        {
            if (checkMark == null) return;
            byte selection = (bool)option.Value ? (byte)0 : (byte)1;
            UpdateOptionSelection(option, selection, null, checkMark);
        }, spriteRenderer);
    }

    private static void CreateSelect(Transform parent, CustomOption option, ref float lastY)
    {
        GameObject optionInstance = CreateOptionElement(parent, ModTranslation.GetString(option.Name), ref lastY, "Option_Select");
        var selectedText = optionInstance.transform.Find("SelectedText").GetComponent<TextMeshPro>();
        selectedText.text = UIHelper.FormatOptionValue(option.Value, option);

        SetupSelectButtons(optionInstance, selectedText, option);

        RoleOptionMenu.RoleOptionMenuObjectData.CurrentOptionDisplays.Add((option, optionInstance, selectedText, null));
    }

    private static void CreateAssignmentSettings(Transform parent, RoleOptionManager.RoleOption roleOption, ref float lastY)
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        var count = CreateOptionElement(parent, ModTranslation.GetString("NumberOfCrews"), ref lastY, "Option_Select");
        var chance = CreateOptionElement(parent, ModTranslation.GetString("AssignPer"), ref lastY, "Option_Select");
        data.CurrentRoleNumbersOfCrewsText = count.transform.Find("SelectedText").GetComponent<TextMeshPro>();
        data.CurrentRolePercentageText = chance.transform.Find("SelectedText").GetComponent<TextMeshPro>();
        RoleOptionMenu.UpdateNumOfCrewsSelect(roleOption);

        SetupAdjustmentButtons(count, increase =>
        {
            int limit = Math.Max(15, (int)PlayerControl.AllPlayerControls.Count);
            int previous = roleOption.NumberOfCrews;
            int next = increase ? previous + 1 : previous - 1;
            if (next < 0 || next > limit)
                next = increase ? 0 : limit;
            roleOption.NumberOfCrews = (byte)next;
            if (increase && previous == 0 && next > 0 && roleOption.Percentage == 0)
                roleOption.Percentage = 100;
            ApplyAssignmentChange(roleOption);
        });

        SetupAdjustmentButtons(chance, increase =>
        {
            int next = roleOption.Percentage + (increase ? 10 : -10);
            roleOption.Percentage = next < 0 ? 100 : next > 100 ? 0 : next;
            ApplyAssignmentChange(roleOption);
        });
    }

    private static void ApplyAssignmentChange(RoleOptionManager.RoleOption roleOption)
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (data == null || data.CurrentRoleId != roleOption.RoleId) return;

        RoleOptionMenu.UpdateNumOfCrewsSelect(roleOption);
        if (data.RoleDetailButtonDictionary.TryGetValue(roleOption.RoleId, out var button) && button != null)
        {
            var renderer = button.GetComponent<SpriteRenderer>();
            if (renderer != null)
                RoleOptionMenu.UpdateRoleDetailButtonColor(renderer, roleOption);
        }
        SnrSettingChangeNotifier.NotifyRoleOptionChanged(roleOption);
        if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
            RoleOptionManager.RpcSyncRoleOptionDelay(roleOption.RoleId, roleOption.NumberOfCrews, roleOption.Percentage);
    }

    private static void SetupAdjustmentButtons(GameObject row, Action<bool> adjust)
    {
        void Bind(string name, bool increase)
        {
            var obj = row.transform.Find(name).gameObject;
            var button = obj.AddComponent<PassiveButton>();
            ConfigurePassiveButton(button, () => adjust(increase), obj.GetComponent<SpriteRenderer>());
        }

        Bind("Button_Minus", false);
        Bind("Button_Plus", true);
    }

    private static void SetupSelectButtons(GameObject row, TextMeshPro selectedText, CustomOption option)
    {
        SetupAdjustmentButtons(row, increase =>
        {
            if (selectedText == null) return;
            bool jump = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            int step = shift ? ShiftSelection : 1;
            int length = option.Selections.Length;
            int next = option.Selection + (increase ? step : -step);
            if (jump)
                next = increase ? length - 1 : 0;
            else if (next >= length)
                next = 0;
            else if (next < 0)
                next = length >= step ? length - step : option.DefaultSelection;
            UpdateOptionSelection(option, (byte)next, selectedText);
        });
    }

    private static void UpdateOptionSelection(CustomOption option, byte newSelection, TextMeshPro selectedText, Transform checkMark = null)
    {
        Logger.Info($"Role setting change: {option.Name}");
        option.UpdateSelection(newSelection);
        if (checkMark != null)
            checkMark.gameObject.SetActive((bool)option.Value);
        else if (selectedText != null)
            selectedText.text = UIHelper.FormatOptionValue(option.Value, option);

        // 表示状態を更新
        UpdateDisplayAfterOptionChange(option);
        SnrSettingChangeNotifier.NotifyOptionChanged(option);

        // ホストの場合、他のプレイヤーに同期
        if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
        {
            CustomOptionManager.RpcSyncOption(option.Id, option.Selection);
        }
    }

    private static void UpdateDisplayAfterOptionChange(CustomOption changedOption)
    {
        if (changedOption.ChildrenOption.Count == 0) return;
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (data?.SettingsOptionsParent == null) return;
        UpdateOptionsActive(data);
        RecalculateOptionsPosition(data.SettingsOptionsParent, data.SettingsScroller);
    }

    public static void SetupScroll(Transform parent)
    {
        RoleOptionMenu.RoleOptionMenuObjectData.SettingsScroller = parent.transform.Find("SettingsScroller").GetComponent<Scroller>();
        RoleOptionMenu.RoleOptionMenuObjectData.SettingsInner = parent.transform.Find("SettingsScroller/InnerContent");
        SetupRoleDetailButton();
    }

    public static void ClickedRole(RoleOptionManager.RoleOption roleOption)
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (data?.SettingsInner == null || data.SettingsScroller == null || roleOption == null) return;
        if (data.CurrentRoleId == roleOption.RoleId && data.SettingsOptionsParent != null)
        {
            UpdateSettingsDisplay(roleOption);
            ResetScrollPosition();
            return;
        }
        DestroyCurrentSettingsParent();
        data.CurrentRoleId = roleOption.RoleId;
        if (data.RoleDetailButton != null)
            data.RoleDetailButton.SetActive(roleOption.RoleId != RoleId.None);

        try
        {
            CreateRoleOptions(roleOption);
            ResetScrollPosition();
        }
        catch
        {
            // 部分的に生成したパネルを次の選択で再利用しない。
            HideRoleSettings();
            throw;
        }
    }

    private static void SetupRoleDetailButton()
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        data.RoleDetailButton = InitializeRoleDetailButton(data.SettingsInner, (UnityAction)(() =>
        {
            if (data == RoleOptionMenu.RoleOptionMenuObjectData && data.CurrentRoleId != RoleId.None &&
                data.SettingsOptionsParent != null && data.SettingsOptionsParent.gameObject.activeInHierarchy)
                HelpMenuObjectManager.ShowRoleDetail(data.CurrentRoleId);
        }));
    }

    internal static GameObject InitializeRoleDetailButton(Transform settingsInner, UnityAction onClick)
    {
        if (settingsInner == null) return null;
        var roleDetailButtonObject = settingsInner.Find("RoleDetailButton")?.gameObject;
        if (roleDetailButtonObject == null)
        {
            Logger.Warning("SettingsScroller/InnerContent/RoleDetailButton が見つかりませんでした。");
            return null;
        }

        // 右側の設定欄上部に固定している他の設定要素と、位置・奥行き・縮尺を揃える。
        // 特に奥行きをScrollerのHitboxとずらすことで、実際のマウス入力を確実に拾えるようにする。
        roleDetailButtonObject.transform.localPosition = new Vector3(
            ElementXPosition,
            RoleDetailButtonYPosition,
            ElementZPosition);
        roleDetailButtonObject.transform.localScale = Vector3.one * ElementScale;

        // 有効なPassiveButton上でUnityEventを差し替えると、IL2CPP側に古いイベント参照が
        // 残ってネイティブクラッシュするため、設定が完了するまで無効化しておく。
        roleDetailButtonObject.SetActive(false);

        var buttonText = roleDetailButtonObject.transform.Find("Text")?.GetComponent<TextMeshPro>();
        if (buttonText != null)
            buttonText.text = ModTranslation.GetString("RoleDetailButton");

        var passiveButton = roleDetailButtonObject.GetComponent<PassiveButton>();
        if (passiveButton == null)
            passiveButton = roleDetailButtonObject.AddComponent<PassiveButton>();
        var collider = roleDetailButtonObject.GetComponent<Collider2D>();
        if (collider != null)
            collider.enabled = true;
        passiveButton.Colliders = collider != null ? new[] { collider } : Array.Empty<Collider2D>();
        var selectedObject = roleDetailButtonObject.transform.Find("Selected")?.gameObject;
        if (selectedObject != null)
            selectedObject.SetActive(false);
        UIHelper.ConfigurePassiveButton(passiveButton, onClick, selectedObject: selectedObject);

        return roleDetailButtonObject;
    }

    // スクロール位置をリセットするメソッド
    private static void ResetScrollPosition()
    {
        var settingsInner = RoleOptionMenu.RoleOptionMenuObjectData.SettingsInner;
        var settingsScroller = RoleOptionMenu.RoleOptionMenuObjectData.SettingsScroller;

        if (settingsInner != null && settingsScroller != null)
        {
            // スクロール位置を一番上にリセット
            settingsInner.localPosition = new Vector3(settingsInner.localPosition.x, 0f, settingsInner.localPosition.z);
            settingsScroller.UpdateScrollBars();
        }
    }

    /// <summary>
    /// 表示されているオプションの位置を再計算します
    /// </summary>
    /// <param name="parentTransform">オプションの親Transform</param>
    /// <param name="scroller">スクロールコンポーネント</param>
    private static void RecalculateOptionsPosition(Transform parentTransform, Scroller scroller)
    {
        float lastY = DefaultLastY;
        int activeCount = 0;

        for (int i = 0; i < parentTransform.childCount; i++)
        {
            Transform child = parentTransform.GetChild(i);
            if (!child.gameObject.activeSelf)
                continue;

            // オプションの位置を更新
            child.localPosition = new Vector3(ElementXPosition, lastY, ElementZPosition);
            lastY -= DefaultRate;
            activeCount++;
        }

        // スクロールバーの範囲を設定
        if (scroller != null)
        {
            scroller.ContentYBounds.max = activeCount <= 4 ? 0.1f : (activeCount - 4) * DefaultRate + 2f;
            scroller.UpdateScrollBars();
        }
    }

    private static void CreateRoleOptions(RoleOptionManager.RoleOption roleOption)
    {
        float lastY = DefaultLastY;
        // SettingsScroller/RoleIconに役職アイコンを設定
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        var roleIcon = data.SettingsScroller.transform.Find("RoleIcon")?.GetComponent<SpriteRenderer>();
        if (roleIcon != null)
            roleIcon.sprite = CustomRoleManager.TryGetRoleById(roleOption.RoleId, out var role) ? role.RoleIcon : null;

        var parent = new GameObject("Parent");
        data.SettingsOptionsParent = parent.transform;
        // PassiveButton の登録と表示判定を完了してから入力を有効にする。
        parent.SetActive(false);
        parent.transform.SetParent(data.SettingsInner);
        parent.transform.localScale = Vector3.one;
        parent.transform.localPosition = Vector3.zero;
        parent.layer = 5;
        CreateAssignmentSettings(parent.transform, roleOption, ref lastY);
        Logger.Info($"roleOption: {roleOption.RoleId}");
        foreach (var option in roleOption.Options)
        {
            if (option.IsBooleanOption)
                CreateCheckBox(parent.transform, option, ref lastY);
            else
                CreateSelect(parent.transform, option, ref lastY);
        }

        UpdateOptionsActive(data);
        parent.SetActive(true);
        RecalculateOptionsPosition(parent.transform, data.SettingsScroller);
    }

    /// <summary>
    /// 設定画面の表示を更新する
    /// </summary>
    /// <param name="roleOption">更新対象のロールオプション</param>
    public static void UpdateSettingsDisplay(RoleOptionManager.RoleOption roleOption)
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (roleOption == null || data?.SettingsOptionsParent == null || data.CurrentRoleId != roleOption.RoleId)
            return;

        RoleOptionMenu.UpdateNumOfCrewsSelect(roleOption);
        foreach (var (option, row, text, checkMark) in data.CurrentOptionDisplays)
        {
            if (row == null) continue;
            if (checkMark != null)
            {
                bool value = (bool)option.Value;
                if (checkMark.activeSelf != value)
                    checkMark.SetActive(value);
            }
            else if (text != null)
                text.text = UIHelper.FormatOptionValue(option.Value, option);
        }

        UpdateOptionsActive(data);
        RecalculateOptionsPosition(data.SettingsOptionsParent, data.SettingsScroller);
    }

    public static void HideRoleSettings()
    {
        DestroyCurrentSettingsParent();
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (data == null) return;
        if (data.RoleDetailButton != null)
            data.RoleDetailButton.SetActive(false);
        if (data.SettingsScroller == null) return;
        var roleIcon = data.SettingsScroller.transform.Find("RoleIcon")?.GetComponent<SpriteRenderer>();
        if (roleIcon != null)
            roleIcon.sprite = null;
    }

    private static void DestroyCurrentSettingsParent()
    {
        var data = RoleOptionMenu.RoleOptionMenuObjectData;
        if (data == null) return;

        var parent = data.SettingsOptionsParent;
        data.SettingsOptionsParent = null;
        data.CurrentOptionDisplays.Clear();
        data.CurrentRoleNumbersOfCrewsText = null;
        data.CurrentRolePercentageText = null;
        data.CurrentRoleId = RoleId.None;

        if (parent == null) return;
        // クリック処理中にボタンを即時破棄せず、入力対象から外してフレーム末に破棄する。
        parent.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(parent.gameObject);
    }
}
