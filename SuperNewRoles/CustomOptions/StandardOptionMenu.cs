using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using SuperNewRoles.Modules;
using UnityEngine;
using UnityEngine.Events;
using SuperNewRoles.CustomOptions.Data;
using TMPro;
using InnerNet;
using SuperNewRoles.Roles;

namespace SuperNewRoles.CustomOptions;

public static class StandardOptionMenu
{
    private static readonly HashSet<int> SelectedPresetExportIds = new();
    private static bool warnedMissingPresetExportSelectButton;
    private static PresetExportButtonState presetExportButtonState;
    private static int presetExportButtonStateVersion;
    private static int presetSelectionVersion;
    private static bool presetRefreshPending;
    private static GameObject discardButton;
    private static int discardSource;
    private static string discardOriginalLabel;

    private static void CancelDiscard()
    {
        if (discardButton != null)
            UIHelper.SetText(discardButton, discardOriginalLabel);
        discardButton = null;
        discardOriginalLabel = null;
    }

    private enum PresetExportButtonState
    {
        Normal,
        Exporting,
        Completed
    }

    private static class Constants
    {
        public const float ButtonSpacing = 0.6125f;
        public const float ButtonScale = 0.48f;
        public const float InitialYPosition = 1.4f;
        public const float InitialXPosition = -3.614f;
        public const float PresetButtonInitialY = 1f;
        public const float PresetButtonYSpacing = -0.55f;
        public const int PresetVisibleRows = 4;
        public const float PresetDisplayUpperLimit = 1.8f;
        public const float PresetDisplayLowerLimit = -2.3f;
        public const float PresetExportCompletedDisplaySeconds = 3f;
    }

    public static void ShowStandardOptionMenu()
    {
        if (StandardOptionMenuObjectData.Instance?.StandardOptionMenu == null)
            Initialize();
        StandardOptionMenuObjectData.Instance.StandardOptionMenu.SetActive(true);
        if (presetRefreshPending)
            RefreshPresetMenuAfterImport();
    }

    public static void Initialize()
    {
        var menu = UIHelper.InstantiateUIElement("StandardOptionMenu",
            RoleOptionMenu.GetGameSettingMenu().transform,
            new Vector3(0, 0, -2f),
            Vector3.one);
        new StandardOptionMenuObjectData(menu);

        GenerateCategoryButtons();
    }

    private static void GenerateCategoryButtons()
    {
        int index = 0;
        foreach (var category in CustomOptionManager.OptionCategories)
        {
            if (category.IsModifier)
                continue;
            GenerateRoleDetailButton(category, index++);
        }
    }

    public static GameObject GenerateRoleDetailButton(CustomOptionCategory category, int index)
    {
        if (StandardOptionMenuObjectData.Instance == null)
            return null;

        var buttonPosition = new Vector3(
            Constants.InitialXPosition,
            Constants.InitialYPosition - (index * Constants.ButtonSpacing),
            UIHelper.Constants.DefaultZPosition);

        var obj = UIHelper.InstantiateUIElement(
            RoleOptionMenu.ROLE_DETAIL_BUTTON_ASSET_NAME,
            StandardOptionMenuObjectData.Instance.LeftAreaInner.transform,
            buttonPosition,
            Vector3.one * Constants.ButtonScale);

        UIHelper.SetText(obj, ModTranslation.GetString(category.Name));
        ConfigureButton(obj, category);

        return obj;
    }

