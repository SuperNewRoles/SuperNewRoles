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
        var outlineMeshes = new List<Mesh>();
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

            TextMeshPro Label(string value, float x, float y, float width, float size, Color color, bool rich = false)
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
                return text;
            }

            // フォントの行高ではなく描画された字形の中心を合わせる。
            void Center(TextMeshPro text, float centerY)
            {
                var position = text.transform.localPosition;
                position.y = -centerY / Scale - text.textBounds.center.y;
                text.transform.localPosition = position;
                AddAsciiOutline(text, outlineMeshes);
            }

            Color gold = new Color32(255, 213, 101, 255);
            Color muted = new Color32(170, 190, 216, 255);
            Bar(0, 0, Width, 8, Readable(team));
            const float margin = 42;
            float titleWidth = Width - 2 * margin;
            float logoHeight = 0;
            GameObject badge = null;
            var logo = AssetManager.GetAsset<Sprite>("banner", AssetManager.AssetBundleType.Sprite);
            if (logo != null && logo.bounds.size.x > 0 && logo.bounds.size.y > 0)
            {
                // スプライトのピボットによらず右上に揃え、勝利見出しとの間に余白を残す。
                var bounds = logo.bounds;
                float pixelsPerUnit = Mathf.Min(288f / bounds.size.x, 48f / bounds.size.y);
                logoHeight = bounds.size.y * pixelsPerUnit;
                badge = Child("SNRLogo", Width - margin - bounds.max.x * pixelsPerUnit,
                    72 + bounds.center.y * pixelsPerUnit, 0);
                badge.transform.localScale = Vector3.one * (pixelsPerUnit / Scale);
                badge.AddComponent<SpriteRenderer>().sprite = logo;
                titleWidth -= bounds.size.x * pixelsPerUnit + 32;
            }
            var heading = Label(title, margin, 0, titleWidth, 48, Readable(team));
            float headingHeight = heading.textBounds.size.y * Scale;
            float headerCenter = Mathf.Max(72, 24 + headingHeight / 2);
            Center(heading, headerCenter);
            if (badge != null)
                badge.transform.localPosition += Vector3.down * ((headerCenter - 72) / Scale);
            float top = Mathf.Max(136, headerCenter + Mathf.Max(headingHeight, logoHeight) / 2 + 24);
            int index = 0;
            foreach (var row in rows)
            {
                var star = row.Winner ? Label("☆", 36, 0, 52, 35, gold) : null;
                var name = Label(row.Name, 94, 0, 340, 30, row.Winner ? gold : Color.white);
                var role = Label(row.Roles, 464, 0, 674, 30, Color.white, true);
                var status = Label(row.Status, 1170, 0, 240, 28, muted);
                float height = Mathf.Ceil(Mathf.Max(35, Scale * Mathf.Max(name.textBounds.size.y,
                    Mathf.Max(role.textBounds.size.y, status.textBounds.size.y)))) + 32;
                float center = top + height / 2;
                if (star != null) Center(star, center - 2);
                Center(name, center);
                Center(role, center);
                Center(status, center);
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
            foreach (var mesh in outlineMeshes) Object.Destroy(mesh);
            if (fill != null) Object.Destroy(fill);
        }
    }

    // ビットマップフォントでも縁取りできるよう、組版済みの英数字だけを黒く重ねる。
    // 元のメッシュとフォント素材は変更しない。
    private static void AddAsciiOutline(TextMeshPro text, List<Mesh> meshes)
    {
        var info = text.textInfo;
        var characters = info.characterInfo;
        var groups = new Dictionary<int, (Material Material, List<int> Triangles)>();
        for (int i = 0; i < info.characterCount; i++)
        {
            var glyph = characters[i];
            if (!glyph.isVisible || glyph.character is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'))
                continue;
            if (!groups.TryGetValue(glyph.materialReferenceIndex, out var group))
                groups[glyph.materialReferenceIndex] = group = (glyph.material, new List<int>());
            int v = glyph.vertexIndex;
            group.Triangles.AddRange(new[] { v, v + 1, v + 2, v + 2, v + 3, v });
        }

        foreach (var (index, group) in groups)
        {
            var source = info.meshInfo[index];
            var mesh = Object.Instantiate(source.mesh);
            meshes.Add(mesh);
            mesh.triangles = group.Triangles.ToArray();
            var colors = new Color32[mesh.vertexCount];
            Array.Fill(colors, new Color32(0, 0, 0, 255));
            mesh.colors32 = colors;
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4;
                var obj = new GameObject("AsciiOutline") { layer = Layer };
                obj.transform.SetParent(text.transform, false);
                obj.transform.localPosition = new Vector3(Mathf.Cos(angle) * 2 / Scale, Mathf.Sin(angle) * 2 / Scale, 0.1f);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = group.Material;
                renderer.sortingOrder = -1;
            }
        }
    }
}
