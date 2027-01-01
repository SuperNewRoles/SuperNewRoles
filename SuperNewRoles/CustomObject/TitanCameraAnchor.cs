using UnityEngine;

namespace SuperNewRoles.CustomObject;

/// <summary>
/// FollowerCameraをマップ中央へ向けるための目印。FollowerCameraの対象はMonoBehaviourでなければならない。
/// </summary>
public class TitanCameraAnchor : MonoBehaviour
{
    public static TitanCameraAnchor Create(Vector2 position)
    {
        var anchor = new GameObject("TitanCameraAnchor").AddComponent<TitanCameraAnchor>();
        anchor.transform.position = position;
        return anchor;
    }
}