    private static void ConfigureButton(GameObject buttonObj, CustomOptionCategory category)
    {
        var passiveButton = buttonObj.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[1] { buttonObj.GetComponent<BoxCollider2D>() };
        GameObject selectedObject = buttonObj.transform.Find("Selected")?.gameObject;

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            HandleButtonClick(category, selectedObject);
        }));

        ConfigureButtonHoverEffects(passiveButton, selectedObject, category);
    }

    private static void HandleButtonClick(CustomOptionCategory category, GameObject selectedObject)
    {
        Logger.Info($"{category.Name}");
        var menuData = StandardOptionMenuObjectData.Instance;

        // 現在のメニューを非表示に
        if (menuData.CurrentOptionMenu != null)
            menuData.CurrentOptionMenu.SetActive(false);
        menuData.CurrentOptionMenu = null;

        // プリセットボタンのコンテナを非表示に
        if (menuData.PresetButtonsContainer != null)
            menuData.PresetButtonsContainer.SetActive(false);

        // 現在の選択ボタンを更新
        if (menuData.CurrentSelectedButton != null)
            menuData.CurrentSelectedButton.SetActive(false);

        // ModeMenuを非表示に
        if (menuData.ModeMenu != null)
            menuData.ModeMenu.SetActive(false);
        menuData.CurrentSelectedButton = selectedObject;
        menuData.CurrentCategory = category;
        selectedObject?.SetActive(true);

        // 適切なメニューを表示
        if (category == Categories.Categories.PresetSettings)
        {
            ShowPresetOptionMenu();
        }
        else if (category == Categories.Categories.ModeSettings)
        {
            ShowModeOptionMenu();
        }
        else
        {
            ShowDefaultOptionMenu(category, menuData.RightAreaInner.transform);
        }
    }
    private static void ShowModeOptionMenu()
    {
        if (StandardOptionMenuObjectData.Instance.ModeMenu == null)
        {
            // ModeMenu from asset
            var modeMenu = UIHelper.InstantiateUIElement("ModeMenu",
                StandardOptionMenuObjectData.Instance.RightArea.transform,
            new Vector3(0, 0, -7f),
                Vector3.one);
            StandardOptionMenuObjectData.Instance.ModeMenu = modeMenu;
        }
        else
            StandardOptionMenuObjectData.Instance.ModeMenu.SetActive(true);
        var modeOptionText = StandardOptionMenuObjectData.Instance.ModeMenu.transform.Find("ModeOption/Text").GetComponent<TextMeshPro>();
        modeOptionText.text = $"{ModTranslation.GetString("ModeOption")}";
        ConfigureModeOption(StandardOptionMenuObjectData.Instance.ModeMenu);
        ShowDefaultOptionMenu(Categories.Categories.ModeSettings, StandardOptionMenuObjectData.Instance.RightAreaInner.transform);
    }
    private static void ConfigureModeOption(GameObject modeMenu)
    {
        var modeOption = modeMenu.transform.Find("ModeOption").gameObject;
        ConfigureSelectOptionButtons(modeOption, modeOption.transform.Find("SelectedText").GetComponent<TextMeshPro>(), CustomOptionManager.GetCustomOptionByFieldName(nameof(Categories.Categories.ModeOption)));
    }
    private static void ConfigureButtonHoverEffects(PassiveButton button, GameObject selectedObject, CustomOptionCategory category)
    {
        button.OnMouseOut = new UnityEvent();
        button.OnMouseOut.AddListener((UnityAction)(() =>
        {
            if (StandardOptionMenuObjectData.Instance.CurrentCategory != category)
                selectedObject?.SetActive(false);
        }));

        button.OnMouseOver = new UnityEvent();
        button.OnMouseOver.AddListener((UnityAction)(() =>
        {
            if (StandardOptionMenuObjectData.Instance.CurrentCategory != category)
                selectedObject?.SetActive(true);
        }));
    }

    public static void ShowPresetOptionMenu()
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        // プリセットボタンを生成
        var rightAreaInner = StandardOptionMenuObjectData.Instance.RightAreaInner;
        GeneratePresetButtons(rightAreaInner);
        presetRefreshPending = false;
        if (menuData.StandardOptionMenus.TryGetValue(Categories.Categories.PresetSettings.Name, out var menu))
        {
            menuData.CurrentOptionMenu = menu;
            menu.SetActive(true);
            return;
        }

        var presetMenu = CreatePresetMenu();
        ConfigurePresetWriteBox(presetMenu);

        ConfigurePresetTitle(presetMenu);
        ConfigureNowPresetText(presetMenu);

        menuData.StandardOptionMenus[Categories.Categories.PresetSettings.Name] = presetMenu;
        menuData.CurrentOptionMenu = presetMenu;
    }
    private static void ConfigureNowPresetText(GameObject presetMenu)
    {
        if (presetMenu == null)
            return;

        var nowPresetText = presetMenu.transform.Find("NowPreset")?.gameObject;
        if (nowPresetText == null)
            return;
        nowPresetText.transform.Find("StaticText").GetComponent<TextMeshPro>().text = ModTranslation.GetString("PresetSettings.NowPreset");
        UpdateNowPresetText(presetMenu);
    }
    private static void UpdateNowPresetText(GameObject presetMenu)
    {
        if (presetMenu == null)
            return;

        var nowPresetText = presetMenu.transform.Find("NowPreset")?.gameObject;
        if (nowPresetText == null)
            return;
        nowPresetText.transform.Find("NowPresetText").GetComponent<TextMeshPro>().text = CustomOptionSaver.GetPresetName(CustomOptionSaver.CurrentPreset);
    }
    private static void ConfigurePresetTitle(GameObject presetMenu)
    {
        if (presetMenu == null)
            return;

        var presetTitle = presetMenu.transform.Find("PresetTitle")?.gameObject;
        if (presetTitle == null)
            return;
        UIHelper.SetText(presetTitle, ModTranslation.GetString("PresetSettings"));
    }
    private static GameObject CreatePresetMenu()
    {
        var menu = UIHelper.InstantiateUIElement(
            "PresetMenu",
            StandardOptionMenuObjectData.Instance.RightArea.transform,
            new(0, 0, -5f),
            Vector3.one);

        // PresetTitleのテキストを翻訳
        var presetTitle = menu.transform.Find("PresetTitle/Text").gameObject;
        UIHelper.SetText(presetTitle, ModTranslation.GetString("PresetMenuTitle"));

        var submitPreset = menu.transform.Find("SubmitPreset").gameObject;
        var addPresetButton = submitPreset.transform.Find("AddPresetButton").gameObject;

        // テキストの設定
        UIHelper.SetText(addPresetButton, ModTranslation.GetString("AddPreset"));

        // PassiveButtonの設定
        var passiveButton = addPresetButton.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[1] { addPresetButton.GetComponent<BoxCollider2D>() };
        var spriteRenderer = addPresetButton.GetComponent<SpriteRenderer>();

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            HandleAddPreset();
        }), spriteRenderer);

        ConfigurePresetImportExportButtons(submitPreset.transform);

        return menu;
    }

    private static void ConfigurePresetImportExportButtons(Transform submitPreset)
    {
        ConfigurePresetActionButton(
            submitPreset,
            "ImportPresetButton",
            "PresetImportButton",
            (UnityAction)HandleImportPreset);
        ConfigurePresetActionButton(
            submitPreset,
            "ExportPresetsButton",
            "PresetExportAllButton",
            (UnityAction)HandleExportPresets);
        UpdateExportPresetsButtonText();
    }

    private static void ConfigurePresetActionButton(Transform parent, string buttonName, string translationKey, UnityAction onClick)
    {
        var buttonTransform = parent.Find(buttonName);
        if (buttonTransform == null)
        {
            Logger.Warning($"Preset menu prefab is missing {buttonName}. Import/export button setup skipped.");
            return;
        }

        var buttonObj = buttonTransform.gameObject;
        UIHelper.SetText(buttonObj, ModTranslation.GetString(translationKey));

        var collider = buttonObj.GetComponent<BoxCollider2D>();
        if (collider == null)
        {
            Logger.Warning($"Preset menu button {buttonName} is missing BoxCollider2D.");
            return;
        }

        var passiveButton = buttonObj.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { collider };
        var spriteRenderer = buttonObj.GetComponent<SpriteRenderer>()
            ?? buttonObj.transform.Find("Background")?.GetComponent<SpriteRenderer>();
        UIHelper.ConfigurePassiveButton(passiveButton, onClick, spriteRenderer);
    }

    private static void HandleImportPreset()
    {
        PresetFilePickerWorkflow.Import(
            PresetFilePickerFactory.Create(),
            CustomOptionSaver.ImportPresetsArchive,
            importResult =>
            {
                Logger.Info($"Imported {importResult.ImportedCount} preset(s).");
                RefreshPresetMenuAfterImport();
            },
            ShowPresetFileError,
            ex =>
            {
                Logger.Error($"Preset import failed: {ex}");
                ShowPresetFileError(ex.Message);
            });
    }

    private static void ShowPresetFileError(string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        Logger.Warning(message);
        HudManager.Instance?.ShowPopUp(message);
    }

    private static void HandleExportPresets()
    {
        if (presetExportButtonState == PresetExportButtonState.Exporting)
            return;

        var selectedPresetIds = GetSelectedPresetExportIds();
        int selectionVersion = presetSelectionVersion;
        PresetFilePickerWorkflow.Export(
            PresetFilePickerFactory.Create(),
            BuildPresetExportFileName(selectedPresetIds),
            selectedPresetIds.Count == 0
                ? CustomOptionSaver.ExportAllPresetsArchive
                : () => CustomOptionSaver.ExportSelectedPresetsArchive(selectedPresetIds),
            () => SetPresetExportButtonState(PresetExportButtonState.Exporting),
            () =>
            {
                Logger.Info("Preset export completed.");
                if (selectionVersion == presetSelectionVersion)
                    ClearPresetExportSelections();
                SetPresetExportButtonState(PresetExportButtonState.Completed);
                SchedulePresetExportButtonReset(presetExportButtonStateVersion);
            },
            errorMessage =>
            {
                ShowPresetFileError(errorMessage);
                SetPresetExportButtonState(PresetExportButtonState.Normal);
            },
            ex =>
            {
                Logger.Error($"Preset export failed: {ex}");
                HudManager.Instance?.ShowPopUp(ex.Message);
                SetPresetExportButtonState(PresetExportButtonState.Normal);
            });
    }

    private static void RefreshPresetMenuAfterImport()
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        if (menuData?.RightAreaInner == null || menuData.CurrentCategory != Categories.Categories.PresetSettings ||
            menuData.CurrentOptionMenu == null || !menuData.CurrentOptionMenu.activeInHierarchy)
        {
            presetRefreshPending = true;
            return;
        }

        GeneratePresetButtons(menuData.RightAreaInner);
        presetRefreshPending = false;
        UpdateNowPresetText(menuData.CurrentOptionMenu);
    }

    private static List<int> GetSelectedPresetExportIds()
    {
        PruneMissingPresetExportSelections();
        return SelectedPresetExportIds
            .Where(CustomOptionSaver.PresetNames.ContainsKey)
            .OrderBy(presetId => presetId)
            .ToList();
    }

    private static string BuildPresetExportFileName(IReadOnlyCollection<int> selectedPresetIds)
    {
        if (selectedPresetIds.Count == 0)
            return "SuperNewRoles_Presets.snrpresets";
        if (selectedPresetIds.Count == 1)
            return BuildPresetExportFileName(CustomOptionSaver.GetPresetName(selectedPresetIds.First()));
        return "SuperNewRoles_SelectedPresets.snrpresets";
    }

    private static string BuildPresetExportFileName(string presetName)
    {
        string safeName = string.IsNullOrWhiteSpace(presetName) ? "Preset" : presetName.Trim();
        foreach (char invalidChar in Path.GetInvalidFileNameChars())
            safeName = safeName.Replace(invalidChar, '_');
        return $"{safeName}.snrpresets";
    }

    private static void HandleAddPreset()
    {
        var writeBox = StandardOptionMenuObjectData.Instance.CurrentOptionMenu.transform.Find("SubmitPreset/WriteBox");
        var writeBoxTextBoxTMP = writeBox.GetComponent<TextBoxTMP>();
        var writeBoxTMP = writeBox.transform.Find("Text").GetComponent<TextMeshPro>();
        string text = writeBoxTextBoxTMP.text;
        Logger.Info(text);
        if (string.IsNullOrEmpty(text))
            return;

        // 既存IDの最大値+1 を新しいプリセットIDとする（常に「一番下」に追加）
        int maxPreset = CustomOptionSaver.PresetNames.Any() ? CustomOptionSaver.PresetNames.Keys.Max() : -1;
        long candidate = (long)maxPreset + 1;
        int newPreset = (int)candidate;

        if (!CustomOptionSaver.TryCreatePreset(newPreset, text, out string error))
        {
            RefreshPresetMenuAfterImport();
            ShowPresetFileError(error);
            return;
        }
        writeBoxTextBoxTMP.Clear();
        writeBoxTMP.text = ModTranslation.GetString("PresetPleaseInput");
        GeneratePresetButtons(StandardOptionMenuObjectData.Instance.RightAreaInner);
        UpdateNowPresetText(StandardOptionMenuObjectData.Instance.CurrentOptionMenu);
    }
    private static void GeneratePresetButtons(GameObject container)
    {
        CancelDiscard();
        var menuData = StandardOptionMenuObjectData.Instance;
        PruneMissingPresetExportSelections();

        // 既存のコンテナを削除
        if (menuData.PresetButtonsContainer != null)
        {
            GameObject.Destroy(menuData.PresetButtonsContainer);
        }

        // 新しいコンテナを作成
        var buttonsContainer = new GameObject("PresetButtonsContainer");
        buttonsContainer.transform.SetParent(container.transform);
        buttonsContainer.transform.localScale = Vector3.one;
        buttonsContainer.transform.localPosition = new(0, 0, 4.7f);
        menuData.PresetButtonsContainer = buttonsContainer;
        buttonsContainer.SetActive(true);

        float xPos = 1.25f;
        float yPos = Constants.PresetButtonInitialY;
        float ySpacing = Constants.PresetButtonYSpacing;

        int index = 0;
        bool recovery = CustomOptionSaver.NeedsDirectoryRecovery;
        var visiblePresets = recovery ? new Dictionary<int, string>() : new Dictionary<int, string>(CustomOptionSaver.PresetNames);
        if (recovery)
        {
            try
            {
                foreach (int id in CustomOptionSaver.RecoveryCandidates())
                    visiblePresets.Add(id, ModTranslation.GetString("PresetRecoverFrom", id + 1));
                if (visiblePresets.Count == 0)
                    ShowPresetFileError(ModTranslation.GetString("PresetRecoveryUnavailable"));
            }
            catch (System.Exception ex)
            {
                ShowPresetFileError(ex.Message);
            }
        }
        int current = CustomOptionSaver.CurrentPreset;
        if (!recovery && CustomOptionSaver.CurrentPresetFileExists())
            visiblePresets.TryAdd(current, CustomOptionSaver.GetPresetName(current));
        foreach (var preset in visiblePresets)
        {
            var buttonPosition = new Vector3(
                xPos,
                yPos + (index * ySpacing),
                -0.21f
            );

            // プリセットボタンの生成
            var presetButton = UIHelper.InstantiateUIElement(
                "PresetButton",
                buttonsContainer.transform,
                buttonPosition,
                Vector3.one * 0.4f
            );
            presetButton.name = $"PresetButton_{preset.Key}";

            UIHelper.SetText(presetButton, preset.Value);
            ConfigurePresetButton(presetButton, preset.Key, preset.Value, recovery);

            // ゴミ箱ボタンの生成
            var trashButton = presetButton.transform.Find("TrashButton").gameObject;
            bool named = !recovery && CustomOptionSaver.PresetNames.ContainsKey(preset.Key);
            if (named && CustomOptionSaver.PresetNames.Count > 1)
                ConfigureTrashButton(trashButton, preset.Key, preset.Value);
            else
                trashButton.SetActive(false);

            var exportSelectButton = presetButton.transform.Find("ExportSelectButton")?.gameObject;
            if (named)
                ConfigurePresetExportSelectButton(exportSelectButton, preset.Key);
            else
                exportSelectButton?.SetActive(false);

            index++;
        }

        // Scrollerの更新
        if (menuData.RightAreaScroller != null)
        {
            float maxBound = index <= Constants.PresetVisibleRows ? 0f : ((index - Constants.PresetVisibleRows) * 0.7f);
            menuData.RightAreaScroller.ContentYBounds.max = maxBound;
            menuData.RightAreaScroller.UpdateScrollBars();
        }

        UpdatePresetButtonsVisibility(menuData);
        UpdateExportPresetsButtonText();
    }

    private static void UpdatePresetButtonsVisibility(StandardOptionMenuObjectData menuData)
    {
        if (menuData?.PresetButtonsContainer == null || menuData.RightAreaScroller == null)
            return;
        if (!menuData.PresetButtonsContainer.activeInHierarchy)
            return;

        var scrollerTransform = menuData.RightAreaScroller.transform;
        var buttonsTransform = menuData.PresetButtonsContainer.transform;

        for (int i = 0; i < buttonsTransform.childCount; i++)
        {
            var child = buttonsTransform.GetChild(i);
            Vector3 relativePos = scrollerTransform.InverseTransformPoint(child.position);
            bool shouldDisplay = relativePos.y < Constants.PresetDisplayUpperLimit && relativePos.y > Constants.PresetDisplayLowerLimit;
            if (child.gameObject.activeSelf != shouldDisplay)
                child.gameObject.SetActive(shouldDisplay);
        }
    }

    [HarmonyPatch(typeof(ModManager), nameof(ModManager.LateUpdate))]
    private static class StandardOptionMenuLateUpdatePatch
    {
        private static void Postfix()
        {
            var menuData = StandardOptionMenuObjectData.Instance;
            if (discardButton != null && (discardSource != CustomOptionSaver.CurrentPreset ||
                menuData?.PresetButtonsContainer == null || !menuData.PresetButtonsContainer.activeInHierarchy))
                CancelDiscard();
            if (menuData == null || menuData.CurrentCategory != Categories.Categories.PresetSettings)
                return;

            UpdatePresetButtonsVisibility(menuData);
        }
    }

    private static void ConfigurePresetButton(GameObject buttonObj, int presetId, string label, bool recovery)
    {
        var passiveButton = buttonObj.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { buttonObj.GetComponent<BoxCollider2D>() };
        var spriteRenderer = buttonObj.transform.Find("Background").GetComponent<SpriteRenderer>();

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            Logger.Info($"Preset {presetId} selected");
            bool confirm = discardButton == buttonObj && discardSource == CustomOptionSaver.CurrentPreset;
            CancelDiscard();
            if (recovery && !confirm)
            {
                discardButton = buttonObj;
                discardSource = CustomOptionSaver.CurrentPreset;
                discardOriginalLabel = label;
                UIHelper.SetText(buttonObj, ModTranslation.GetString("PresetConfirmRecovery", presetId + 1));
                ShowPresetFileError(ModTranslation.GetString("PresetRecoveryPrompt"));
                return;
            }
            bool conflict = false;
            string error;
            bool loaded = recovery
                ? CustomOptionSaver.TryRecoverDirectory(presetId, out error)
                : confirm
                ? CustomOptionSaver.ReloadPresetDiscardingEdits(presetId, out error)
                : CustomOptionSaver.TrySwitchPreset(presetId, out error, out conflict);
            if (conflict)
            {
                if (!CustomOptionSaver.PresetNames.ContainsKey(presetId) &&
                    (presetId != CustomOptionSaver.CurrentPreset || !CustomOptionSaver.CurrentPresetFileExists()))
                {
                    RefreshPresetMenuAfterImport();
                    ShowPresetFileError(error);
                    return;
                }
                discardButton = buttonObj;
                discardSource = CustomOptionSaver.CurrentPreset;
                discardOriginalLabel = CustomOptionSaver.GetPresetName(presetId);
                UIHelper.SetText(buttonObj, ModTranslation.GetString("PresetDiscardAndLoad", CustomOptionSaver.GetPresetName(presetId)));
                ShowPresetFileError(ModTranslation.GetString("PresetConflictPrompt"));
                return;
            }
            UIHelper.SetText(buttonObj, CustomOptionSaver.GetPresetName(presetId));
            if (loaded)
            {
                RefreshPresetMenuAfterImport();
                RefreshSelectedPreset();
            }
            else if (error != null)
            {
                RefreshPresetMenuAfterImport();
                ShowPresetFileError(error);
            }
        }), spriteRenderer, selectedObject: buttonObj.transform.Find("Selected")?.gameObject);
    }

    private static void RefreshSelectedPreset()
    {
        UpdateNowPresetText(StandardOptionMenuObjectData.Instance.CurrentOptionMenu);
        OptionMenuBase.UpdateOptionDisplayAll();
        if (AmongUsClient.Instance.AmHost)
        {
            CustomOptionManager.RpcSyncOptionsAll();
            RoleOptionManager.RpcSyncRoleOptionsAll();
        }
    }

    private static void ConfigureTrashButton(GameObject buttonObj, int presetId, string displayedName)
    {
        var passiveButton = buttonObj.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { buttonObj.GetComponent<BoxCollider2D>() };
        var selectedObject = buttonObj.transform.Find("Selected")?.gameObject;
        if (selectedObject != null)
            selectedObject.SetActive(false);

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            HandleDeletePreset(presetId, displayedName);
        }));
        passiveButton.OnMouseOver = new();
        passiveButton.OnMouseOver.AddListener((UnityAction)(() =>
        {
            selectedObject?.SetActive(true);
        }));

        passiveButton.OnMouseOut = new();
        passiveButton.OnMouseOut.AddListener((UnityAction)(() =>
        {
            selectedObject?.SetActive(false);
        }));
    }

    private static void ConfigurePresetExportSelectButton(GameObject buttonObj, int presetId)
    {
        if (buttonObj == null)
        {
            if (!warnedMissingPresetExportSelectButton)
            {
                Logger.Warning("Preset button prefab is missing ExportSelectButton. Preset export selection setup skipped.");
                warnedMissingPresetExportSelectButton = true;
            }
            return;
        }

        var collider = buttonObj.GetComponent<BoxCollider2D>();
        if (collider == null)
        {
            Logger.Warning($"Preset export select button for preset {presetId} is missing BoxCollider2D.");
            return;
        }

        var checkMark = buttonObj.transform.Find("CheckMark")?.gameObject;
        UpdatePresetExportSelectVisual(checkMark, presetId);
        var selectedObject = buttonObj.transform.Find("Selected")?.gameObject;
        if (selectedObject != null)
            selectedObject.SetActive(false);

        var passiveButton = buttonObj.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { collider };
        var spriteRenderer = buttonObj.GetComponent<SpriteRenderer>()
            ?? buttonObj.transform.Find("Background")?.GetComponent<SpriteRenderer>();
        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            TogglePresetExportSelection(presetId);
            UpdatePresetExportSelectVisual(checkMark, presetId);
            UpdateExportPresetsButtonText();
        }), spriteRenderer, selectedObject: selectedObject);
    }

    private static void TogglePresetExportSelection(int presetId)
    {
        if (SelectedPresetExportIds.Remove(presetId) ||
            (CustomOptionSaver.PresetNames.ContainsKey(presetId) && SelectedPresetExportIds.Add(presetId)))
            presetSelectionVersion++;
    }

    private static void UpdatePresetExportSelectVisual(GameObject checkMark, int presetId)
        => checkMark?.SetActive(SelectedPresetExportIds.Contains(presetId));

    public static void ClearPresetExportSelections()
    {
        if (SelectedPresetExportIds.Count == 0)
        {
            UpdateExportPresetsButtonText();
            return;
        }

        SelectedPresetExportIds.Clear();
        presetSelectionVersion++;
        UpdateAllPresetExportSelectVisuals();
        UpdateExportPresetsButtonText();
    }

    private static void UpdateAllPresetExportSelectVisuals()
    {
        var buttonsContainer = StandardOptionMenuObjectData.Instance?.PresetButtonsContainer;
        if (buttonsContainer == null)
            return;

        for (int i = 0; i < buttonsContainer.transform.childCount; i++)
        {
            var presetButton = buttonsContainer.transform.GetChild(i);
            if (!TryReadPresetIdFromButtonName(presetButton.name, out int presetId))
                continue;

            var checkMark = presetButton.Find("ExportSelectButton/CheckMark")?.gameObject;
            UpdatePresetExportSelectVisual(checkMark, presetId);
        }
    }

    private static bool TryReadPresetIdFromButtonName(string buttonName, out int presetId)
    {
        const string Prefix = "PresetButton_";
        presetId = 0;
        return buttonName != null
            && buttonName.StartsWith(Prefix)
            && int.TryParse(buttonName[Prefix.Length..], out presetId);
    }

    private static void PruneMissingPresetExportSelections()
    {
        if (SelectedPresetExportIds.RemoveWhere(presetId => !CustomOptionSaver.PresetNames.ContainsKey(presetId)) > 0)
            presetSelectionVersion++;
    }

    private static void UpdateExportPresetsButtonText()
    {
        var buttonObj = GetExportPresetsButton();
        if (buttonObj == null)
            return;

        string translationKey = presetExportButtonState switch
        {
            PresetExportButtonState.Exporting => "PresetExportingButton",
            PresetExportButtonState.Completed => "PresetExportCompletedButton",
            _ => GetSelectedPresetExportIds().Count == 0
                ? "PresetExportAllButton"
                : "PresetExportSelectedButton"
        };
        UIHelper.SetText(buttonObj, ModTranslation.GetString(translationKey));
    }

    private static GameObject GetExportPresetsButton()
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        if (menuData == null)
            return null;

        GameObject presetMenu = null;
        menuData.StandardOptionMenus?.TryGetValue(Categories.Categories.PresetSettings.Name, out presetMenu);
        presetMenu ??= menuData.CurrentOptionMenu;
        if (presetMenu == null)
            return null;

        return presetMenu.transform.Find("SubmitPreset/ExportPresetsButton")?.gameObject;
    }

    private static void SetPresetExportButtonState(PresetExportButtonState state)
    {
        presetExportButtonState = state;
        presetExportButtonStateVersion++;
        UpdateExportPresetsButtonText();
    }

    private static void SchedulePresetExportButtonReset(int stateVersion)
    {
        new LateTask(() =>
        {
            if (presetExportButtonStateVersion != stateVersion || presetExportButtonState != PresetExportButtonState.Completed)
                return;

            SetPresetExportButtonState(PresetExportButtonState.Normal);
        }, Constants.PresetExportCompletedDisplaySeconds, "ResetPresetExportButtonText", false);
    }

    private static void HandleDeletePreset(int presetId, string displayedName)
    {
        CancelDiscard();
        int previousPreset = CustomOptionSaver.CurrentPreset;
        string error = CustomOptionSaver.TryRemovePreset(presetId, displayedName);
        if (error != null)
        {
            RefreshPresetMenuAfterImport();
            ShowPresetFileError(error);
            return;
        }
        if (SelectedPresetExportIds.Remove(presetId))
            presetSelectionVersion++;

        // プリセットボタンを再生成
        var rightAreaInner = StandardOptionMenuObjectData.Instance.RightAreaInner;
        GeneratePresetButtons(rightAreaInner);
        if (CustomOptionSaver.CurrentPreset != previousPreset)
            RefreshSelectedPreset();
    }

    private static void ConfigurePresetWriteBox(GameObject presetMenu)
    {
        var writeBox = presetMenu.transform.Find("SubmitPreset/WriteBox").gameObject;
        var writeBoxTextBoxTMP = writeBox.GetComponent<TextBoxTMP>();
        var writeBoxTMP = writeBox.transform.Find("Text").GetComponent<TextMeshPro>();
        var writeBoxPassiveButton = writeBox.AddComponent<PassiveButton>();
        var writeBoxSpriteRenderer = writeBox.transform.Find("Background").GetComponent<SpriteRenderer>();

        UIHelper.SetText(writeBox, ModTranslation.GetString("PresetPleaseInput"));

        ConfigureWriteBoxButton(writeBox, writeBoxPassiveButton, writeBoxSpriteRenderer, writeBoxTextBoxTMP, writeBoxTMP);
        writeBoxTextBoxTMP.OnFocusLost = new();
        writeBoxTextBoxTMP.OnFocusLost.AddListener((UnityAction)(() =>
        {
            if (string.IsNullOrEmpty(writeBoxTextBoxTMP.text))
                UIHelper.SetText(writeBox, ModTranslation.GetString("PresetPleaseInput"));
        }));
        // ConfigureWriteBoxEnterEvent(writeBoxTextBoxTMP);
    }

    private static void ConfigureWriteBoxButton(
        GameObject writeBox,
        PassiveButton writeBoxPassiveButton,
        SpriteRenderer writeBoxSpriteRenderer,
        TextBoxTMP writeBoxTextBoxTMP,
        TextMeshPro writeBoxTMP)
    {
        writeBoxPassiveButton.Colliders = new Collider2D[] { writeBox.GetComponent<BoxCollider2D>() };

        UIHelper.ConfigurePassiveButton(writeBoxPassiveButton, (UnityAction)(() =>
        {
            writeBoxTextBoxTMP.GiveFocus();
            if (string.IsNullOrEmpty(writeBoxTextBoxTMP.text))
                writeBoxTMP.text = "";
        }), writeBoxSpriteRenderer, Color.green);
    }


    public static void ShowDefaultOptionMenu(CustomOptionCategory category, Transform parent)
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        if (menuData.StandardOptionMenus.TryGetValue(category.Name, out var existingMenu))
        {
            ShowExistingMenu(existingMenu, menuData);
            return;
        }

        var defaultMenu = CreateDefaultMenu(category.Name, parent);
        GenerateOptionsForCategory(category, defaultMenu.transform);
        UpdateOptionsActive();
        RecalculateOptionsPosition(defaultMenu.transform, menuData.RightAreaScroller);
        menuData.RightAreaInner.transform.localPosition = new(menuData.RightAreaInner.transform.localPosition.x, 0, menuData.RightAreaInner.transform.localPosition.z);

        menuData.StandardOptionMenus.Add(category.Name, defaultMenu);
        menuData.CurrentOptionMenu = defaultMenu;
    }
    private static void UpdateOptionsActive()
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        if (!menuData.CategoryOptionObjects.TryGetValue(menuData.CurrentCategory.Name, out var optionObjects))
            return;

        foreach (var (option, gameObject) in optionObjects)
        {
            bool shouldBeActive = ShouldOptionBeActive(option);
            gameObject.SetActive(shouldBeActive);
        }
    }
    private static bool ShouldOptionBeActive(CustomOption option) => option.ShouldDisplay();
    private static void RecalculateOptionsPosition(Transform menuTransform, Scroller scroller)
    {
        float lastY = 1.6f;
        int activeCount = 0;
        for (int i = 0; i < menuTransform.childCount; i++)
        {
            Transform child = menuTransform.GetChild(i);
            if (!child.gameObject.activeSelf)
                continue;
            child.localPosition = new Vector3(3.42f, lastY, -0.21f);
            lastY -= 0.7f;
            activeCount++;
        }

        if (scroller != null)
        {
            scroller.ContentYBounds.max = activeCount <= 6 ? 0f : (activeCount - 6) * 0.7f;
        }
    }

    private static void GenerateOptionsForCategory(CustomOptionCategory category, Transform menuTransform)
    {
        var optionObjects = new List<(CustomOption, GameObject)>();
        foreach (var option in category.Options)
        {
            // トップレベルのオプションはisChildフラグをfalseにして生成
            var obj = GenerateStandardOption(option, menuTransform, false);
            optionObjects.Add((option, obj));
            // 子オプションがあれば再帰的に生成
            GenerateChildOptions(option, menuTransform, optionObjects);
        }
        StandardOptionMenuObjectData.Instance.CategoryOptionObjects[category.Name] = optionObjects;
    }

    private static void GenerateChildOptions(CustomOption parentOption, Transform menuTransform, List<(CustomOption, GameObject)> optionObjects)
    {
        if (parentOption.ChildrenOption == null) return;

        foreach (var childOption in parentOption.ChildrenOption)
        {
            var obj = GenerateStandardOption(childOption, menuTransform, true);
            optionObjects.Add((childOption, obj));
            GenerateChildOptions(childOption, menuTransform, optionObjects);
        }
    }

    private static GameObject GenerateStandardOption(CustomOption option, Transform parent, bool isChild)
    {
        GameObject obj;
        if (option.IsBooleanOption)
        {
            obj = GenerateStandardOptionCheck(option, parent, isChild);
        }
        else
        {
            obj = GenerateStandardOptionSelect(option, parent, isChild);
        }
        return obj;
    }

    private static GameObject GenerateStandardOptionCheck(CustomOption option, Transform parent, bool isChild)
    {
        var check = CreateOptionCheckObject(option, parent, isChild);
        var checkMark = check.transform.Find("CheckMark").gameObject;

        // 初期状態を設定
        checkMark.SetActive((bool)option.Value);

        // UIデータを保存
        StandardOptionMenuObjectData.Instance.AddOptionUIData(
            StandardOptionMenuObjectData.Instance.CurrentCategory.Name,
            option,
            check,
            true
        );

        ConfigureCheckOptionButton(check, checkMark, option);
        return check;
    }

    private static GameObject CreateOptionCheckObject(CustomOption option, Transform parent, bool isChild)
    {
        var assetName = isChild ? "StandardChildOption_Check" : "StandardOption_Check";
        var check = UIHelper.InstantiateUIElement(
            assetName,
            parent,
            Vector3.zero,
            Vector3.one * 0.4f);

        UIHelper.SetText(check, ModTranslation.GetString(option.Name));
        return check;
    }

    private static void ConfigureCheckOptionButton(GameObject check, GameObject checkMark, CustomOption option)
    {
        var passiveButton = check.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { check.GetComponent<BoxCollider2D>() };
        var spriteRenderer = check.GetComponent<SpriteRenderer>();

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            bool newValue = !checkMark.activeSelf;
            checkMark.SetActive(newValue);
            option.UpdateSelection(newValue ? (byte)1 : (byte)0);
            UpdateOptionsActive();
            RecalculateOptionsPosition(check.transform.parent, StandardOptionMenuObjectData.Instance.RightAreaScroller);
            SnrSettingChangeNotifier.NotifyOptionChanged(option);

            if (AmongUsClient.Instance.AmHost)
            {
                CustomOptionManager.RpcSyncOption(option.Id, newValue ? (byte)1 : (byte)0);
            }
        }), spriteRenderer);
    }

    private static GameObject GenerateStandardOptionSelect(CustomOption option, Transform parent, bool isChild)
    {
        var selectObject = CreateOptionSelectObject(option, parent, isChild);
        var selectedText = selectObject.transform.Find("SelectedText").GetComponent<TMPro.TextMeshPro>();

        // UIデータを保存
        StandardOptionMenuObjectData.Instance.AddOptionUIData(
            StandardOptionMenuObjectData.Instance.CurrentCategory.Name,
            option,
            selectObject,
            false
        );

        ConfigureSelectOptionButtons(selectObject, selectedText, option);
        return selectObject;
    }

    private static GameObject CreateOptionSelectObject(CustomOption option, Transform parent, bool isChild)
    {
        var assetName = isChild ? "StandardChildOption_Select" : "StandardOption_Select";
        var selectObject = UIHelper.InstantiateUIElement(
            assetName,
            parent,
            Vector3.zero,
            Vector3.one * 0.4f);

        UIHelper.SetText(selectObject, ModTranslation.GetString(option.Name));
        return selectObject;
    }

    private static void ConfigureSelectOptionButtons(GameObject selectObject, TMPro.TextMeshPro selectedText, CustomOption option)
    {
        ConfigureSelectButton(selectObject, "Button_Minus", selectedText, option, isIncrement: false);
        ConfigureSelectButton(selectObject, "Button_Plus", selectedText, option, isIncrement: true);
    }

    private static void ConfigureSelectButton(
        GameObject selectObject,
        string buttonName,
        TMPro.TextMeshPro selectedText,
        CustomOption option,
        bool isIncrement)
    {
        var button = selectObject.transform.Find(buttonName).gameObject;
        var passiveButton = button.AddComponent<PassiveButton>();
        passiveButton.Colliders = new Collider2D[] { button.GetComponent<BoxCollider2D>() };
        var spriteRenderer = passiveButton.GetComponent<SpriteRenderer>();

        selectedText.text = option.GetCurrentSelectionString();

        UIHelper.ConfigurePassiveButton(passiveButton, (UnityAction)(() =>
        {
            HandleOptionSelection(option, selectedText, isIncrement);
        }), spriteRenderer);
    }

    private static void HandleOptionSelection(CustomOption option, TMPro.TextMeshPro selectedText, bool isIncrement)
    {
        byte newSelection;
        int additional = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? RoleOptionSettings.ShiftSelection : 1;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
        {
            newSelection = isIncrement ? (byte)(option.Selections.Length - 1) : (byte)0;
        }
        else
        {
            if (isIncrement)
            {
                newSelection = option.Selection + additional < option.Selections.Length ? (byte)(option.Selection + additional) : (byte)0;
            }
            else
            {
                newSelection = option.Selection - additional >= 0 ? (byte)(option.Selection - additional) : (byte)(option.Selections.Length - additional);
            }
        }

        UpdateOptionSelection(option, newSelection, selectedText);
        UpdateOptionsActive();
        RecalculateOptionsPosition(StandardOptionMenuObjectData.Instance.CurrentOptionMenu.transform, StandardOptionMenuObjectData.Instance.RightAreaScroller);

        // ホストの場合、他のプレイヤーに同期
        if (AmongUsClient.Instance.AmHost)
        {
            CustomOptionManager.RpcSyncOption(option.Id, newSelection);
        }
    }

    private static void UpdateOptionSelection(CustomOption option, byte newSelection, TMPro.TextMeshPro selectedText)
    {
        option.UpdateSelection(newSelection);
        selectedText.text = option.GetCurrentSelectionString();
        StandardOptionMenuObjectData.Instance.UpdateOptionDisplay();
        SnrSettingChangeNotifier.NotifyOptionChanged(option);
    }

    private static void UpdatePresetText(TMPro.TextMeshPro textComponent, int preset)
    {
        string presetName = CustomOptionSaver.GetPresetName(preset);
        textComponent.text = presetName;
    }

    private static void UpdateOptionUIValues(CustomOption option, Transform menuTransform)
    {
        var menuData = StandardOptionMenuObjectData.Instance;
        if (!menuData.CategoryOptionUIData.TryGetValue(menuData.CurrentCategory.Name, out var optionUIDataList))
            return;

        foreach (var optionUIData in optionUIDataList)
        {
            if (optionUIData.Option == option)
            {
                if (option.IsBooleanOption && optionUIData is StandardOptionMenuObjectData.CheckOptionUIData checkData)
                {
                    checkData.CheckMark.SetActive((bool)option.Value);
                }
                else if (!option.IsBooleanOption && optionUIData is StandardOptionMenuObjectData.SelectOptionUIData selectData)
                {
                    selectData.SelectedText.text = UIHelper.FormatOptionValue(option.Selections[option.Selection], option);
                }
                break;
            }
        }

        // 子オプションも再帰的に更新
        if (option.ChildrenOption != null)
        {
            foreach (var childOption in option.ChildrenOption)
            {
                UpdateOptionUIValues(childOption, menuTransform);
            }
        }
    }

    private static void ShowExistingMenu(GameObject existingMenu, StandardOptionMenuObjectData menuData)
    {
        menuData.CurrentOptionMenu = existingMenu;
        existingMenu.SetActive(true);
        menuData.UpdateOptionDisplay();
        RecalculateOptionsPosition(existingMenu.transform, menuData.RightAreaScroller);
        menuData.RightAreaInner.transform.localPosition = new Vector3(menuData.RightAreaInner.transform.localPosition.x, 0, menuData.RightAreaInner.transform.localPosition.z);
    }

    private static GameObject CreateDefaultMenu(string categoryName, Transform parent)
    {
        var menu = new GameObject($"{categoryName}OptionMenu");
        menu.transform.SetParent(parent);
        menu.transform.localScale = Vector3.one;
        menu.transform.localPosition = Vector3.zero;
        return menu;
    }
}
