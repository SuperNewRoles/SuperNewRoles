using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Hazel;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;
using TMPro;
using HarmonyLib;

namespace SuperNewRoles.Roles.Crewmate;

class Balancer : RoleBase<Balancer>
{
    public override RoleId Role { get; } = RoleId.Balancer;
    public override Color32 RoleColor { get; } = new(255, 128, 0, byte.MaxValue);
    public override Sprite RoleIcon => AssetManager.GetAsset<Sprite>("BalancerRoleIcon.png");
    public override List<Func<AbilityBase>> Abilities { get; } = [() => new BalancerAbility(BalancerUseCount)];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Crewmate;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Crewmate;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Crewmate;
    public override TeamTag TeamTag { get; } = TeamTag.Crewmate;
    public override RoleTag[] RoleTags { get; } = [RoleTag.PowerPlayResistance];

    // 天秤会議時間
    [CustomOptionFloat("BalancerVoteTime", 0f, 180f, 2.5f, 30f)]
    public static float BalancerVoteTime;

    // 天秤使用回数
    [CustomOptionInt("BalancerUseCount", 1, 10, 1, 1)]
    public static int BalancerUseCount;

    // 未投票時ランダムに投票する
    [CustomOptionBool("BalancerRandomVoteWhenNoVote", true)]
    public static bool BalancerRandomVoteWhenNoVote;

    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Crewmate;
}

class BalancerAbility : AbilityBase, IAbilityCount
{
    #region Constants
    // アニメーション関連の定数
    private const int CHAIN_SPRITE_COUNT = 15;
    private const int CHAIN_OBJECT_COUNT = 11;
    private const float ANIMATION_FADE_STEP = 6.2f;
    private const float EYE_ROTATION_SPEED = 0.1f;
    private const float FAST_ROTATION_SPEED = 25f;
    private const float CHAIN_DELAY_TIME = 0.35f;
    private const float EYE_WAIT_TIME = 0.8f;
    private const float OPEN_WAIT_TIME = 1f;
    private const float SLIDE_SPEED = 0.6f;

    // UI位置の定数
    private const float LEFT_PLAYER_POS_X = -2.9f;
    private const float RIGHT_PLAYER_POS_X = 2.3f;
    private const float PLAYER_POS_Y = 0f;
    private const float PLAYER_POS_Z = -0.9f;

    private static readonly string[] TitleTexts =
    [
        "BalancerTitleTextEither",
        "BalancerTitleTextAverage",
        "BalancerTitleTextYouVoteEither",
        "BalancerTitleTextEitherExile",
        "BalancerTitleTextWhoIsImpostor",
        "BalancerTitleTextGetBalance",
        "BalancerTitleTextPleaseVote"
    ];
    #endregion

    #region Fields
    private List<PlayerControl> targetPlayers = new();
    public bool isAbilityUsed = false;
    private PlayerControl targetPlayerLeft;
    private PlayerControl targetPlayerRight;
    private byte leftCandidateId;
    private byte rightCandidateId;
    private static (int Meeting, byte Candidate)? pendingAdditionalExile;
    internal static ExPlayerControl AdditionalExileCandidate =>
        pendingAdditionalExile is { } pending && pending.Meeting == MeetingStartEvent.MeetingCount
            ? ExPlayerControl.ById(pending.Candidate) : null;
    private bool isDoubleExile = false;
    public bool isOnePlayerDead = false;
    private bool isNoPlayerToExile = false;
    private bool isPlayerStatusHandled = false;
    private EventListener<WrapUpEventData> pendingWrapUp;
    private readonly List<(Transform item, Vector3 position, bool active)> meetingLayout = new();
    private float normalDiscussionTimer;
    private MeetingHud.MeetingStates normalMeetingState;
    private string normalTitle;
    private Vector3 normalTitleScale;
    private bool normalTitleTranslation;

    public static BalancerAbility BalancingAbility { get; private set; }
    public static MeetingHud currentMeetingHud;

    // 天秤ボタン
    private BalancerMeetingButton balancerButton;

    // アニメーション関連のオブジェクト
    public static SpriteRenderer BackObject;
    public static SpriteRenderer BackPictureObject;
    public static List<(SpriteRenderer renderer, float timer, int frameIndex)> ChainObjects;

    // アニメーション状態
    private static List<Sprite> chainSprites = new();
    private static int animIndex;
    private static SpriteRenderer eyeBackRender;
    private static SpriteRenderer eyeRender;
    private static TextMeshPro textUseAbility;
    private static TextMeshPro textPleaseVote;
    private static float textPleaseTimer;
    private static PlayerVoteArea leftPlayerArea;
    private static PlayerVoteArea rightPlayerArea;
    private static float rotate;
    private static float openTimer;
    public static int PleaseVoteAnimIndex;
    private static ExileController additionalExileController;
    internal static bool IsAdditionalExileController(ExileController controller)
        => additionalExileController != null && controller == additionalExileController;

    // UI関連
    private TextMeshPro limitText;
    private string lastLimitText = "";
    #endregion

    #region Enums
    public enum BalancerState
    {
        NotBalance,
        Animation_Chain,
        Animation_Eye,
        Animation_Open,
        WaitVote
    }
    #endregion

    public BalancerState CurrentState { get; private set; } = BalancerState.NotBalance;

    public BalancerAbility(int useCount)
    {
        Count = useCount;
    }

