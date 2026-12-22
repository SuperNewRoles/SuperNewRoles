using System.Collections.Generic;
using HarmonyLib;
using Hazel;
using InnerNet;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch]
internal static class LobbyAfk
{
    private enum Message : byte { Sync, Away, Back, Snapshot }
    internal enum Status { Ready, Applying, Away }
    internal enum ButtonState { Hidden, Disabled, Enabled }
    private const float ButtonCooldown = 1f;
    private const float RetryDelay = 2f;
    // PlayerId は退出後に再利用されるため、接続ごとの OwnerId で管理する。
    private static readonly HashSet<int> Away = new();
    private static readonly Dictionary<int, int> LastRequests = new();
    private static GameStartManager lobby;
    private static int hostId = -1;
    private static int revision, sequence;
    private static Message? pending;
    private static float retryAt, retryDelay, availableAt;
    private static int pressedFrame = -1, releaseFrame = -1;

    // 解除要求はホストが受理するまで再送するが、返信待ちで操作を拘束しない。
    private static Status LocalStatus => pending switch
    {
        Message.Away => Status.Applying,
        Message.Back => Status.Ready,
        _ => IsAway ? Status.Away : Status.Ready
    };
    internal static bool InputBlocked => lobby != null &&
        (LocalStatus != Status.Ready || releaseFrame == Time.frameCount);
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
            if (hostId < 0 || AmongUsClient.Instance.HostId != hostId || pending != null ||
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
        LastRequests.Clear();
        hostId = -1;
        revision = 0;
        pending = null;
        availableAt = 0;
        pressedFrame = releaseFrame = -1;
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft)), HarmonyPrefix]
    private static void OnLeft([HarmonyArgument(0)] ClientData data)
    {
        if (lobby == null || data == null) return;
        LastRequests.Remove(data.Id);
        var client = AmongUsClient.Instance;
        if (Away.Remove(data.Id) && client != null && client.AmHost && client.HostId == hostId && PlayerControl.LocalPlayer != null)
            SendSnapshot();
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Update)), HarmonyPostfix]
    private static void UpdateLobby(GameStartManager __instance)
    {
        if (!InLobby || PlayerControl.LocalPlayer == null)
        {
            if (lobby != null) Clear();
            return;
        }
        if (lobby != __instance)
        {
            Clear();
            lobby = __instance;
        }

        var client = AmongUsClient.Instance;
        if (hostId != client.HostId) ChangeHost(client);
        if (pending != null && Time.unscaledTime >= retryAt) SendRequest();
        if (LocalStatus != Status.Ready && pressedFrame != Time.frameCount && HasReturnInput())
        {
            releaseFrame = Time.frameCount;
            Request(Message.Back);
        }
        LobbyAfkView.Update(lobby, Away, CurrentButton, LocalStatus);
    }

    private static void ChangeHost(AmongUsClient client)
    {
        bool migrating = hostId >= 0;
        hostId = client.HostId;
        revision = 0;
        LastRequests.Clear();
        if (!client.AmHost)
        {
            Request(pending ?? (IsAway ? Message.Away : Message.Sync));
            return;
        }

        // 旧ホストからの一覧に退出者が残っていても開始を妨げない。
        Away.RemoveWhere(id => client.GetClient(id) == null);
        if (pending is Message.Away or Message.Back)
            Apply(client.ClientId, pending.Value);
        pending = null;
        if (migrating || Away.Count > 0) SendSnapshot();
    }

    private static bool HasReturnInput() => Input.anyKeyDown ||
        (ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick &&
         ConsoleJoystick.player?.GetAnyButtonDown() == true);

    internal static void Click()
    {
        if (!InLobby || CurrentButton != ButtonState.Enabled) return;
        pressedFrame = Time.frameCount;
        Request(Message.Away);
    }

    private static void Request(Message message)
    {
        var client = AmongUsClient.Instance;
        if (message == Message.Back) availableAt = Time.unscaledTime + ButtonCooldown;
        if (client.AmHost)
        {
            Apply(client.ClientId, message);
            SendSnapshot();
            return;
        }
        pending = message;
        sequence++;
        retryDelay = RetryDelay;
        SendRequest();
    }

    private static void SendRequest()
    {
        retryAt = Time.unscaledTime + retryDelay;
        // 初期同期に応答しない旧版ホストに対する問い合わせ頻度を抑える。
        if (pending == Message.Sync) retryDelay = Mathf.Min(retryDelay * 2, 30f);
        if (hostId < 0) return;
        var client = AmongUsClient.Instance;
        var writer = client.StartRpcImmediately(PlayerControl.LocalPlayer.NetId,
            CustomRPCManager.SNRLobbyAfkRpc, SendOption.Reliable, hostId);
        writer.Write((byte)pending.Value);
        writer.Write(sequence);
        client.FinishRpcImmediately(writer);
    }

    private static bool Apply(int owner, Message message)
    {
        // ホストがカウントダウンを開始した後の離席申請は却下する。
        if (message == Message.Away && Idle) return Away.Add(owner);
        if (message == Message.Back) return Away.Remove(owner);
        return false;
    }

    private static void SendSnapshot(int owner = -1, int ack = 0, bool broadcast = true)
    {
        var client = AmongUsClient.Instance;
        var writer = client.StartRpcImmediately(PlayerControl.LocalPlayer.NetId,
            CustomRPCManager.SNRLobbyAfkRpc, SendOption.Reliable, broadcast ? -1 : owner);
        writer.Write((byte)Message.Snapshot);
        writer.Write(++revision);
        writer.Write(owner);
        writer.Write(ack);
        foreach (int id in Away) writer.Write(id);
        client.FinishRpcImmediately(writer);
    }

    internal static void Receive(PlayerControl sender, MessageReader reader)
    {
        if (!InLobby || lobby == null || sender == null || PlayerControl.LocalPlayer == null ||
            reader.BytesRemaining < 5) return;
        var client = AmongUsClient.Instance;
        int owner = sender.OwnerId;
        if (client.GetClient(owner)?.Character != sender || client.HostId != hostId) return;
        var message = (Message)reader.ReadByte();
        int serial = reader.ReadInt32();
        if (client.AmHost)
        {
            if (reader.BytesRemaining == 0 && message is Message.Sync or Message.Away or Message.Back)
                ReceiveRequest(owner, message, serial);
        }
        else if (message == Message.Snapshot && owner == hostId)
            ReceiveSnapshot(reader, serial, client.ClientId);
    }

    private static void ReceiveRequest(int owner, Message message, int serial)
    {
        bool changed = false;
        if (!LastRequests.TryGetValue(owner, out int previous) || serial > previous)
        {
            LastRequests[owner] = serial;
            changed = Apply(owner, message);
        }
        SendSnapshot(owner, serial, broadcast: changed);
    }

    private static void ReceiveSnapshot(MessageReader reader, int serial, int localId)
    {
        if (reader.BytesRemaining < 8 || reader.BytesRemaining % 4 != 0) return;
        // 他人の新しい一覧が先に届いても、自分の要求への応答は有効。
        int recipient = reader.ReadInt32();
        int ack = reader.ReadInt32();
        if (recipient == localId && ack == sequence) pending = null;
        if (serial <= revision) return;
        revision = serial;
        Away.Clear();
        while (reader.BytesRemaining > 0) Away.Add(reader.ReadInt32());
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
