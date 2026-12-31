using System;
using System.Linq;
using HarmonyLib;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;


[HarmonyPatch(typeof(ControllerManager), nameof(ControllerManager.Update))]
class ControllerManagerUpdatePatch
{
    static readonly (int, int)[] resolutions = { (480, 270), (640, 360), (800, 450), (1280, 720), (1600, 900), (1920, 1080) };
    static int resolutionIndex = 0;
    static AudioSource source;

    public static KeyCode[] HaisonKeyCodes = [KeyCode.H, KeyCode.LeftShift, KeyCode.RightShift];
    static KeyCode[] ForceEndMeetingKeyCodes = [KeyCode.M, KeyCode.LeftShift, KeyCode.RightShift];
    static KeyCode[] LogKeyCodes = [KeyCode.S, KeyCode.LeftShift, KeyCode.RightShift];


    public static void Postfix()
    {
        if (LobbyAfk.InputBlocked) return;
        //解像度変更
        if (Input.GetKeyDown(KeyCode.F9))
        {
            resolutionIndex++;
            if (resolutionIndex >= resolutions.Length) resolutionIndex = 0;
            ResolutionManager.SetResolution(resolutions[resolutionIndex].Item1, resolutions[resolutionIndex].Item2, false);
        }

        // その時点までのlogを切り出す
        if (ModHelpers.GetManyKeyDown(LogKeyCodes))
        {
            // TODO: 後で実装
            string via = "KeyCmdVia";
            throw new NotImplementedException("LogKey not supported");
            // LoggerPlus.SaveLog(via, via);
        }
        var client = AmongUsClient.Instance;
        if (client == null || !client.AmHost) return;
        //　ゲーム中
        if (client.GameState == AmongUsClient.GameStates.Started)
        {
            // 廃村
            if (ModHelpers.GetManyKeyDown(HaisonKeyCodes))
            {
                Logger.Info("===================== 廃村 ======================", "End Game");
                EndGamer.RpcHaison();
                ShipStatus.Instance.enabled = false;
            }
            // 会議を強制終了
            if (MeetingHud.Instance != null && ModHelpers.GetManyKeyDown(ForceEndMeetingKeyCodes))
            {
                MeetingHud.Instance.RpcClose();
            }
        }
        // Joined 直後はロビーの生成前の場合がある。Instance で存在確認すると空の GameStartManager が生成される。
        else if (client.GameState == AmongUsClient.GameStates.Joined &&
                 DestroyableSingleton<GameStartManager>.InstanceExists)
        {
            if (Input.GetKeyDown(KeyCode.F7))
            {
                GameStartManager.Instance.ResetStartState();
            }
            else if (Input.GetKeyDown(KeyCode.F8))
            {
                GameStartManager.Instance.countDownTimer = 0;
            }
        }
    }
}


[HarmonyPatch(typeof(KeyboardJoystick), nameof(KeyboardJoystick.Update))]
class Pastepatch
{
    static readonly KeyCode[] PasteKeyCodes = [KeyCode.LeftControl, KeyCode.V];
    static readonly KeyCode[] CutKeyCodes = [KeyCode.LeftControl, KeyCode.X];
    static readonly KeyCode[] CopyKeyCodes = [KeyCode.LeftControl, KeyCode.C];

    static void Postfix()
    {
        if (LobbyAfk.InputBlocked) return;
        // 設定の背後にチャットが開いていてもWebhookの認証情報を貼り付けない。
        if (SuperNewRoles.Modules.ClientOptions.WebhookEditorOpen) return;
        if (FastDestroyableSingleton<HudManager>.Instance.Chat.IsOpenOrOpening)
        {
            if (ModHelpers.GetManyKeyDown(PasteKeyCodes))
            {
                FastDestroyableSingleton<HudManager>.Instance.Chat.freeChatField.textArea.SetText(FastDestroyableSingleton<HudManager>.Instance.Chat.freeChatField.textArea.text + GUIUtility.systemCopyBuffer);
            }
            if (ModHelpers.GetManyKeyDown(CutKeyCodes))
            {
                GUIUtility.systemCopyBuffer = FastDestroyableSingleton<HudManager>.Instance.Chat.freeChatField.textArea.text;
                FastDestroyableSingleton<HudManager>.Instance.Chat.freeChatField.textArea.Clear();
            }
            if (ModHelpers.GetManyKeyDown(CopyKeyCodes))
            {
                GUIUtility.systemCopyBuffer = FastDestroyableSingleton<HudManager>.Instance.Chat.freeChatField.textArea.text;
            }
        }
    }
}
