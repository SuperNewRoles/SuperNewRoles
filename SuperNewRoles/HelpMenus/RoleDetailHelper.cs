using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace SuperNewRoles.HelpMenus;

/// <summary>
/// 役職詳細表示の共通機能を提供するヘルパークラス
/// </summary>
public static class RoleDetailHelper
{
    /// <summary>
    /// 役職詳細を表示する
    /// </summary>
    /// <param name="roleId">表示する役職ID</param>
    /// <param name="container">親コンテナ</param>
    /// <param name="menuObjectToHide">非表示にする元のメニューオブジェクト</param>
    /// <param name="roleDetailObject">設定する役職詳細オブジェクト参照</param>
    /// <param name="onCloseCallback">閉じるボタン押下時のコールバック</param>
    /// <returns>作成された役職詳細オブジェクト</returns>
    public static GameObject ShowRoleDetail(
        RoleId roleId,
        GameObject container,
        GameObject menuObjectToHide,
        System.Action onCloseCallback,
        bool useDirectRoleDetailLayout = false)
        => ShowRoleDetail(CustomRoleManager.GetRoleById(roleId), container, menuObjectToHide, onCloseCallback, useDirectRoleDetailLayout);

    internal static GameObject ShowRoleDetail(
        IRoleInformation role,
        GameObject container,
        GameObject menuObjectToHide,
        System.Action onCloseCallback,
        bool useDirectRoleDetailLayout = false)
    {
        var menuWasActive = menuObjectToHide != null && menuObjectToHide.activeSelf;
        var leftButtonsObject = GameObject.Find("HelpMenuObject/LeftButtons");
        var leftButtonsWereActive = leftButtonsObject != null && leftButtonsObject.activeSelf;
        GameObject roleDetailObject = null;
        try
        {
            return ShowRoleDetailCore(
                role,
                container,
                menuObjectToHide,
                onCloseCallback,
                useDirectRoleDetailLayout,
                createdObject => roleDetailObject = createdObject);
        }
        catch
        {
            // 呼び出し元へ参照を返す前に失敗した場合も、生成済みオブジェクトを破棄する。
            if (roleDetailObject != null)
                UIHelper.DestroyUiObject(roleDetailObject);
            if (menuWasActive && menuObjectToHide != null)
                menuObjectToHide.SetActive(true);
            if (leftButtonsWereActive && leftButtonsObject != null)
                leftButtonsObject.SetActive(true);
            throw;
        }
    }

    private static GameObject ShowRoleDetailCore(
        IRoleInformation role,
        GameObject container,
        GameObject menuObjectToHide,
        System.Action onCloseCallback,
        bool useDirectRoleDetailLayout,
        System.Action<GameObject> onCreated)
    {
        // メニューを非表示にする
        if (menuObjectToHide != null)
            menuObjectToHide.SetActive(false);

        // 左側のボタンを非表示にする
        var leftButtonsObject = GameObject.Find("HelpMenuObject/LeftButtons");
        if (leftButtonsObject != null)
            leftButtonsObject.SetActive(false);

        // MyRoleInfomationHelpMenuをAssetManagerから取得
        var roleDetailObject = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("MyRoleInfomationHelpMenu"), container.transform);
        onCreated(roleDetailObject);
        roleDetailObject.transform.localPosition = Vector3.zero;
        roleDetailObject.transform.localScale = Vector3.one;
        roleDetailObject.transform.localRotation = Quaternion.identity;

        // マスクとスクローラーの調整
        var mask = roleDetailObject.transform.Find("Mask");
        if (mask != null)
        {
            mask.transform.localScale = new Vector3(mask.transform.localScale.x, 4.19f, mask.transform.localScale.z);
            mask.transform.localPosition = useDirectRoleDetailLayout
                ? new Vector3(-0.8221f, 0f, 0f)
                : new Vector3(mask.transform.localPosition.x, 0f, mask.transform.localPosition.z);
        }
        var scroller = roleDetailObject.transform.Find("Scroller");
        if (scroller != null)
        {
            scroller.transform.localPosition = useDirectRoleDetailLayout
                ? new Vector3(-2.15f, 0.45f, 0f)
                : new Vector3(scroller.transform.localPosition.x, 0.45f, scroller.transform.localPosition.z);
        }

