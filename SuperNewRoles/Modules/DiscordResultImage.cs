using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.Modules;

internal static class DiscordResultImage
{
    internal readonly record struct Entry(bool Winner, string Name, string Roles, string Status);
    private const int Width = 1440;
    private const int Layer = 30;
    private const float Scale = 100f;

    internal static Color Readable(Color color)
    {
        color.a = 1;
        return Color.Lerp(color, Color.white, Mathf.Clamp01((0.56f - color.grayscale) * 1.25f));
    }

    internal static byte[] Draw(TMP_Text template, string title, Color team, List<Entry> rows)
    {
        var root = new GameObject("DiscordResults");
        var previous = RenderTexture.active;
        RenderTexture target = null;
        Texture2D capture = null;
        Sprite fill = null;
        Camera camera = null;
        try
        {
            // Render only the dedicated layout, away from the live scene.
            root.transform.position = new Vector3(5000, 5000, 0);
            fill = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.zero, Scale);
            GameObject Child(string name, float x, float y, float z)
            {
                var obj = new GameObject(name) { layer = Layer };
                obj.transform.SetParent(root.transform, false);
                obj.transform.localPosition = new Vector3(x / Scale, -y / Scale, z);
                return obj;
            }

            void Bar(float x, float y, float width, float height, Color color)
            {
                var obj = Child("Bar", x, y + height, 1);
                obj.transform.localScale = new Vector3(width, height, 1);
                var renderer = obj.AddComponent<SpriteRenderer>();
                renderer.sprite = fill;
                renderer.color = color;
                renderer.sortingOrder = -10;
            }

            float Label(string value, float x, float y, float width, float size, Color color, bool rich = false)
            {
                var text = Child("Label", x, y, 0).AddComponent<TextMeshPro>();
                text.font = template.font;
                text.fontSharedMaterial = template.fontSharedMaterial;
                text.color = color;
                text.richText = rich;
                text.parseCtrlCharacters = false;
                text.alignment = TextAlignmentOptions.TopLeft;
                text.enableAutoSizing = false;
                text.enableWordWrapping = true;
                text.fontSize = size * 10 / Scale;
                text.rectTransform.pivot = new Vector2(0, 1);
                text.rectTransform.sizeDelta = new Vector2(width / Scale, 50);
                text.text = value;
                text.ForceMeshUpdate();
                return Mathf.Max(size, text.preferredHeight * Scale);
            }

            Color gold = new Color32(255, 213, 101, 255);
            Color muted = new Color32(170, 190, 216, 255);
            Bar(0, 0, Width, 8, Readable(team));
            const float margin = 42;
            float titleWidth = Width - 2 * margin;
            var logo = AssetManager.GetAsset<Sprite>("banner", AssetManager.AssetBundleType.Sprite);
            if (logo != null && logo.bounds.size.x > 0 && logo.bounds.size.y > 0)
            {
                // スプライトのピボットによらず右上に揃え、勝利見出しとの間に余白を残す。
                var bounds = logo.bounds;
                float pixelsPerUnit = Mathf.Min(288f / bounds.size.x, 96f / bounds.size.y);
                var badge = Child("SNRLogo", Width - margin - bounds.max.x * pixelsPerUnit,
                    24 + bounds.max.y * pixelsPerUnit, 0);
                badge.transform.localScale = Vector3.one * (pixelsPerUnit / Scale);
                badge.AddComponent<SpriteRenderer>().sprite = logo;
                titleWidth -= bounds.size.x * pixelsPerUnit + 32;
            }
            float top = Mathf.Max(136, 60 + Label(title, margin, 36, titleWidth, 48, Readable(team)));
            int index = 0;
            foreach (var row in rows)
            {
                if (row.Winner) Label("☆", 36, top + 15, 52, 35, gold);
                float name = Label(row.Name, 94, top + 16, 340, 30, row.Winner ? gold : Color.white);
                float role = Label(row.Roles, 464, top + 16, 674, 30, Color.white, true);
                float status = Label(row.Status, 1170, top + 16, 240, 28, muted);
                float height = Mathf.Ceil(Mathf.Max(name, Mathf.Max(role, status))) + 32;
                if (index++ % 2 == 0) Bar(24, top, Width - 48, height, new Color32(33, 44, 65, 255));
                if (row.Winner) Bar(24, top + 6, 4, height - 12, gold);
                top += height;
            }

            int pixels = Mathf.CeilToInt(top + 24);
            if (Width > SystemInfo.maxTextureSize || pixels > Math.Min(SystemInfo.maxTextureSize, 4096)) return null;
            camera = Child("ResultsCamera", Width / 2f, pixels / 2f, -10).AddComponent<Camera>();
            camera.enabled = false;
            camera.orthographic = true;
            camera.orthographicSize = pixels / (2 * Scale);
            camera.aspect = (float)Width / pixels;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(19, 27, 44, 255);
            camera.cullingMask = 1 << Layer;
            target = RenderTexture.GetTemporary(Width, pixels, 16, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            capture = new Texture2D(Width, pixels, TextureFormat.RGB24, false);
            capture.ReadPixels(new Rect(0, 0, Width, pixels), 0, 0);
            capture.Apply();
            return ImageConversion.EncodeToPNG(capture);
        }
        finally
        {
            if (camera != null) camera.targetTexture = null;
            RenderTexture.active = previous;
            if (target != null) RenderTexture.ReleaseTemporary(target);
            if (capture != null) Object.Destroy(capture);
            root.SetActive(false);
            Object.Destroy(root);
            if (fill != null) Object.Destroy(fill);
        }
    }
}
