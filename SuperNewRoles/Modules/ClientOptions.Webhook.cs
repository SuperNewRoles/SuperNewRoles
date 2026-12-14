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
    private static string _webhookDraft;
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
        _webhookDraft = null;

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
            label.transform.SetParent(_webhookEditor.transform, false);
            label.transform.localPosition = new Vector3(0, y, -0.3f);
            label.rectTransform.sizeDelta = new Vector2(7.2f, 0.56f);
            label.font = template.font;
            label.fontSharedMaterial = template.fontSharedMaterial;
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
        bool focused = false;
        SpriteRenderer input = null;
        void Focus(bool active)
        {
            focused = active;
            input.color = active ? HoverColor : Color.white;
        }
        Panel("Panel", 0, 0.5f, new(8.2f, 4.3f), Color.white, (UnityAction)(() => Focus(false)));
        Label("Title", "Discord Webhook URL", 1.52f, 4f);
        Label("Hint", ModTranslation.GetString("ClientOptions.WebhookHint"), 0.92f, 2.5f);
        var field = Label("MaskedUrl", "", 0.2f, 2.65f);
        var note = Label("Notice", ModTranslation.GetString("ClientOptions.WebhookNotice"), -0.53f, 2.1f);

        void Paste()
        {
            if (!focused) return;
            var url = GUIUtility.systemCopyBuffer?.Trim();
            _webhookDraft = DiscordResultWebhook.ValidUrl(url) ? url : null;
            // URL自体は描画せず、送信先の識別用にWebhook IDの末尾だけを表示する。
            field.text = DiscordResultWebhook.MaskedUrl(_webhookDraft);
            note.text = ModTranslation.GetString(_webhookDraft == null ? "ClientOptions.InvalidWebhook" : "ClientOptions.WebhookNotice");
            note.color = _webhookDraft == null ? new Color32(255, 120, 120, 255) : Color.white;
        }

        input = Panel("PasteField", 0.2f, 0, new(7.4f, 0.78f), Color.white, (UnityAction)(() => Focus(true)));
        Button("ClientOptions.WebhookCancel", -1.9f, CloseWebhookEditor);
        Button("ClientOptions.WebhookSave", 1.9f, () =>
        {
            if (!DiscordResultWebhook.SaveUrl(_webhookDraft))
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
        _animationOwner.StartCoroutine(WatchWebhookInput(_webhookEditor, Paste).WrapToIl2Cpp());
    }

    private static IEnumerator WatchWebhookInput(GameObject editor, Action paste)
    {
        while (editor != null && editor == _webhookEditor && editor.activeInHierarchy)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CloseWebhookEditor();
                yield break;
            }
            if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V))
                paste();
            yield return null;
        }
    }

    private static void CloseWebhookEditor()
    {
        _webhookDraft = null;
        if (_webhookEditor == null) return;
        _webhookEditor.SetActive(false);
        GameObject.Destroy(_webhookEditor);
        _webhookEditor = null;
        if (_menuObject != null) _menuObject.SetActive(true);
    }
}