    #region State Management
    private void ClearAndReload()
    {
        pendingWrapUp?.RemoveListener();
        pendingWrapUp = null;
        meetingLayout.Clear();
        targetPlayers.Clear();
        CurrentState = BalancerState.NotBalance;
        isDoubleExile = false;
        targetPlayerLeft = null;
        targetPlayerRight = null;
        isAbilityUsed = false;
        isOnePlayerDead = false;
        isNoPlayerToExile = false;
        isPlayerStatusHandled = false;
        BalancingAbility = null;
        currentMeetingHud = null;

        if (balancerButton != null)
        {
            balancerButton.firstSelectedTarget = null;
        }

        CleanupAnimationObjects();
    }

    // staticを絶対消し去りたい
    [HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Awake))]
    public static class MeetingHudAwakePatch
    {
        public static void Postfix(MeetingHud __instance)
        {
            BalancingAbility?.ClearAndReload();
            pendingAdditionalExile = null;
            additionalExileController = null;
            BalancingAbility = null;
            currentMeetingHud = null;
        }
    }

    private void CleanupAnimationObjects()
    {
        if (BackObject != null)
        {
            GameObject.Destroy(BackObject.gameObject);
            BackObject = null;
        }

        if (BackPictureObject != null)
        {
            GameObject.Destroy(BackPictureObject.gameObject);
            BackPictureObject = null;
        }

        if (ChainObjects != null)
        {
            foreach (var chainObj in ChainObjects)
            {
                if (chainObj.renderer != null)
                    GameObject.Destroy(chainObj.renderer.gameObject);
            }
            ChainObjects?.Clear();
        }

        if (eyeBackRender != null)
        {
            GameObject.Destroy(eyeBackRender.gameObject);
            eyeBackRender = null;
        }

        if (eyeRender != null)
        {
            GameObject.Destroy(eyeRender.gameObject);
            eyeRender = null;
        }

        if (textUseAbility != null)
        {
            GameObject.Destroy(textUseAbility.gameObject);
            textUseAbility = null;
        }

        if (textPleaseVote != null)
        {
            GameObject.Destroy(textPleaseVote.gameObject);
            textPleaseVote = null;
        }
    }
    #endregion

    #region Lifecycle
    public override void AttachToLocalPlayer()
    {
        SubscribeWithAbility(FixedUpdateEvent.Instance, Update);
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(MeetingStartEvent.Instance, x => OnMeetingStart());
        SubscribeWithAbility(MeetingCloseEvent.Instance, x => OnMeetingClosed());
        SubscribeWithAbility(FixedUpdateEvent.Instance, FixedUpdateAnimation);
        SubscribeWithAbility(VotingCompleteEvent.Instance, OnVotingComplete);

        balancerButton = new BalancerMeetingButton(this);
        ExPlayerControl exPlayer = Player;
        exPlayer.AddAbility(balancerButton, new AbilityParentAbility(this));
    }

    public override void DetachToAlls()
    {
        base.DetachToAlls();

        if (BalancingAbility == this && pendingWrapUp == null)
        {
            if (currentMeetingHud != null && currentMeetingHud == MeetingHud.Instance && IsValidMeetingState())
                RestoreNormalVoting(currentMeetingHud);
            ClearAndReload();
        }
        if (limitText != null) GameObject.Destroy(limitText.gameObject);
    }
    #endregion

    #region Update Methods
    private void Update()
    {
        if (limitText == null) return;

        if (Player.IsDead())
        {
            GameObject.Destroy(limitText.gameObject);
            limitText = null;
            lastLimitText = "";
        }
        else
        {
            string newText = ModTranslation.GetString("BalancerLimitText", Count);
            if (lastLimitText != newText)
            {
                limitText.text = newText;
                lastLimitText = newText;
            }
        }
    }

    public void FixedUpdateAnimation()
    {
        if (CurrentState == BalancerState.NotBalance) return;
        if (!IsValidMeetingState()) return;

        if (CheckPlayerStatus()) return;

        if (AmongUsClient.Instance.AmHost && CurrentState == BalancerState.WaitVote &&
            (CheckAllPlayersVoted() || IsVoteTimerExpired()))
        {
            EndBalancing();
            return;
        }

        UpdateAnimationByState();
        if (MeetingHud.Instance?.SkipVoteButton != null) MeetingHud.Instance.SkipVoteButton.gameObject.SetActive(false);
    }

    private bool IsValidMeetingState()
    {
        if (MeetingHud.Instance == null) return false;
        return MeetingHud.Instance.state is MeetingHud.MeetingStates.Discussion
            or MeetingHud.MeetingStates.Voted
            or MeetingHud.MeetingStates.NotVoted;
    }

    private bool CheckPlayerStatus()
    {
        bool leftDead = IsUnavailable(targetPlayerLeft);
        bool rightDead = IsUnavailable(targetPlayerRight);

        if (leftDead || rightDead)
        {
            if (isPlayerStatusHandled) return true;

            isPlayerStatusHandled = true;
            PlayerControl target = !leftDead ? targetPlayerLeft : !rightDead ? targetPlayerRight : null;

            if (AmongUsClient.Instance.AmHost && MeetingHud.Instance != null)
            {
                NetworkedPlayerInfo exiled = target?.Data;
                bool wasOverruled = MeetingHudCheckForEndVotingPatch.TryApplyJudgeOverrule(MeetingHud.Instance, ref exiled, out ushort overruleNonce);
                if (SafecrackerAbility.TryGuardMeetingExile(exiled))
                    exiled = null;
                MeetingHud.Instance.RpcVotingComplete(new List<MeetingHud.VoterState>().ToArray(), exiled, false, wasOverruled, overruleNonce);
            }
            return true;
        }
        return false;
    }

    private static bool IsUnavailable(PlayerControl player)
    {
        return player == null
            || player.Data == null
            || player.Data.IsDead
            || player.Data.Disconnected;
    }

    private bool CheckAllPlayersVoted()
    {
        return MeetingHud.Instance.playerStates.All(area => area.AmDead || area.DidVote);
    }

    private bool IsVoteTimerExpired()
    {
        return CurrentState == BalancerState.WaitVote &&
            MeetingHud.Instance != null &&
            MeetingHud.Instance.discussionTimer >= GetVoteDeadline();
    }

    private static float GetVoteDeadline()
    {
        var options = GameOptionsManager.Instance.CurrentGameOptions;
        return options.GetInt(Int32OptionNames.DiscussionTime) + GetBalancerVotingTime();
    }

    // Vanilla uses integer seconds and treats zero as unlimited. The initial
    // discussionTimer offset below preserves the configured fractional or zero duration.
    private static int GetBalancerVotingTime() => Mathf.Max(1, Mathf.CeilToInt(Balancer.BalancerVoteTime));

    [HarmonyPatch(typeof(LogicOptionsNormal), nameof(LogicOptionsNormal.GetVotingTime))]
    public static class BalancerVotingTimePatch
    {
        public static void Postfix(ref int __result)
        {
            if (BalancingAbility != null && currentMeetingHud != null &&
                currentMeetingHud == MeetingHud.Instance && BalancingAbility.IsValidMeetingState())
                // バニラでは0秒が無制限。演出中のタイムアウトを防ぐ。
                __result = BalancingAbility.CurrentState == BalancerState.WaitVote ? GetBalancerVotingTime() : 0;
        }
    }

    private void UpdateAnimationByState()
    {
        switch (CurrentState)
        {
            case BalancerState.Animation_Chain:
                UpdateChainAnimation();
                break;
            case BalancerState.Animation_Eye:
                UpdateEyeAnimation();
                break;
            case BalancerState.Animation_Open:
                UpdateOpenAnimation();
                break;
            case BalancerState.WaitVote:
                UpdateWaitVoteState();
                break;
        }
    }
    #endregion

    #region Animation Updates
    private void UpdateChainAnimation()
    {
        bool allChainsComplete = true;

        for (int i = 0; i <= animIndex && i < ChainObjects.Count; i++)
        {
            var chainObj = ChainObjects[i];
            if (chainObj.frameIndex < chainSprites.Count)
            {
                chainObj.renderer.sprite = chainSprites[chainObj.frameIndex];
                ChainObjects[i] = (chainObj.renderer, chainObj.timer, chainObj.frameIndex + 1);
                allChainsComplete = false;
            }
        }

        if (animIndex + 1 < ChainObjects.Count)
            animIndex++;

        if (allChainsComplete)
        {
            textPleaseTimer -= Time.fixedDeltaTime;
            if (textPleaseTimer <= 0)
            {
                TransitionToEyeAnimation();
            }
        }
    }

    private void UpdateEyeAnimation()
    {
        animIndex++;

        if (animIndex <= 40)
        {
            byte alpha = (byte)Mathf.Min(255, animIndex * ANIMATION_FADE_STEP);
            SetObjectsAlpha(alpha);
        }
        else
        {
            HandleEyeAnimationPhases();
        }

        UpdateEyeRotation();
    }

    private void UpdateOpenAnimation()
    {
        animIndex++;

        if (animIndex <= 20)
        {
            byte alpha = (byte)Mathf.Min(255, animIndex * 16f);
            SetOpenAnimationAlpha(alpha);
        }

        SlideObjectsLeft();

        if (BackObject.transform.localPosition.x <= -10)
        {
            TransitionToWaitVote();
        }

        UpdateEyeRotation();
    }

    private void UpdateWaitVoteState()
    {
        // プレイヤー以外のエリアを非表示に保つ
        foreach (var area in MeetingHud.Instance.playerStates)
        {
            if (area.PlayerId != targetPlayerLeft.PlayerId &&
                area.PlayerId != targetPlayerRight.PlayerId &&
                area.gameObject.activeSelf)
            {
                area.gameObject.SetActive(false);
            }
        }

        // プレイヤー位置の維持
        if (leftPlayerArea != null)
            leftPlayerArea.transform.localPosition = new(LEFT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);
        if (rightPlayerArea != null)
            rightPlayerArea.transform.localPosition = new(RIGHT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);

        UpdateEyeRotation();
    }
    #endregion

    public void OnWrapUp(WrapUpEventData data)
    {
        if (BalancingAbility == this && isDoubleExile)
        {
            if (AmongUsClient.Instance.AmHost)
                RpcApplyAdditionalExile(MeetingStartEvent.MeetingCount, rightCandidateId);
            if (additionalExileController != null)
                GameObject.Destroy(additionalExileController.gameObject);
            // Destroy はフレーム末尾まで遅延するため、追加演出の識別は次の会議まで保持する。
        }

        if (BalancingAbility == this)
        {
            ClearAndReload();
        }
    }
    [CustomRPC(HostOnly = true)]
    public static void RpcApplyAdditionalExile(int meeting, byte candidateId)
    {
        if (meeting != MeetingStartEvent.MeetingCount || pendingAdditionalExile != (meeting, candidateId)) return;
        pendingAdditionalExile = null;
        if (GameData.Instance == null) return;
        var candidate = GameData.Instance.GetPlayerById(candidateId);
        if (candidate != null && !candidate.Disconnected && !candidate.IsDead && candidate.Object != null)
        {
            ((ExPlayerControl)candidate.Object).CustomDeath(CustomDeathType.Exile);
            if (candidate.IsDead)
                AdditionalMeetingExileEvent.Instance.Awake(new WrapUpEventData(candidate));
        }
    }

    public void OnVotingComplete(VotingCompleteEventData data)
    {
        if (BalancingAbility != this || pendingWrapUp != null) return;

        // 確定済みの追放は、発動者の能力が解除された後も最後まで処理する。
        pendingWrapUp = WrapUpEvent.Instance.AddListener(OnWrapUp);

        isDoubleExile = data.IsTie && !data.WasOverruled;
        // 候補脱落はホストが空の投票結果で通知する。表示は各端末の切断検知に依存させない。
        bool endedByCandidateLoss = !data.WasOverruled && !data.IsTie && (data.States == null || data.States.Length == 0);
        isNoPlayerToExile = endedByCandidateLoss && data.Exiled == null;
        isOnePlayerDead = endedByCandidateLoss && data.Exiled != null;
        if (isDoubleExile)
        {
            pendingAdditionalExile = (MeetingStartEvent.MeetingCount, rightCandidateId);
        }
        else if (endedByCandidateLoss)
        {
            isPlayerStatusHandled = true;
        }
    }
    public void OnMeetingStart()
    {
        ClearAndReload();
        if (!Player.AmOwner) return;
        limitText = GameObject.Instantiate(FastDestroyableSingleton<HudManager>.Instance.KillButton.cooldownTimerText, MeetingHud.Instance.transform);
        limitText.text = ModTranslation.GetString("BalancerLimitText", Count);
        limitText.enableWordWrapping = false;
        limitText.transform.localScale = Vector3.one * 0.5f;
        limitText.transform.localPosition = new(-3.58f, 2.27f, -10);
        limitText.alignment = TMPro.TextAlignmentOptions.Left;
    }

    public void OnMeetingClosed()
    {
        // 会議終了時の処理
        if (limitText != null)
            GameObject.Destroy(limitText.gameObject);
        limitText = null;
    }
    [CustomRPC]
    public static void RpcRequestStartAbility(int meeting, PlayerControl requester, PlayerControl player1, PlayerControl player2, ulong abilityId)
    {
        if (!AmongUsClient.Instance.AmHost || meeting != MeetingStartEvent.MeetingCount || BalancingAbility != null) return;
        ExPlayerControl source = requester;
        if (source?.GetAbility(abilityId) is not BalancerAbility ability || !ability.IsValidMeetingState() ||
            ability.isAbilityUsed || !ability.HasCount || IsUnavailable(source.Player) ||
            IsUnavailable(player1) || IsUnavailable(player2) || player1.PlayerId == player2.PlayerId) return;

        RpcStartAbility(meeting, source, player1.PlayerId, player2.PlayerId, abilityId, ability.Count - 1);
    }

    [CustomRPC(HostOnly = true)]
    public static void RpcStartAbility(int meeting, ExPlayerControl source, byte leftId, byte rightId, ulong abilityId, int remainingCount)
    {
        if (meeting != MeetingStartEvent.MeetingCount || MeetingHud.Instance == null || BalancingAbility != null ||
            source?.GetAbility(abilityId) is not BalancerAbility ability || ability.isAbilityUsed) return;

        ability.Count = remainingCount;
        ability.isAbilityUsed = true;
        ability.StartAbility(leftId, rightId);
    }

    private void StartAbility(byte leftId, byte rightId)
    {
        // 基本設定
        leftCandidateId = leftId;
        rightCandidateId = rightId;
        targetPlayerLeft = ExPlayerControl.ById(leftId);
        targetPlayerRight = ExPlayerControl.ById(rightId);
        BalancingAbility = this;
        currentMeetingHud = MeetingHud.Instance;
        SaveNormalMeeting(currentMeetingHud);

        PleaseVoteAnimIndex = 0;
        MeetingHud.Instance.SkipVoteButton.gameObject.SetActive(false);

        // 天秤会議の開始処理
        CurrentState = BalancerState.Animation_Chain;
        MeetingHud.Instance.ClearVote(PlayerControl.LocalPlayer.PlayerId, true);
        foreach (PlayerVoteArea area in MeetingHud.Instance.playerStates)
        {
            area.UnsetVote();
        }

        if (IsUnavailable(targetPlayerLeft) || IsUnavailable(targetPlayerRight)) return;

        // プレイヤー配置の設定
        SetupPlayerAreas();

        // 会議HUDを一時的に非表示
        SetActiveMeetingHud(false);

        // アニメーションオブジェクトの初期化
        InitializeAnimationObjects();

        // 効果音再生
        PlayChainSound();
    }

    private void SaveNormalMeeting(MeetingHud hud)
    {
        meetingLayout.Clear();
        void Save(Transform item)
        {
            if (item != null) meetingLayout.Add((item, item.localPosition, item.gameObject.activeSelf));
        }
        foreach (var area in hud.playerStates) Save(area.transform);
        Save(hud.TitleText.transform);
        Save(hud.SkipVoteButton.transform);
        if (hud.SkippedVoting != null) Save(hud.SkippedVoting.transform);
        Save(hud.TimerText.transform);
        Save(hud.ProceedButton.transform);
        Save(hud.transform.FindChild("MeetingContents/PhoneUI/baseGlass"));
        normalDiscussionTimer = hud.discussionTimer;
        normalMeetingState = hud.state;
        normalTitle = hud.TitleText.text;
        normalTitleScale = hud.TitleText.transform.localScale;
        normalTitleTranslation = hud.TitleText.GetComponent<TextTranslatorTMP>().enabled;
    }

    private void RestoreNormalVoting(MeetingHud hud)
    {
        hud.ClearVote(PlayerControl.LocalPlayer.PlayerId, true);
        foreach (var area in hud.playerStates)
            if (!area.AmDead) area.UnsetVote();

        foreach (var (item, position, active) in meetingLayout)
        {
            if (item == null) continue;
            item.localPosition = position;
            item.gameObject.SetActive(active);
        }
        hud.TitleText.transform.localScale = normalTitleScale;
        hud.TitleText.text = normalTitle;
        hud.TitleText.GetComponent<TextTranslatorTMP>().enabled = normalTitleTranslation;
        hud.discussionTimer = normalDiscussionTimer;
        hud.state = normalMeetingState == MeetingHud.MeetingStates.Voted ? MeetingHud.MeetingStates.NotVoted : normalMeetingState;
        if (MeetingPagingManager.IsPagingEnabled) MeetingPagingManager.UpdatePlayerVoteAreas();
    }

    private void SetupPlayerAreas()
    {
        foreach (PlayerVoteArea area in MeetingHud.Instance.playerStates)
        {
            if (area.PlayerId == targetPlayerLeft.PlayerId)
            {
                area.transform.localPosition = new(999, 999, 999);
                leftPlayerArea = area;
            }
            else if (area.PlayerId == targetPlayerRight.PlayerId)
            {
                area.transform.localPosition = new(999, 999, 999);
                rightPlayerArea = area;
            }
            else
            {
                area.gameObject.SetActive(false);
            }
        }
    }

    private void InitializeAnimationObjects()
    {
        // 背景オブジェクトの作成
        CreateBackgroundObjects();

        // スプライト初期化
        InitializeChainSprites();

        // 目のオブジェクトの作成
        CreateEyeObjects();

        // 鎖のオブジェクトの作成
        CreateChainObjects();

        // テキスト作成
        CreateTexts();
    }

    private void CreateBackgroundObjects()
    {
        BackObject = new GameObject("BackObject").AddComponent<SpriteRenderer>();
        BackObject.transform.parent = MeetingHud.Instance.transform;
        BackObject.gameObject.layer = 5;
        BackObject.transform.localPosition = new(0, 0, -11);
        BackObject.transform.localScale = new(2f, 2f, 2f);

        BackPictureObject = new GameObject("BackPictureObject").AddComponent<SpriteRenderer>();
        BackPictureObject.transform.parent = MeetingHud.Instance.transform;
        BackPictureObject.gameObject.layer = 5;
        BackPictureObject.transform.localPosition = new(0, 0, -0.1f);
        BackPictureObject.transform.localScale = Vector3.one * 1.65f;
        BackPictureObject.enabled = false;
        BackPictureObject.sprite = AssetManager.GetAsset<Sprite>("BalancerMeetingBack.png");
    }

    private void InitializeChainSprites()
    {
        chainSprites.Clear();
        animIndex = 0;
        Sprite emptySprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.zero);

        for (int i = 0; i < CHAIN_SPRITE_COUNT; i++)
        {
            var sprite = AssetManager.GetAsset<Sprite>($"average_anim_chain_0{i + 17}.png");
            chainSprites.Add(sprite ?? emptySprite);
        }
    }

    private void CreateEyeObjects()
    {
        eyeBackRender = new GameObject("EyeBackRender").AddComponent<SpriteRenderer>();
        eyeBackRender.sprite = AssetManager.GetAsset<Sprite>("BalancerEye-of-horus_parts.png");
        eyeBackRender.enabled = false;
        eyeBackRender.gameObject.layer = 5;
        eyeBackRender.transform.parent = MeetingHud.Instance.transform;
        eyeBackRender.transform.localScale = new(1.7f, 1.7f, 1.7f);
        eyeBackRender.transform.localPosition = new(0, 0, -30f);

        eyeRender = new GameObject("EyeRender").AddComponent<SpriteRenderer>();
        eyeRender.sprite = AssetManager.GetAsset<Sprite>("BalancerEye-of-horus.png");
        eyeRender.enabled = false;
        eyeRender.gameObject.layer = 5;
        eyeRender.transform.parent = MeetingHud.Instance.transform;
        eyeRender.transform.localScale = new(1.7f, 1.7f, 1.7f);
        eyeRender.transform.localPosition = new(0, 0.25f, -30f);
    }

    private void CreateChainObjects()
    {
        ChainObjects = new();

        for (int i = 0; i < CHAIN_OBJECT_COUNT; i++)
        {
            ChainObjects.Add((CreateChainRenderer(UnityEngine.Random.Range(1.8f, -1.7f), UnityEngine.Random.Range(-15f, 15f)), 0f, 0));
        }
        ChainObjects.Add((CreateChainRenderer(0, 0, -12f), 0f, 0));
    }

    private void CreateTexts()
    {
        textUseAbility = CreateText(new(0, 2.1f, -30), ModTranslation.GetString("BalancerAbilityUseText"), 12);
        textUseAbility.enabled = false;
        textPleaseVote = CreateText(new(0, -1f, -30f), ModTranslation.GetString("BalancerVoteText"), 8);
        textPleaseVote.enabled = false;
        textPleaseTimer = CHAIN_DELAY_TIME;
    }

    private void PlayChainSound()
    {
        if (SoundManager.Instance != null)
        {
            AudioClip chainSound = AssetManager.GetAsset<AudioClip>("BalancerChain.mp3", AssetManager.AssetBundleType.Sprite);
            if (chainSound != null)
            {
                SoundManager.Instance.PlaySound(chainSound, false);
            }
        }
    }

    // 鎖のスプライトを作成するヘルパーメソッド
    private SpriteRenderer CreateChainRenderer(float y, float rotation, float z = 7)
    {
        SpriteRenderer renderer = new GameObject("ChainObject").AddComponent<SpriteRenderer>();
        renderer.transform.parent = MeetingHud.Instance.transform;
        renderer.gameObject.layer = 5;
        renderer.transform.localPosition = new(0, y, z);
        renderer.transform.localScale = new(2f, 1.7f, 2f);
        renderer.transform.Rotate(new(0, 0, rotation));
        return renderer;
    }

    // テキストを作成するヘルパーメソッド
    private TextMeshPro CreateText(Vector3 pos, string text, float fontSize)
    {
        TextMeshPro tmp = GameObject.Instantiate(MeetingHud.Instance.TitleText, MeetingHud.Instance.transform);
        tmp.text = text;
        tmp.gameObject.layer = 5;
        tmp.transform.localScale = Vector3.one;
        tmp.transform.localPosition = pos;
        tmp.fontSize = fontSize;
        tmp.fontSizeMax = fontSize;
        tmp.fontSizeMin = fontSize;
        tmp.enableWordWrapping = false;
        tmp.gameObject.SetActive(true);

        // TextTranslatorTMPコンポーネントが存在する場合は破棄
        GameObject.Destroy(tmp.GetComponent<TextTranslatorTMP>());

        return tmp;
    }

    // MeetingHudの表示/非表示を切り替えるヘルパーメソッド
    private void SetActiveMeetingHud(bool active)
    {
        if (MeetingHud.Instance == null) return;

        // 会議HUDの主要コンポーネントを表示/非表示
        if (MeetingHud.Instance.TitleText != null) MeetingHud.Instance.TitleText.gameObject.SetActive(active);
        if (MeetingHud.Instance.SkippedVoting != null) MeetingHud.Instance.SkippedVoting.gameObject.SetActive(active);
    }

    private void UpdateEyeRotation()
    {
        if (eyeBackRender != null)
        {
            rotate -= EYE_ROTATION_SPEED;
            eyeBackRender.transform.localEulerAngles = new(0, 0, rotate);
        }
    }

    private void SetPlayerPositions()
    {
        leftPlayerArea.transform.localPosition = new(LEFT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);
        rightPlayerArea.transform.localPosition = new(RIGHT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);
    }

    private void SlideObjectsLeft()
    {
        Vector3 speed = new(SLIDE_SPEED, 0, 0);
        foreach (var objs in ChainObjects)
        {
            objs.renderer.transform.localPosition -= speed;
        }
        eyeBackRender.transform.localPosition -= speed;
        eyeRender.transform.localPosition -= speed;
        BackObject.transform.localPosition -= speed;
        textPleaseVote.transform.localPosition -= speed;
        textUseAbility.transform.localPosition -= speed;
    }

    private void SetObjectsAlpha(byte alpha)
    {
        if (BackObject != null) BackObject.color = new Color32(255, 255, 255, alpha);
        if (eyeRender != null) eyeRender.color = new Color32(255, 255, 255, alpha);
        if (eyeBackRender != null) eyeBackRender.color = new Color32(255, 255, 255, alpha);
        if (textUseAbility != null) textUseAbility.color = new Color32(255, 255, 255, alpha);
    }

    private void SetOpenAnimationAlpha(byte alpha)
    {
        if (BackPictureObject != null) BackPictureObject.color = new Color32(255, 255, 255, alpha);
        if (textPleaseVote != null) textPleaseVote.color = new Color32(255, 255, 255, alpha);
    }

    private void TransitionToEyeAnimation()
    {
        CurrentState = BalancerState.Animation_Eye;
        animIndex = 0;
        BackObject.sprite = AssetManager.GetAsset<Sprite>("BalancerFlareEffect.png");
        BackObject.color = new Color32(255, 255, 255, 0);
        eyeRender.enabled = true;
        eyeRender.color = new Color32(255, 255, 255, 0);
        eyeBackRender.enabled = true;
        eyeBackRender.color = new Color32(255, 255, 255, 0);
        textUseAbility.enabled = true;
        textUseAbility.color = new Color32(255, 255, 255, 0);
        rotate = 360;
        textPleaseTimer = EYE_WAIT_TIME;
        PleaseVoteAnimIndex = 0;

        // 効果音再生
        AudioClip backSound = AssetManager.GetAsset<AudioClip>("BalancerBacksound.mp3", AssetManager.AssetBundleType.Sprite);
        if (backSound != null && SoundManager.Instance != null)
        {
            SoundManager.Instance.PlaySound(backSound, false);
        }
    }

    private void HandleEyeAnimationPhases()
    {
        if (textPleaseTimer > 0)
        {
            textPleaseTimer -= Time.fixedDeltaTime;
            if (textPleaseTimer <= 0)
            {
                if (textPleaseVote != null)
                {
                    textPleaseVote.enabled = true;
                    textPleaseVote.color = new Color32(255, 255, 255, 0);
                }
            }
        }
        else if (PleaseVoteAnimIndex <= 20)
        {
            PleaseVoteAnimIndex++;
            byte alpha = (byte)Mathf.Min(255, PleaseVoteAnimIndex * 13f);
            if (textPleaseVote != null) textPleaseVote.color = new Color32(255, 255, 255, alpha);

            if (PleaseVoteAnimIndex > 20)
            {
                openTimer = OPEN_WAIT_TIME;
            }
        }
        else
        {
            openTimer -= Time.fixedDeltaTime;
            if (openTimer <= 0)
            {
                TransitionToOpenAnimation();
            }
        }
    }

    private void TransitionToOpenAnimation()
    {
        CurrentState = BalancerState.Animation_Open;
        animIndex = 0;
        BackPictureObject.enabled = true;
        BackPictureObject.color = new Color32(255, 255, 255, 0);
    }

    private void TransitionToWaitVote()
    {
        CurrentState = BalancerState.WaitVote;
        SetActiveMeetingHud(true);

        // UI要素の配置
        MeetingHud.Instance.transform.FindChild("MeetingContents/PhoneUI/baseGlass").transform.localPosition = new(0.012f, 0, 0);
        MeetingHud.Instance.TitleText.GetComponent<TextTranslatorTMP>().enabled = false;
        MeetingHud.Instance.TitleText.transform.localPosition = new(0, 2, -1);
        MeetingHud.Instance.TitleText.transform.localScale = Vector3.one * 2f;
        MeetingHud.Instance.TitleText.text = ModTranslation.GetString(TitleTexts[UnityEngine.Random.Range(0, TitleTexts.Length)]);

        // プレイヤー投票エリアの配置
        leftPlayerArea.transform.localPosition = new(LEFT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);
        rightPlayerArea.transform.localPosition = new(RIGHT_PLAYER_POS_X, PLAYER_POS_Y, PLAYER_POS_Z);

        // タイマー設定
        MeetingHud.Instance.discussionTimer = GetVoteDeadline() - Balancer.BalancerVoteTime;
        MeetingHud.Instance.TimerText.gameObject.SetActive(true);
        MeetingHud.Instance.TimerText.transform.localPosition = new(2.05f, -2, -1);
        MeetingHud.Instance.ProceedButton.transform.localPosition = new(3.5f, -2, -1.05f);
    }

    public void EndBalancing()
    {
        if (BalancingAbility != this || CurrentState != BalancerState.WaitVote || !IsValidMeetingState()) return;
        bool allVoted = MeetingHud.Instance.playerStates.All((PlayerVoteArea ps) => ps.AmDead || ps.DidVote);
        if (!allVoted && !IsVoteTimerExpired()) return;

        List<byte> targetIds = [targetPlayerLeft.PlayerId, targetPlayerRight.PlayerId];
        foreach (PlayerVoteArea area in MeetingHud.Instance.playerStates)
        {
            if (area.AmDead || (area.DidVote && targetIds.Contains(area.VotedForId))) continue;
            if (Balancer.BalancerRandomVoteWhenNoVote)
                area.SetVote(targetIds[UnityEngine.Random.Range(0, targetIds.Count)]);
            else
                area.SetVoteMissed();
        }
        var voteCounts = MeetingHud.Instance.CalculateVotes();
        List<MeetingHud.VoterState> voterStates = new();
        foreach (PlayerVoteArea area in MeetingHud.Instance.playerStates)
        {
            MeetingHud.VoterState vote = new() { VoterId = area.PlayerId, VotedForId = area.VotedForId };
            voterStates.Add(vote);
            if (area.AmDead || !area.DidVote || !targetIds.Contains(area.VotedForId) ||
                !voteCounts.TryGetValue(area.VotedForId, out int baseVotes)) continue;

            var voter = ExPlayerControl.ById(area.PlayerId);
            if (voter?.Data == null || voter.Data.Disconnected || !voter.TryGetAbility<AdditionalVoteAbility>(out var ability)) continue;

            int extraVotes = ability.AdditionalVote();
            voteCounts[area.VotedForId] = baseVotes + extraVotes;
            for (int i = 0; i < extraVotes; i++)
                voterStates.Add(vote);
        }
        var max = voteCounts.MaxPair(out bool tie);
        PlayerControl exiled = null;
        if (!tie)
        {
            exiled = PlayerControl.AllPlayerControls.ToArray().FirstOrDefault(x => x.PlayerId == max.Key);
        }
        NetworkedPlayerInfo exiledInfo = exiled?.Data;
        bool wasOverruled = MeetingHudCheckForEndVotingPatch.TryApplyJudgeOverrule(MeetingHud.Instance, ref exiledInfo, out ushort overruleNonce);
        tie = tie && !wasOverruled;
        if (tie)
        {
            bool leftGuarded = SafecrackerAbility.TryGuardMeetingExile(targetPlayerLeft.Data);
            bool rightGuarded = SafecrackerAbility.TryGuardMeetingExile(targetPlayerRight.Data);
            if (leftGuarded || rightGuarded)
            {
                tie = false;
                exiledInfo = leftGuarded
                    ? (rightGuarded ? null : targetPlayerRight.Data)
                    : targetPlayerLeft.Data;
            }
        }
        else if (SafecrackerAbility.TryGuardMeetingExile(exiledInfo))
        {
            exiledInfo = null;
        }
        MeetingHud.Instance.RpcVotingComplete(voterStates.ToArray(), exiledInfo, tie, wasOverruled, overruleNonce);
    }

    [HarmonyPatch(typeof(ExileController), nameof(ExileController.Begin))]
    public class BalancerDoubleExilePatch
    {
        static bool IsSec;
        private static NetworkedPlayerInfo GetAvailableCandidate(byte playerId)
        {
            var candidate = GameData.Instance.GetPlayerById(playerId);
            return candidate == null || candidate.Disconnected || candidate.Object == null ? null : candidate;
        }
        public static bool Prefix(
            ExileController __instance,
            ref ExileController.InitProperties init)
        {
            if (BalancingAbility == null || !BalancingAbility.isDoubleExile)
                return true;

            __instance.initData = init;

            if (BalancingAbility != null && BalancingAbility.isDoubleExile)
            {
                if (!IsSec)
                {
                    var left = GetAvailableCandidate(BalancingAbility.leftCandidateId);
                    var right = GetAvailableCandidate(BalancingAbility.rightCandidateId);
                    if (right == null)
                    {
                        init = ModHelpers.GenerateExileInitProperties(left, false);
                        return true;
                    }
                    __instance.initData.networkedPlayer = null;
                    ExileController controller = GameObject.Instantiate(__instance, __instance.transform.parent);
                    additionalExileController = controller;
                    IsSec = true;
                    try
                    {
                        controller.Begin(ModHelpers.GenerateExileInitProperties(right, false));
                    }
                    catch
                    {
                        GameObject.Destroy(controller.gameObject);
                        throw;
                    }
                    finally
                    {
                        IsSec = false;
                        ExileController.Instance = __instance;
                    }
                    controller.completeString = string.Empty;

                    controller.Text.gameObject.SetActive(false);
                    controller.Player.UpdateFromEitherPlayerDataOrCache(controller.initData.networkedPlayer, PlayerOutfitType.Default, PlayerMaterial.MaskType.Exile, includePet: false);
                    controller.Player.ToggleName(active: false);
                    SkinViewData skin = ShipStatus.Instance.CosmeticsCache.GetSkin(controller.initData.outfit.SkinId);
                    controller.Player.FixSkinSprite(skin.EjectFrame);
                    // 2人目は本体の Begin を通らないため、カスタム装備の追従先にも追放用の位置を設定する。
                    var cosmetics = controller.Player.cosmetics;
                    cosmetics.hat.transform.localPosition = controller.exileHatPosition;
                    cosmetics.visor.transform.localPosition = controller.exileVisorPosition;
                    AudioClip sound = null;
                    if (controller.EjectSound != null)
                    {
                        sound = new(controller.EjectSound.Pointer);
                    }
                    controller.EjectSound = null;
                    void createlate(int index)
                    {
                        new LateTask(() => { controller.StopAllCoroutines(); controller.StartCoroutine(controller.Animate()); }, 0.025f + index * 0.025f, $"BalancerEjectAnimate_{index}");
                    }
                    new LateTask(() => controller.StartCoroutine(controller.Animate()), 0f, "BalancerEjectAnimateStart");
                    for (int i = 0; i < 23; i++)
                    {
                        createlate(i);
                    }
                    new LateTask(() => { controller.StopAllCoroutines(); controller.EjectSound = sound; controller.StartCoroutine(controller.Animate()); }, 0.6f, "BalancerEjectAnimateFinish");
                    init = ModHelpers.GenerateExileInitProperties(left, false);
                    if (ModHelpers.IsMap(MapNames.Fungle))
                    {
                        ModHelpers.SetActiveAllObject(controller.gameObject.GetChildren(), "RaftAnimation", false);
                        controller.transform.localPosition = new(-3.75f, -0.2f, -60f);
                    }
                    return true;
                }
                return false;
            }
            return true;
        }
        public static void Postfix(ExileController __instance, ExileController.InitProperties init)
        {
            if (BalancingAbility != null)
            {
                if (BalancingAbility.isDoubleExile)
                {
                    __instance.completeString = ModTranslation.GetString("BalancerDoubleExileText");
                }
                else if (BalancingAbility.isNoPlayerToExile)
                {
                    __instance.completeString = ModTranslation.GetString("BalancerNoPlayerText");
                }
                else if (BalancingAbility.isOnePlayerDead)
                {
                    // 片方のプレイヤーが死亡した場合のテキスト
                    __instance.completeString = ModTranslation.GetString("BalancerOnePlayerDeadText");
                }
            }
        }
    }
}

