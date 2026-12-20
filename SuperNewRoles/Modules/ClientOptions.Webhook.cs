using System;
using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using SuperNewRoles.CustomOptions;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace SuperNewRoles.Modules;

public static partial class ClientOptions
{
    private static GameObject _webhookEditor;
    private static TextBoxTMP _webhookInput;
    private static bool _closingWebhook;
    internal static bool WebhookEditorOpen => _webhookEditor != null && _webhookEditor.activeInHierarchy;

    private static void OpenWebhookEditor()
    {
        if (_webhookEditor != null || _isClosing) return;
        var background = _dialogObject.transform.Find("DialogBackground");
        var template = _menuObject.GetComponentInChildren<TextMeshPro>(true);
        if (background == null || template == null)
        {
            Logger.Warning($"Webhook editor unavailable: background={background != null}, text={template != null}", "ClientOptions");
            return;
        }

        _webhookEditor = new GameObject("WebhookEditor");
        _webhookEditor.transform.SetParent(_dialogObject.transform, false);
        _webhookEditor.transform.localPosition = new Vector3(0, 0, -4);
        _closingWebhook = false;

        SpriteRenderer Panel(string name, float y, float z, Vector2 size, Color color, UnityAction click)
        {
            var obj = GameObject.Instantiate(background.gameObject, _webhookEditor.transform);
            obj.name = name;
            obj.transform.localPosition = new Vector3(0, y, z);
            var sprite = obj.GetComponent<SpriteRenderer>();
            sprite.size = size;
            sprite.color = color;
            ConfigureEmptyPassiveButton(obj, size, click);
            return sprite;
        }

        TextMeshPro Label(string name, string value, float y, float size)
        {
            var label = new GameObject(name).AddComponent<TextMeshPro>();
            label.gameObject.layer = background.gameObject.layer;
            label.sortingOrder = 1;
            label.transform.SetParent(_webhookEditor.transform, false);
            label.transform.localPosition = new Vector3(0, y, -0.3f);
            label.rectTransform.sizeDelta = new Vector2(7.2f, 0.56f);
            label.font = template.font;
            label.fontSharedMaterial = GetOrCreateUnmaskedTextMaterial(template.fontSharedMaterial);
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 1.2f;
            label.fontSizeMax = size;
            label.enableWordWrapping = false;
            label.richText = false;
            label.color = Color.white;
            label.text = value;
            return label;
        }

        void Button(string key, float x, Action click)
        {
            var obj = GameObject.Instantiate(AssetManager.GetAsset<GameObject>(CategoryButtonAssetName), _webhookEditor.transform);
            obj.name = key;
            obj.transform.localPosition = new Vector3(x, -1.3f, -0.2f);
            obj.transform.localScale = Vector3.one * CategoryButtonScale;
            UIHelper.SetText(obj, ModTranslation.GetString(key));
            BringOptionTextToFront(obj);
            var button = obj.AddComponent<PassiveButton>();
            button.Colliders = new Collider2D[] { obj.GetComponent<BoxCollider2D>() };
            ConfigureButtonOptionButton(button, obj, click);
        }

        Panel("Backdrop", 0, 1, new(BackdropWidth, BackdropHeight), new Color(0, 0, 0, BackdropAlpha), (UnityAction)CloseWebhookEditor);
        Panel("Panel", 0, 0.5f, new(8.2f, 4.3f), Color.white, null);
        Label("Title", "Discord Webhook URL", 1.52f, 4f);
        Label("Hint", ModTranslation.GetString("ClientOptions.WebhookHint"), 0.92f, 2.5f);
        var saved = DiscordResultWebhook.MaskedUrl(ConfigRoles.DiscordWebhookUrl.Value);
        var field = Label("MaskedUrl", saved, 0.2f, 2.65f);
        var notice = ModTranslation.GetString("ClientOptions.WebhookNotice",
            ModTranslation.GetString("ClientOptions.SendDiscordResults"));
        var note = Label("Notice", notice, -0.53f, 2.1f);
        var input = Panel("PasteField", 0.2f, 0, new(7.4f, 0.78f), Color.white, null);
        var box = _webhookInput = input.gameObject.AddComponent<TextBoxTMP>();
        // 保存済みのトークンをキーボードに渡さず、入力中も表示は識別用の末尾だけにする。
        box.outputText = Label("InputBuffer", "", 0.2f, 2.65f);
        box.outputText.color = Color.clear;
        box.text = "";
        box.Hidden = true;
        box.AllowPaste = true;
        box.AllowSymbols = true; // URLの「:」「/」
        box.AllowEmail = true;   // トークンの「_」
        box.characterLimit = 513;
        box.OnEnter = new();
        box.OnChange = new();
        box.OnFocus = new();
        box.OnFocusLost = new();
        bool hovering = false;
        void UpdateField()
        {
            input.color = hovering || box.hasFocus ? HoverColor : Color.white;
            string draft = box.text.Trim();
            bool invalid = draft.Length > 0 && !DiscordResultWebhook.ValidUrl(draft);
            field.text = draft.Length == 0 ? (box.hasFocus ? "" : saved) :
                invalid ? "********" : DiscordResultWebhook.MaskedUrl(draft);
            note.text = invalid ? ModTranslation.GetString("ClientOptions.InvalidWebhook") : notice;
            note.color = invalid ? new Color32(255, 120, 120, 255) : Color.white;
        }
        box.OnChange.AddListener((UnityAction)UpdateField);
        box.OnFocus.AddListener((UnityAction)UpdateField);
        box.OnFocusLost.AddListener((UnityAction)UpdateField);
        var button = input.GetComponent<PassiveButton>();
        button.OnClick.AddListener((UnityAction)(() => { box.GiveFocus(); UpdateField(); }));
        button.OnMouseOver.AddListener((UnityAction)(() => { hovering = true; UpdateField(); }));
        button.OnMouseOut.AddListener((UnityAction)(() => { hovering = false; UpdateField(); }));
        Button("ClientOptions.WebhookCancel", -1.9f, CloseWebhookEditor);
        Button("ClientOptions.WebhookSave", 1.9f, () =>
        {
            if (_closingWebhook) return;
            var draft = box.text.Trim();
            if (draft.Length == 0 && saved.Length > 0)
            {
                CloseWebhookEditor();
                return;
            }
            if (!DiscordResultWebhook.SaveUrl(draft))
            {
                note.text = ModTranslation.GetString("ClientOptions.InvalidWebhook");
                note.color = new Color32(255, 120, 120, 255);
                return;
            }
            CloseWebhookEditor();
            RefreshCurrentCategory();
        });
        _menuObject.SetActive(false);
        DisableSpriteMasksTemporarily();
        _animationOwner.StartCoroutine(AnimateWebhookEditor(_webhookEditor).WrapToIl2Cpp());
    }

    private static IEnumerator AnimateWebhookEditor(GameObject editor)
    {
        float progress = 0;
        while (editor != null && editor == _webhookEditor && editor.activeInHierarchy)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) CloseWebhookEditor();
            progress = Mathf.MoveTowards(progress, _closingWebhook ? 0 : 1, Time.unscaledDeltaTime / DialogAnimationDuration);
            editor.transform.localScale = Vector3.one * Mathf.SmoothStep(0, 1, progress);
            if (_closingWebhook && progress == 0)
            {
                DestroyWebhookEditor();
                yield break;
            }
            yield return null;
        }
    }

    private static void CloseWebhookEditor()
    {
        _closingWebhook = true;
        if (_webhookInput != null) _webhookInput.LoseFocus();
    }

    private static void DestroyWebhookEditor()
    {
        if (_webhookInput != null) _webhookInput.LoseFocus();
        _webhookInput = null;
        if (_webhookEditor == null) return;
        _webhookEditor.SetActive(false);
        GameObject.Destroy(_webhookEditor);
        _webhookEditor = null;
        if (_menuObject != null) _menuObject.SetActive(true);
    }
}
