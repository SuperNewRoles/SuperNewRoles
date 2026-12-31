using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.CustomCosmetics.CosmeticsPlayer;

// SpriteMask は投票欄の本体描画と干渉するため、会議専用の複製だけを下端で切る。
internal sealed class VoteAreaCosmeticsClip : System.IDisposable
{
    private readonly Dictionary<SpriteRenderer, (Sprite Source, Sprite Copy)> clips = new();

    internal static void Apply(PlayerVoteArea area, CustomCosmeticsLayer layer)
    {
        if (layer?.ModdedCosmetics == null || area.MaskArea == null) return;
        Bounds bounds = area.MaskArea.bounds;
        if (bounds.size.y <= 0f) return;

        if (layer.VoteClip == null)
        {
            layer.VoteClip = new VoteAreaCosmeticsClip();
            CustomCosmeticsLayerMask.ApplyMaskType(layer, PlayerMaterial.MaskType.None);
        }
        var clip = layer.VoteClip;
        Vector3 bottom = bounds.min;
        clip.Update(layer.hat1?.FrontLayer, bottom);
        clip.Update(layer.hat1?.BackLayer, bottom);
        clip.Update(layer.hat2?.FrontLayer, bottom);
        clip.Update(layer.hat2?.BackLayer, bottom);
        clip.Update(layer.visor1?.Image, bottom);
        clip.Update(layer.visor2?.Image, bottom);
    }

    private void Update(SpriteRenderer renderer, Vector3 bottom)
    {
        if (renderer == null) return;
        Sprite source = renderer.sprite;
        if (clips.TryGetValue(renderer, out var cached))
        {
            if (source == cached.Copy) return;
            if (source == cached.Source)
            {
                renderer.sprite = cached.Copy;
                return;
            }
            Object.Destroy(cached.Copy);
            clips.Remove(renderer);
        }
        if (source == null) return;

        float cut = renderer.transform.InverseTransformPoint(bottom).y;
        if (cut <= source.bounds.min.y) return;
        var copy = Object.Instantiate(source);
        ClipGeometry(copy, cut);
        clips.Add(renderer, (source, copy));
        renderer.sprite = copy;
    }

    private static void ClipGeometry(Sprite sprite, float cut)
    {
        // アトラス内の隣の絵を拾わないよう、元の三角形ごとに境界との交点を求める。
        var vertices = sprite.vertices;
        var indices = sprite.triangles;
        var points = new List<Vector2>();
        var triangles = new List<ushort>();
        float units = sprite.pixelsPerUnit;
        Vector2 pivot = sprite.pivot;
        for (int i = 0; i < indices.Length; i += 3)
        {
            int start = points.Count;
            Vector2 prev = vertices[indices[i + 2]];
            for (int j = 0; j < 3; j++)
            {
                Vector2 next = vertices[indices[i + j]];
                if ((prev.y < cut) != (next.y < cut))
                {
                    float t = (cut - prev.y) / (next.y - prev.y);
                    points.Add(Vector2.Lerp(prev, next, t) * units + pivot);
                }
                if (next.y >= cut) points.Add(next * units + pivot);
                prev = next;
            }
            for (int j = start + 2; j < points.Count; j++)
            {
                triangles.Add((ushort)start);
                triangles.Add((ushort)(j - 1));
                triangles.Add((ushort)j);
            }
        }
        if (triangles.Count == 0)
        {
            // 全体が下端より下の場合も空の配列を Unity に渡さない。
            sprite.OverrideGeometry(new[] { pivot, pivot, pivot }, new ushort[] { 0, 1, 2 });
            return;
        }
        sprite.OverrideGeometry(points.ToArray(), triangles.ToArray());
    }

    public void Dispose()
    {
        foreach (var clip in clips.Values)
            Object.Destroy(clip.Copy);
        clips.Clear();
    }
}
