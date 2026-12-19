using UnityEngine;

namespace SuperNewRoles.Modules;



// Arrowクラスの実装
public class Arrow
{
    public float perc = 0.925f;
    public bool ForceShowWhenNear { get; }
    public SpriteRenderer image;
    public GameObject arrow;
    private Vector3 oldTarget;

    public static Sprite GetSprite() => AssetManager.GetAsset<Sprite>("Arrow.png");

    public Arrow(Color color) : this(color, forceShowWhenNear: false) { }

    public Arrow(Color color, bool forceShowWhenNear)
    {
        ForceShowWhenNear = forceShowWhenNear;
        arrow = new GameObject("Arrow")
        {
            layer = 5
        };
        image = arrow.AddComponent<SpriteRenderer>();
        image.sprite = GetSprite();
        image.color = color;
    }

    public void Update(Vector3 target, Color? color = null)
    {
        if (arrow == null) return;
        oldTarget = target;

        if (color.HasValue) image.color = color.Value;

        Camera main = Camera.main;
        Vector2 vector = target - main.transform.position;
        float num = vector.magnitude / (main.orthographicSize * perc);
        image.enabled = ForceShowWhenNear || (double)num > 0.3;
        Vector2 vector2 = main.WorldToViewportPoint(target);
        if (Between(vector2.x, 0f, 1f) && Between(vector2.y, 0f, 1f))
        {
            // 中心付近では向きが不安定になるため、対象の上から指す。
            var direction = ForceShowWhenNear && vector.sqrMagnitude < 0.6f * 0.6f
                ? Vector2.down : vector.normalized;
            arrow.transform.position = target - (Vector3)direction * 0.6f;
            float num2 = Mathf.Clamp(num, 0f, 1f);
            if (ForceShowWhenNear) num2 = Mathf.Max(num2, 0.3f);
            arrow.transform.localScale = new Vector3(num2, num2, num2);
        }
        else
        {
            Vector2 vector3 = new(Mathf.Clamp(vector2.x * 2f - 1f, -1f, 1f), Mathf.Clamp(vector2.y * 2f - 1f, -1f, 1f));
            float orthographicSize = main.orthographicSize;
            float num3 = main.orthographicSize * main.aspect;
            Vector3 vector4 = new(Mathf.LerpUnclamped(0f, num3 * 0.88f, vector3.x), Mathf.LerpUnclamped(0f, orthographicSize * 0.79f, vector3.y), 0f);
            arrow.transform.position = main.transform.position + vector4;
            arrow.transform.localScale = Vector3.one;
        }

        LookAt2d(arrow.transform, target);
    }

    private void LookAt2d(Transform transform, Vector3 target)
    {
        Vector3 vector = target - transform.position;
        vector.Normalize();
        float num = Mathf.Atan2(vector.y, vector.x);
        if (transform.lossyScale.x < 0f)
            num += 3.1415927f;
        transform.rotation = Quaternion.Euler(0f, 0f, num * 57.29578f);
    }

    private bool Between(float value, float min, float max)
    {
        return value > min && value < max;
    }
}