// 天秤会議ボタンクラス
class BalancerMeetingButton : CustomMeetingButtonBase
{
    private BalancerAbility parentAbility;
    private Sprite _sprite;
    public PlayerControl firstSelectedTarget;

    public BalancerMeetingButton(BalancerAbility parent)
    {
        parentAbility = parent;
    }

    public override Sprite Sprite
    {
        get
        {
            if (_sprite == null)
            {
                // アセットマネージャーからスプライトを読み込む
                _sprite = AssetManager.GetAsset<Sprite>("BalancerIcon.png");

                // アセットがない場合はデフォルトスプライトを使用
                if (_sprite == null)
                {
                    _sprite = HudManager.Instance.UseButton.fastUseSettings[ImageNames.PolusAdminButton].Image;
                }
            }
            return _sprite;
        }
    }

    public override bool HasButtonLocalPlayer => true;

    // ボタンがクリック可能かどうか
    public override bool CheckIsAvailable(ExPlayerControl player)
    {
        // 既に能力を使用済みでなく、プレイヤーが生存していれば使用可能
        if (firstSelectedTarget != null)
        {
            // 1人目のターゲットが選択されている場合、そのプレイヤー自身は選択できない
            return firstSelectedTarget.PlayerId != player.PlayerId && player.IsAlive();
        }
        return parentAbility.HasCount && !parentAbility.isAbilityUsed && player.IsAlive();
    }

