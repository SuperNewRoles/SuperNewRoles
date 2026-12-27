using System.Collections.Generic;
using HarmonyLib;
using InnerNet;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch]
internal static class LobbyAfk
{
    internal enum ButtonState { Hidden, Disabled, Enabled }
    private const float ButtonCooldown = 1f;
    // PlayerId は退出後に再利用されるため、接続ごとの OwnerId で管理する。
    private static readonly HashSet<int> Away = new();
    private static GameStartManager lobby;
    private static float availableAt;
    private static int pressedFrame = -1, releaseFrame = -1;

    internal static bool InputBlocked => lobby != null && (IsAway || releaseFrame == Time.frameCount);
    internal static bool BlocksStart => lobby != null && (Away.Count != 0 || InputBlocked);
    private static bool IsAway => PlayerControl.LocalPlayer != null && Away.Contains(PlayerControl.LocalPlayer.OwnerId);
    // ゲストはカウントダウン中も NotStarting のままなので、開始案内の表示も確認する。
    private static bool Idle => lobby != null &&
        lobby.startState == GameStartManager.StartingStates.NotStarting &&
        (AmongUsClient.Instance.AmHost || lobby.GameStartTextParent == null || !lobby.GameStartTextParent.activeSelf);
    private static ButtonState CurrentButton
    {
        get
        {
            if (!Idle) return ButtonState.Hidden;
            if (AmongUsClient.Instance.HostId < 0 ||
                InputBlocked || Time.unscaledTime < availableAt || !LobbyAfkView.CanUseButton())
                return ButtonState.Disabled;
            return ButtonState.Enabled;
        }
    }
    private static bool InLobby => AmongUsClient.Instance != null &&
        AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Joined &&
        AmongUsClient.Instance.NetworkMode is NetworkModes.LocalGame or NetworkModes.OnlineGame;

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.OnDestroy)), HarmonyPrefix]
    private static void OnDestroy(GameStartManager __instance)
    {
        if (lobby == __instance) Clear();
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.HandleDisconnect)), HarmonyPostfix]
    private static void OnDisconnect()
    {
        if (lobby != null) Clear();
    }

    private static void Clear()
    {
        LobbyAfkView.Clear();
        lobby = null;
        Away.Clear();
        availableAt = 0;
        pressedFrame = releaseFrame = -1;
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft)), HarmonyPrefix]
    private static void OnLeft([HarmonyArgument(0)] ClientData data)
    {
        if (data != null) Away.Remove(data.Id);
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Start)), HarmonyPrefix]
    private static void OnStart(GameStartManager __instance)
    {
        Clear();
        lobby = __instance;
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Update)), HarmonyPostfix]
    private static void UpdateLobby(GameStartManager __instance)
    {
        if (!InLobby || PlayerControl.LocalPlayer == null)
        {
            if (lobby != null) Clear();
            return;
        }
        if (lobby != __instance) OnStart(__instance);

        if (IsAway && pressedFrame != Time.frameCount && HasReturnInput())
        {
            ReturnToLobby();
            RpcSetAway(PlayerControl.LocalPlayer.OwnerId, false);
        }
        LobbyAfkView.Update(lobby, Away, CurrentButton, IsAway);
    }

    private static bool HasReturnInput()
    {
        if (Input.anyKeyDown || Input.GetMouseButtonDown(0)) return true;
        // タッチからマウス入力への変換が無効でも、新しいタップで解除できるようにする。
        for (int i = 0; i < Input.touchCount; i++)
            if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
        return ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick &&
            ConsoleJoystick.player?.GetAnyButtonDown() == true;
    }

    internal static void Click()
    {
        if (!InLobby || CurrentButton != ButtonState.Enabled) return;
        pressedFrame = Time.frameCount;
        int owner = PlayerControl.LocalPlayer.OwnerId;
        Away.Add(owner);
        RpcSetAway(owner, true);
    }

    private static void ReturnToLobby()
    {
        Away.Remove(PlayerControl.LocalPlayer.OwnerId);
        releaseFrame = Time.frameCount;
        availableAt = Time.unscaledTime + ButtonCooldown;
    }

    internal static void OnPlayerReady()
    {
        if (InLobby && lobby != null && IsAway)
            RpcSetAway(PlayerControl.LocalPlayer.OwnerId, true);
    }

    [CustomRPC(onlyOtherPlayer: true, RequireSenderAsFirstArgument = true)]
    private static void RpcSetAway(int owner, bool away)
    {
        if (!InLobby || lobby == null || AmongUsClient.Instance.GetClient(owner) == null) return;
        if (!away) Away.Remove(owner);
        else if (AmongUsClient.Instance.AmHost && !Idle)
            RpcRejectAway(owner);
        else Away.Add(owner);
    }

    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    private static void RpcRejectAway(int owner)
    {
        if (!InLobby || lobby == null) return;
        if (IsAway && PlayerControl.LocalPlayer.OwnerId == owner)
            ReturnToLobby();
        else Away.Remove(owner);
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CanMove), MethodType.Getter), HarmonyPostfix]
    private static void CanMove(PlayerControl __instance, ref bool __result)
    {
        if (InputBlocked && __instance.AmOwner) __result = false;
    }

    [HarmonyPatch]
    private static class InputPatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ControllerManager), nameof(ControllerManager.Update));
            yield return AccessTools.Method(typeof(KeyboardJoystick), nameof(KeyboardJoystick.Update));
            yield return AccessTools.Method(typeof(ConsoleJoystick), nameof(ConsoleJoystick.Update));
            yield return AccessTools.Method(typeof(PassiveButtonManager), nameof(PassiveButtonManager.Update));
            yield return AccessTools.Method(typeof(ChatController), nameof(ChatController.Toggle));
        }

        private static bool Prefix() => !InputBlocked;
    }
}