        // RoleDetailMenuにMenuObjectを設定
        RoleDetailMenu.SetMenuObject(roleDetailObject);

        // InLobbyTextを非表示にする
        var inLobbyText = roleDetailObject.transform.Find("InLobbyText")?.gameObject;
        if (inLobbyText != null)
            inLobbyText.SetActive(false);

        // 役職ボタンを生成
        var roleButtonsContainer = roleDetailObject.transform.Find("RoleButtons")?.gameObject;
        if (roleButtonsContainer != null)
        {
            for (int i = roleButtonsContainer.transform.childCount - 1; i >= 0; i--)
            {
                var child = roleButtonsContainer.transform.GetChild(i);
                if (child.name.StartsWith("RoleButton_"))
                    UIHelper.DestroyUiObject(child.gameObject);
            }

            if (role != null)
            {
                // 役職ボタンを生成
                var button = CreateDetailRoleButton(role, roleButtonsContainer.transform, Vector3.zero);
                // 役職詳細を表示
                RoleDetailMenu.OnRoleButtonClicked(role, button);
            }
            else
            {
                Logger.Error("表示する役職情報が見つかりませんでした。");
            }
        }
        else
        {
            Logger.Error("RoleButtonsコンテナが見つかりませんでした。");
        }

        return roleDetailObject;
    }

    /// <summary>
    /// 役職詳細表示用のボタンを作成
    /// </summary>
    /// <param name="role">役職情報</param>
    /// <param name="parent">親オブジェクト</param>
    /// <param name="position">位置</param>
    /// <returns>作成されたボタン</returns>
    public static GameObject CreateDetailRoleButton(IRoleInformation role, Transform parent, Vector3 position)
    {
        var bulkRoleButtonAsset = AssetManager.GetAsset<GameObject>("BulkRoleButton");
        var bulkRoleButton = GameObject.Instantiate(bulkRoleButtonAsset, parent);
        bulkRoleButton.name = $"RoleButton_{role.RoleName}";
        bulkRoleButton.transform.localPosition = position;
        bulkRoleButton.transform.localScale = Vector3.one * 0.36f;

        // テキスト設定
        var textComponent = bulkRoleButton.transform.Find("Text")?.GetComponent<TextMeshPro>();
        if (textComponent != null)
        {
            textComponent.text = ModHelpers.CsWithTranslation(role.RoleColor, role.RoleName);
        }

        UIHelper.ConfigureWhileInactive(bulkRoleButton, () =>
        {
            // ボタンイベント設定
            var passiveButton = bulkRoleButton.GetComponent<PassiveButton>()
                ?? bulkRoleButton.AddComponent<PassiveButton>();
            var collider = bulkRoleButton.GetComponent<BoxCollider2D>();
            passiveButton.Colliders = collider != null ? new Collider2D[] { collider } : System.Array.Empty<Collider2D>();
            passiveButton.OnClick = new();
            passiveButton.OnClick.AddListener((UnityAction)(() =>
            {
                RoleDetailMenu.OnRoleButtonClicked(role, bulkRoleButton);
            }));
            passiveButton.OnMouseOver = new();
            passiveButton.OnMouseOut = new();
        });

        return bulkRoleButton;
    }

    /// <summary>
    /// 役職詳細を表示する (IRoleInformation を受け取るオーバーロード)
    /// </summary>
    public static GameObject ShowRoleDetail(IRoleInformation roleInfo, GameObject container, GameObject menuObjectToHide, System.Action onCloseCallback)
    {
        // メニューを非表示にする
        if (menuObjectToHide != null)
            menuObjectToHide.SetActive(false);

        // 左側のボタンを非表示にする
        var leftButtonsObject = GameObject.Find("HelpMenuObject/LeftButtons");
        if (leftButtonsObject != null)
            leftButtonsObject.SetActive(false);

        // MyRoleInfomationHelpMenuをAssetManagerから取得
        var roleDetailObject = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("MyRoleInfomationHelpMenu"), container.transform);
        roleDetailObject.transform.localPosition = Vector3.zero;
        roleDetailObject.transform.localScale = Vector3.one;
        roleDetailObject.transform.localRotation = Quaternion.identity;

        // InLobbyTextを非表示にする
        var inLobbyText = roleDetailObject.transform.Find("InLobbyText")?.gameObject;
        if (inLobbyText != null)
            inLobbyText.SetActive(false);

        // RoleDetailMenuにMenuObjectを設定
        RoleDetailMenu.SetMenuObject(roleDetailObject);

        // 役職情報を表示 (RoleButtonsは不要なので削除)
        var roleButtonsContainer = roleDetailObject.transform.Find("RoleButtons")?.gameObject;
        if (roleButtonsContainer != null)
        {
            foreach (var child in roleButtonsContainer.GetChildren())
            {
                if (child.name.StartsWith("RoleButton_"))
                    GameObject.Destroy(child);
            }
        }

        // 役職詳細を表示
        RoleDetailMenu.ShowRoleInformation(roleInfo);

        // 閉じるボタンの設定
        SetupCloseButton(roleDetailObject, onCloseCallback);
        SetupBackButton(roleDetailObject, onCloseCallback);

        return roleDetailObject;
    }

    private static void SetupCloseButton(GameObject roleDetailObject, System.Action onCloseCallback)
    {
        var closeButton = roleDetailObject.transform.Find("CloseButton")?.gameObject;
        if (closeButton == null)
        {
            closeButton = new GameObject("CloseButton");
            closeButton.transform.SetParent(roleDetailObject.transform);
            closeButton.transform.localPosition = new Vector3(2.5f, 2.5f, 0);
            closeButton.transform.localScale = Vector3.one;

            var buttonRenderer = closeButton.AddComponent<SpriteRenderer>();
            buttonRenderer.sprite = AssetManager.GetAsset<Sprite>("CloseButton");

            var collider = closeButton.AddComponent<BoxCollider2D>();
            collider.size = new Vector2(0.5f, 0.5f);

            var passiveButton = closeButton.AddComponent<PassiveButton>();
            passiveButton.Colliders = new Collider2D[] { collider };
            passiveButton.OnClick = new();
            passiveButton.OnClick.AddListener((UnityAction)(() => onCloseCallback?.Invoke()));
        }
        else
        {
            var passiveButton = closeButton.GetComponent<PassiveButton>();
            if (passiveButton != null)
            {
                passiveButton.OnClick = new();
                passiveButton.OnClick.AddListener((UnityAction)(() => onCloseCallback?.Invoke()));
            }
        }
    }

    private static void SetupBackButton(GameObject roleDetailObject, System.Action onCloseCallback)
    {
        var backButton = new GameObject("BackButton");
        backButton.transform.SetParent(roleDetailObject.transform);
        backButton.transform.localPosition = new Vector3(-2.5f, 2.5f, 0);
        backButton.transform.localScale = Vector3.one;

        var backButtonRenderer = backButton.AddComponent<SpriteRenderer>();
        backButtonRenderer.sprite = AssetManager.GetAsset<Sprite>("BackButton");

        var backCollider = backButton.AddComponent<BoxCollider2D>();
        backCollider.size = new Vector2(0.5f, 0.5f);

        var backPassiveButton = backButton.AddComponent<PassiveButton>();
        backPassiveButton.Colliders = new Collider2D[] { backCollider };
        backPassiveButton.OnClick = new();
        backPassiveButton.OnClick.AddListener((UnityAction)(() => onCloseCallback?.Invoke()));
    }

    /// <summary>
    /// 役職詳細を閉じる
    /// </summary>
    /// <param name="roleDetailObject">役職詳細オブジェクト</param>
    /// <param name="menuObjectToShow">表示する元のメニューオブジェクト</param>
    public static void CloseRoleDetail(GameObject roleDetailObject, GameObject menuObjectToShow)
    {
        // 役職詳細を削除
        if (roleDetailObject != null)
        {
            UIHelper.DestroyUiObject(roleDetailObject);
        }

        // メニューを再表示
        if (menuObjectToShow != null)
        {
            menuObjectToShow.SetActive(true);
        }

        // 左側のボタンを再表示
        var leftButtonsObject = GameObject.Find("HelpMenuObject/LeftButtons");
        if (leftButtonsObject != null)
        {
            leftButtonsObject.SetActive(true);
        }
    }
}