    // ボタンを表示するかどうか
    public override bool CheckHasButton(ExPlayerControl player)
    {
        // 自分自身にはボタンを表示しない
        if (ExPlayerControl.LocalPlayer.IsDead()) return false;
        if (player.IsDead()) return false;
        if (firstSelectedTarget != null && firstSelectedTarget.PlayerId == player.PlayerId) return false;
        // 現在の会議で既に能力を使用している場合はボタンを表示しない
        if (parentAbility.isAbilityUsed) return false;
        // 既に天秤会議が進行中の場合はボタンを表示しない
        if (BalancerAbility.BalancingAbility != null) return false;
        // 能力使用回数が残っているかどうかをチェック
        return parentAbility.HasCount;
    }

    // ボタンがクリックされた時の処理
    public override void OnClick(ExPlayerControl exPlayer, GameObject button)
    {
        PlayerControl clickedPlayer = exPlayer.Player;

        if (firstSelectedTarget == null)
        {
            // 1人目のターゲットを選択
            firstSelectedTarget = clickedPlayer;
        }
        else
        {
            // 2人目のターゲットを選択し、能力を発動
            BalancerAbility.RpcRequestStartAbility(MeetingStartEvent.MeetingCount, PlayerControl.LocalPlayer, firstSelectedTarget, clickedPlayer, parentAbility.AbilityId);
            firstSelectedTarget = null;
        }
    }
}

