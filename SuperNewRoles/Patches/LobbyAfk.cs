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
    // PlayerId は退出後に再利用されるため、接続ごとの OwnerId で管理する。
    private static readonly HashSet<int> Away = new();
    private static readonly Dictionary<int, int> LastRequests = new();
    private static GameStartManager lobby;
    private static int hostId = -1;
    private static int revision, sequence;
    private static Message? pending;
    private static float retryAt, availableAt;
    private static int pressedFrame, releaseFrame = -1;

    internal static bool InputBlocked => lobby != null &&
        (pending is Message.Away or Message.Back || IsAway || releaseFrame == Time.frameCount);
    internal static bool BlocksStart => lobby != null && (Away.Count != 0 || InputBlocked);
    private static bool IsAway => PlayerControl.LocalPlayer != null && Away.Contains(PlayerControl.LocalPlayer.OwnerId);
    private static bool Idle => lobby != null && lobby.startState == GameStartManager.StartingStates.NotStarting;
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
        releaseFrame = -1;
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft)), HarmonyPrefix]
    private static void OnLeft([HarmonyArgument(0)] ClientData data)
    {
        if (lobby == null || data == null) return;
        LastRequests.Remove(data.Id);
        if (Away.Remove(data.Id) && AmongUsClient.Instance.AmHost && PlayerControl.LocalPlayer != null)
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
        if (hostId != client.HostId)
        {
            hostId = client.HostId;
            revision = 0;
            LastRequests.Clear();
            if (client.AmHost)
            {
                if (pending is Message.Away or Message.Back) Apply(client.ClientId, pending.Value);
                pending = null;
                if (Away.Count > 0) SendSnapshot();
            }
            else Request(pending ?? (IsAway ? Message.Away : Message.Sync));
        }
        if (pending != null && Time.unscaledTime >= retryAt) SendRequest();
        if ((IsAway || pending == Message.Away) && pending != Message.Back &&
            pressedFrame != Time.frameCount && HasReturnInput())
        {
            releaseFrame = Time.frameCount;
            Request(Message.Back);
        }
        LobbyAfkView.Update(lobby, Away, Idle && pending == null && !InputBlocked &&
            Time.unscaledTime >= availableAt, IsAway, pending == Message.Away);
    }

    private static bool HasReturnInput() => Input.anyKeyDown ||
        (ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick &&
         ConsoleJoystick.player?.GetAnyButtonDown() == true);

    internal static void Click()
    {
        if (!InLobby || !Idle || pending != null || InputBlocked || Time.unscaledTime < availableAt ||
            !LobbyAfkView.CanUseButton()) return;
        pressedFrame = Time.frameCount;
        Request(Message.Away);
    }

    private static void Request(Message message)
    {
        var client = AmongUsClient.Instance;
        if (client.AmHost)
        {
            Apply(client.ClientId, message);
            if (message == Message.Back) availableAt = Time.unscaledTime + 1f;
            SendSnapshot();
            return;
        }
        pending = message;
        sequence++;
        SendRequest();
    }

    private static void SendRequest()
    {
        retryAt = Time.unscaledTime + 2f;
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
            if (message is not (Message.Sync or Message.Away or Message.Back) || reader.BytesRemaining != 0) return;
            bool changed = false;
            if (!LastRequests.TryGetValue(owner, out int previous) || serial > previous)
            {
                LastRequests[owner] = serial;
                changed = Apply(owner, message);
            }
            SendSnapshot(owner, serial, changed);
            return;
        }

        if (message != Message.Snapshot || owner != hostId || serial <= revision ||
            reader.BytesRemaining < 8 || reader.BytesRemaining % 4 != 0) return;
        revision = serial;
        int recipient = reader.ReadInt32();
        int ack = reader.ReadInt32();
        if (recipient == client.ClientId && ack == sequence)
        {
            if (pending == Message.Back) availableAt = Time.unscaledTime + 1f;
            pending = null;
        }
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
