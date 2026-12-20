using System;
using System.IO;
using System.Threading;
using BepInEx.Configuration;

namespace SuperNewRoles.Modules;

public static class ConfigRoles
{
    public static ConfigEntry<bool> CanUseDataConnection;
    public static ConfigEntry<bool> IsSendAnalytics;
    public static ConfigEntry<bool> IsSendAnalyticsPopupViewd;
    public static ConfigEntry<bool> IsOnboardingViewd;
    public static ConfigEntry<bool> IsMuteLobbyBGM;
    public static ConfigEntry<bool> AutoCopyGameCode;
    public static ConfigEntry<bool> IsModCosmeticsAreNotLoaded;
    public static ConfigEntry<bool> IsNotUsingBlood;
    public static ConfigEntry<bool> IsLightAndDarker;
    public static ConfigEntry<bool> IsVersionErrorView;
    public static ConfigEntry<bool> _isCustomCosmeticsCacheResetRequested;

    public static ConfigEntry<bool> NotifyHostWhenBlockedJoin;
    public static ConfigEntry<bool> SendDiscordResults;
    public static ConfigEntry<string> DiscordWebhookUrl;
    public static ConfigEntry<bool> _isCPUProcessorAffinity;
    public static ConfigEntry<ulong> _ProcessorAffinityMask;

    private static ConfigEntry<bool> _isCompressCosmetics;

    public static bool IsCompressCosmetics { get; private set; }

    public static void SetIsCompressCosmetics(bool value)
    {
        IsCompressCosmetics = value;
        _isCompressCosmetics.Value = value;
    }

    public static void Init()
    {
        InitializeConfig(SuperNewRolesPlugin.Instance.Config, BindEntries,
            message => Logger.Warning(message, "ConfigRoles"));
        IsCompressCosmetics = _isCompressCosmetics.Value;
    }

    internal static void InitializeConfig(ConfigFile config, Action<ConfigFile> bind, Action<string> warn)
    {
        // Bind は既存値を読み込む途中でも自動保存する。登録がすべて完了するまで書き込まない。
        bool autoSave = config.SaveOnConfigSet;
        try
        {
            config.SaveOnConfigSet = false;
            bind(config);
            if (autoSave) SaveInitialConfig(config, warn);
        }
        finally
        {
            config.SaveOnConfigSet = autoSave;
        }
    }

    private static void SaveInitialConfig(ConfigFile config, Action<string> warn)
    {
        // 多重起動時の一時的なファイル競合だけ短時間待つ。保存できなくても設定はメモリ上で使える。
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // 他の端末が先に保存した値を反映する。書き込み途中なら読み込まずに再試行する。
                if (File.Exists(config.ConfigFilePath))
                {
                    using var reader = File.Open(config.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    config.Reload();
                }
                config.Save();
                return;
            }
            catch (IOException ex) when (attempt < 2 && (ex.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn($"Could not save startup settings to {config.ConfigFilePath}. Continuing with in-memory settings. {ex.Message}");
                return;
            }
        }
    }

    private static void BindEntries(ConfigFile config)
    {
        CanUseDataConnection = config.Bind("Default", "CanUseDataConnectionForCosmetics", true, "コスメティックスをデータ通信でダウンロードするかどうか(Download cosmetics over mobile data?)");
        IsSendAnalytics = config.Bind("Default", "IsSendAnalyticsSNR2", true, "アナリティクスを送信するかどうか(Send analytics?)");
        IsSendAnalyticsPopupViewd = config.Bind("Default", "IsSendAnalyticsPopupViewd", false, "アナリティクスのポップアップが表示されたかどうか(Has the analytics popup been viewed?)");
        IsOnboardingViewd = config.Bind("Default", "IsOnboardingViewd", false, "初回起動時のオンボーディングが完了したかどうか(Has the first-launch onboarding been completed?)");
        SendDiscordResults = config.Bind("Discord", "SendResults", false, "ホスト時に試合結果を投稿する");
        DiscordWebhookUrl = config.Bind("Discord", "WebhookUrl", "", "秘密情報です。設定ファイルを共有しないでください。");
        IsMuteLobbyBGM = config.Bind("Custom", "IsMutedLobbyBGM", false, "ロビーBGMをミュートするかどうか(Mute lobby BGM?)");
        AutoCopyGameCode = config.Bind("Custom", "Auto Copy Game Code", true, "ゲームコードを自動でコピーするかどうか(Auto copy game code?)");
        IsModCosmeticsAreNotLoaded = config.Bind("Custom", "IsModCosmeticsAreNotLoaded", false, "カスタムコスメティックを読み込まないかどうか(Do not load custom cosmetics?)");
        IsNotUsingBlood = config.Bind("Custom", "IsNotUsingBlood", false, "血液表現を黒にするかどうか(Make blood expression black?)");
        IsLightAndDarker = config.Bind("Custom", "IsLightAndDarker", true, "明暗を表示するかどうか(Show light and dark indicator?)");
        IsVersionErrorView = config.Bind("Custom", "IsVersionErrorView", true, "同期エラーを表示するかどうか(Show sync errors?)");
        _isCustomCosmeticsCacheResetRequested = config.Bind("Default", "IsCustomCosmeticsCacheResetRequested", false, "カスタムコスメティックのキャッシュを次回起動時にリセットするかどうか(Reset custom cosmetics cache on next launch?)");
        NotifyHostWhenBlockedJoin = config.Bind("Custom", "NotifyHostWhenBlockedJoin", false, "ブロックした人が入室拒否されたときホストへ通知する");
        _isCPUProcessorAffinity = config.Bind("Default", "CPUProcessorAffinity", false, "CPUの割当を変更するかどうか(Change CPU affinity?)");
        _ProcessorAffinityMask = config.Bind("Default", "ProcessorAffinityMask", (ulong)3, "CPUの割当を変更するためのマスク(Mask for changing CPU affinity)");

        _isCompressCosmetics = config.Bind("Default", "CompressCosmetics", true, "コスメティックを圧縮するかどうか(Compress cosmetics?)");
    }
}

