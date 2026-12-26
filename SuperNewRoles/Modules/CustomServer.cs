using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;

namespace SuperNewRoles.Modules;

public static class CustomServer
{
    private const int HttpsProbeSampleCount = 3;
    private const int AdditionalProbeCount = 2;
    private const int UnstableSpreadMs = 100;
    private const int HttpsProbeTimeoutSeconds = 3;
    private const string HttpHeadMethod = "HEAD";
    private const string HttpGetMethod = "GET";
    private const int TokyoPreferenceMs = 50;
    private enum StartupSelection { Inactive, Queued, Measuring }
    private static StartupSelection selection;

    public static IRegionInfo[] defaultRegions;
    private static readonly string OldSNRJP_ServerName = "<size=150%><color=#ffa500>Super</color><color=#ff0000>New</color><color=#00ff00>Roles</color></size>\n<align=\"center\">Tokyo</align>";
    private static readonly string OldSNRJP_ServerNameNormalized = NormalizeRegionName(OldSNRJP_ServerName);
    private const string LegacySNRHost = "cs.supernewroles.com";
    public static string SNRJP_ServerName => "<size=150%><color=#ffa500>Super</color><color=#ff0000>New</color><color=#00ff00>Roles</color></size>\n<align=\"center\">Tokyo (JP)</align>";
    public static string SNRUSEast_ServerName => "<size=150%><color=#ffa500>Super</color><color=#ff0000>New</color><color=#00ff00>Roles</color></size>\n<align=\"center\">USEast</align>";
    public static IRegionInfo SNRRegionJP { get; private set; }
    public static IRegionInfo SNRRegionUSEast { get; private set; }

    internal enum RegionChoice { Fallback, Tokyo, UsEast }

    // UTC+9 だけでは韓国なども含むため、端末のタイムゾーンIDで区別する。
    internal static bool IsJapanTimeZone(string id) =>
        id is "Tokyo Standard Time" or "Asia/Tokyo" or "Japan";

    internal static RegionChoice ChooseRegion(double? tokyoMs, double? usEastMs, bool preferTokyo = false)
    {
        if (!tokyoMs.HasValue) return usEastMs.HasValue ? RegionChoice.UsEast : RegionChoice.Fallback;
        if (preferTokyo || !usEastMs.HasValue) return RegionChoice.Tokyo;
        return tokyoMs.Value - usEastMs.Value <= TokyoPreferenceMs ? RegionChoice.Tokyo : RegionChoice.UsEast;
    }

    [HarmonyPatch]
    private static class CancelStartupSelectionPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            // RegionMenu・ServerDropdown・おすすめ切替・招待URLに共通。同じ地域の選び直しも含む。
            yield return AccessTools.Method(typeof(ServerManager), nameof(ServerManager.SetRegion), new[] { typeof(IRegionInfo) });
            // 接続処理の開始時点では GameState がまだ NotJoined の場合がある。
            yield return AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.CoCreateOnlineGame));
            yield return AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlinePublicGame));
            yield return AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlineGameFromListing));
            yield return AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlineGameFromCode));
            yield return AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlineGameDirect));
        }

        private static void Prefix(MethodBase __originalMethod)
        {
            if (selection == StartupSelection.Inactive) return;
            selection = StartupSelection.Inactive;
            Logger.Info($"Cancelled startup region selection: {__originalMethod.Name}.", "CustomServer");
        }
    }

    private sealed class HttpsProbeResult
    {
        public string Method = string.Empty;
        public bool Success;
        public bool TimedOut;
        public int RttMs;
        public long ResponseCode;
        public string Error = string.Empty;
        public string Note = string.Empty;
    }

    private static IRegionInfo[] GetSNRRegions()
    {
        return new IRegionInfo[] { SNRRegionJP, SNRRegionUSEast }
            .Where(x => x != null)
            .ToArray();
    }

    private static bool HasValidCurrentRegion(ServerManager serverManager)
    {
        // AddOrUpdateRegion 後は同じリージョンでも参照が異なる。バニラの SaveServers と同じ名前で照合する。
        return IsRegisteredRegion(serverManager.CurrentRegion?.Name,
            serverManager.AvailableRegions.Select(region => region?.Name));
    }

    internal static bool IsRegisteredRegion(string currentName, IEnumerable<string> names) =>
        !string.IsNullOrWhiteSpace(currentName) && names.Contains(currentName, StringComparer.Ordinal);

    private static bool IsLegacyTokyoRegion(IRegionInfo region)
    {
        if (region == null)
            return false;

        if (string.Equals(NormalizeRegionName(region.Name), OldSNRJP_ServerNameNormalized, StringComparison.Ordinal))
            return true;

        if (string.IsNullOrWhiteSpace(region.Name)
            || region.Servers == null)
            return false;

        bool looksLegacyTokyoName = NormalizeRegionName(region.Name).IndexOf("Tokyo</align>", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!looksLegacyTokyoName)
            return false;

        return region.Servers.Any(server =>
            server != null
            && string.Equals(ExtractHost(server.Ip), LegacySNRHost, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeRegionName(string name)
    {
        return (name ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    private static string ExtractHost(string ipOrUrl)
    {
        if (string.IsNullOrWhiteSpace(ipOrUrl))
            return string.Empty;

        string value = ipOrUrl.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri absoluteUri))
            return absoluteUri.Host;

        if (Uri.TryCreate("https://" + value, UriKind.Absolute, out Uri withSchemeUri))
            return withSchemeUri.Host;

        int slashIndex = value.IndexOf('/');
        if (slashIndex >= 0)
            value = value.Substring(0, slashIndex);

        int colonIndex = value.IndexOf(':');
        if (colonIndex >= 0)
            value = value.Substring(0, colonIndex);

        return value;
    }

    private static string BuildProbeUrl(IRegionInfo region)
    {
        if (region?.Servers == null || region.Servers.Length == 0)
            return null;

        ServerInfo server = region.Servers.FirstOrDefault(s => s != null);
        if (server == null)
            return null;

        string host = ExtractHost(server.Ip);
        if (string.IsNullOrWhiteSpace(host))
            host = ExtractHost(region.PingServer);
        if (string.IsNullOrWhiteSpace(host))
            return null;

        if (server.Port == 0 || server.Port == 443)
            return $"https://{host}/";

        return $"https://{host}:{server.Port}/";
    }

    // レート制限中は再試行しない。到達確認だけなら最初の成功で十分。
    internal static bool ShouldStopProbing(long code, bool success, bool reachabilityOnly) =>
        code == 429 || (reachabilityOnly && success);

    internal static bool NeedsAdditionalProbes(bool timedOut, List<int> successfulRtts) =>
        timedOut || (successfulRtts.Count >= 2 && successfulRtts.Max() - successfulRtts.Min() >= UnstableSpreadMs);

    internal static double? GetMedianLatencyMs(List<int> samples)
    {
        if (samples == null || samples.Count == 0)
            return null;

        int[] ordered = samples.OrderBy(x => x).ToArray();
        int mid = ordered.Length / 2;
        if (ordered.Length % 2 == 1)
            return ordered[mid];

        // 2回だけ成功した場合も、50msの境界を判定する前に端数を切り捨てない。
        return ((double)ordered[mid - 1] + ordered[mid]) / 2;
    }

    private static void SelectBestSNRRegionByHttpsLatency(string reason)
    {
        ServerManager serverManager = FastDestroyableSingleton<ServerManager>.Instance;
        if (serverManager == null)
        {
            Logger.Error("ServerManager is null. Skip HTTPS latency-based region selection.", "CustomServer");
            return;
        }

        IRegionInfo[] regions = GetSNRRegions();
        if (regions.Length == 0)
        {
            Logger.Error("No SNR regions available for HTTPS latency-based selection.", "CustomServer");
            return;
        }

        if (AmongUsClient.Instance == null)
        {
            Logger.Warning($"AmongUsClient is null. Cannot run HTTPS latency selection ({reason}).", "CustomServer");
            ApplyFailedLatencyFallback(serverManager, regions, reason);
            return;
        }

        selection = StartupSelection.Measuring;
        Logger.Info($"Start HTTPS latency-based SNR region selection ({reason}).", "CustomServer");
        AmongUsClient.Instance.StartCoroutine(CoSelectBestSNRRegionByHttpsLatency(serverManager, regions, reason).WrapToIl2Cpp());
    }

    private static IEnumerator CoSelectBestSNRRegionByHttpsLatency(ServerManager serverManager, IRegionInfo[] regions, string reason)
    {
        double? tokyoMs = null;
        double? usEastMs = null;

        try
        {
            if (!CanContinueSelection(serverManager)) yield break;
            bool preferTokyo = IsJapanTimeZone(TimeZoneInfo.Local.Id);
            foreach (IRegionInfo region in regions)
            {
                string probeUrl = BuildProbeUrl(region);
                if (string.IsNullOrWhiteSpace(probeUrl))
                {
                    Logger.Warning($"Skipping region latency probe because probe URL could not be built: {region?.Name}", "CustomServer");
                    continue;
                }

                var samples = new List<int>(HttpsProbeSampleCount + AdditionalProbeCount);
                yield return CoProbeRegion(serverManager, region, probeUrl, preferTokyo, samples);
                if (!CanContinueSelection(serverManager)) yield break;

                double? latency = GetMedianLatencyMs(samples);
                if (!latency.HasValue)
                {
                    Logger.Warning($"HTTPS probe failed for all samples: {region.Name} ({probeUrl})", "CustomServer");
                    continue;
                }

                if (region == SNRRegionJP) tokyoMs = latency;
                else if (region == SNRRegionUSEast) usEastMs = latency;

                Logger.Info($"HTTPS median: region={region.Name} url={probeUrl} median={latency}ms successSamples={samples.Count}",
                    "CustomServer");
                if (preferTokyo && tokyoMs.HasValue) break;
            }

            ApplyStartupSelection(serverManager, regions, reason, tokyoMs, usEastMs, preferTokyo);
        }
        finally
        {
            selection = StartupSelection.Inactive;
        }
    }

    private static bool CanContinueSelection(ServerManager serverManager)
    {
        var client = AmongUsClient.Instance;
        return selection == StartupSelection.Measuring && serverManager != null && client != null &&
            !client.isConnecting && client.GameState == InnerNet.InnerNetClient.GameStates.NotJoined;
    }

    private static IEnumerator CoProbeRegion(ServerManager serverManager, IRegionInfo region, string probeUrl,
        bool reachabilityOnly, List<int> successfulRtts)
    {
        Logger.Info($"HTTPS probe target: {region.Name} -> {probeUrl}", "CustomServer");
        bool timedOut = false;
        int sampleCount = HttpsProbeSampleCount;
        for (int sample = 1; sample <= sampleCount; sample++)
        {
            HttpsProbeResult probeResult = new();
            if (!CanContinueSelection(serverManager)) yield break;
            yield return CoMeasureHttpsProbeWithFallback(serverManager, probeUrl, probeResult);
            if (!CanContinueSelection(serverManager))
                yield break;

            timedOut |= probeResult.TimedOut;
            if (probeResult.Success)
                successfulRtts.Add(probeResult.RttMs);

            string noteText = string.IsNullOrWhiteSpace(probeResult.Note) ? string.Empty : $" note={probeResult.Note}";
            string errorText = string.IsNullOrWhiteSpace(probeResult.Error) ? "-" : probeResult.Error;
            Logger.Info(
                $"HTTPS sample {sample}/{sampleCount}: region={region.Name} method={probeResult.Method} code={probeResult.ResponseCode} success={probeResult.Success} rtt={probeResult.RttMs}ms error={errorText}{noteText}",
                "CustomServer");

            if (ShouldStopProbing(probeResult.ResponseCode, probeResult.Success, reachabilityOnly)) yield break;

            // 最初の3回が終わった時だけ追加を決める。追加分で再び失敗しても延長しない。
            if (sample == HttpsProbeSampleCount && NeedsAdditionalProbes(timedOut, successfulRtts))
            {
                sampleCount += AdditionalProbeCount;
                Logger.Info($"Adding {AdditionalProbeCount} HTTPS probes: {probeUrl} timeout={timedOut} " +
                    $"successfulRtts=[{string.Join(", ", successfulRtts)}]ms", "CustomServer");
            }
        }
    }

    private static void ApplyStartupSelection(ServerManager serverManager, IRegionInfo[] regions, string reason,
        double? tokyoMs, double? usEastMs, bool preferTokyo)
    {
        if (!CanContinueSelection(serverManager))
            return;

        // 自動選択自身の SetRegion はキャンセル対象にしない。
        selection = StartupSelection.Inactive;
        var choice = ChooseRegion(tokyoMs, usEastMs, preferTokyo);
        Logger.Info($"HTTPS selection: Tokyo={FormatLatency(tokyoMs)} USEast={FormatLatency(usEastMs)} " +
            $"preferTokyoByTimeZone={preferTokyo} margin={TokyoPreferenceMs}ms selected={choice}", "CustomServer");
        if (choice == RegionChoice.Fallback)
            ApplyFailedLatencyFallback(serverManager, regions, reason);
        else
            serverManager.SetRegion(choice == RegionChoice.Tokyo ? SNRRegionJP : SNRRegionUSEast);
    }

    private static string FormatLatency(double? ms) => ms.HasValue ? $"{ms.Value}ms" : "N/A";

    private static IEnumerator CoMeasureHttpsProbeWithFallback(ServerManager serverManager, string url, HttpsProbeResult result)
    {
        if (!CanContinueSelection(serverManager)) yield break;
        yield return CoSendHttpsProbe(url, HttpHeadMethod, result);
        // HEAD が成功すれば、中央値を測る場合でもこのサンプルの GET は不要。
        if (!CanContinueSelection(serverManager) ||
            ShouldStopProbing(result.ResponseCode, result.Success, reachabilityOnly: true)) yield break;

        long headCode = result.ResponseCode;
        yield return CoSendHttpsProbe(url, HttpGetMethod, result);
        result.Note = $"fallback_from_head_code={headCode}";
    }

    // ルートにページがない場合の 404 は到達確認に使えるが、障害応答や過負荷は除外する。
    internal static bool IsUsableProbeResponse(long code) =>
        code is >= 200 and < 500 and not (405 or 408 or 429);

    internal static bool IsProbeTimeout(long code, int elapsedMs, string error) =>
        code is 408 or 504 ||
        (code == 0 && (elapsedMs >= HttpsProbeTimeoutSeconds * 1000 ||
            error?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true ||
            error?.Contains("timed out", StringComparison.OrdinalIgnoreCase) == true));

    private static IEnumerator CoSendHttpsProbe(string url, string method, HttpsProbeResult result)
    {
        result.Method = method;
        var request = new UnityWebRequest(url, method);
        try
        {
            if (method == HttpGetMethod) request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = HttpsProbeTimeoutSeconds;
            float startedAt = Time.realtimeSinceStartup;
            yield return request.SendWebRequest();

            result.RttMs = Mathf.Max(0, Mathf.RoundToInt((Time.realtimeSinceStartup - startedAt) * 1000f));
            result.ResponseCode = request.responseCode;
            result.Error = request.error;
            // HEAD がタイムアウトしても、後続の GET 成功でその事実を消さない。
            result.TimedOut |= IsProbeTimeout(result.ResponseCode, result.RttMs, result.Error);
            result.Success = IsUsableProbeResponse(result.ResponseCode) &&
                request.result is UnityWebRequest.Result.Success or UnityWebRequest.Result.ProtocolError;
        }
        finally
        {
            request.Dispose();
        }
    }

    private static void ApplyFailedLatencyFallback(ServerManager serverManager, IRegionInfo[] regions, string reason)
    {
        if (HasValidCurrentRegion(serverManager))
        {
            Logger.Warning($"All HTTPS latency probes failed ({reason}). Keep current region: {serverManager.CurrentRegion.Name}", "CustomServer");
            return;
        }

        IRegionInfo fallbackRegion = regions.FirstOrDefault();
        if (fallbackRegion != null)
        {
            Logger.Warning($"All HTTPS latency probes failed ({reason}). Current region is invalid, fallback to first SNR region: {fallbackRegion.Name}", "CustomServer");
            serverManager.SetRegion(fallbackRegion);
            return;
        }

        Logger.Error($"All HTTPS latency probes failed ({reason}) and no fallback region is available.", "CustomServer");
    }

    public static void UpdateRegions()
    {
        ServerManager serverManager = FastDestroyableSingleton<ServerManager>.Instance;
        SNRRegionJP = new StaticHttpRegionInfo(SNRJP_ServerName, StringNames.NoTranslation,
                "cs.supernewroles.com", new([
                        new("http-1", SNRURLs.SNRCS_JP, 443, false)
                    ])).TryCast<IRegionInfo>();
        SNRRegionUSEast = new StaticHttpRegionInfo(SNRUSEast_ServerName, StringNames.NoTranslation,
                "cs-useast.supernewroles.com", new([
                        new("http-1", SNRURLs.SNRCS_USEast, 443, false)
                    ])).TryCast<IRegionInfo>();
        var regions = new IRegionInfo[2] {
                SNRRegionJP,
                SNRRegionUSEast
            };

        IRegionInfo currentRegion = serverManager.CurrentRegion;
        Logger.Info($"Adding {regions.Length} regions");
        foreach (IRegionInfo region in regions)
        {
            if (region == null)
                Logger.Error("Could not add region", "CustomServer");
            else
            {
                if (currentRegion != null && region.Name.Equals(currentRegion.Name, StringComparison.OrdinalIgnoreCase))
                    currentRegion = region;
                serverManager.AddOrUpdateRegion(region);
            }
        }

        // AU remembers the previous region that was set, so we need to restore it
        if (currentRegion != null)
        {
            Logger.Info("Resetting previous region");
            serverManager.SetRegion(currentRegion);
        }

        // remove legacy Tokyo region(s) and persist immediately
        var filteredRegions = serverManager.AvailableRegions.Where(x => !IsLegacyTokyoRegion(x)).ToArray();
        int removedLegacyTokyoCount = serverManager.AvailableRegions.Length - filteredRegions.Length;
        if (removedLegacyTokyoCount > 0)
        {
            serverManager.AvailableRegions = filteredRegions;
            bool currentRegionAvailable = HasValidCurrentRegion(serverManager);

            if (!currentRegionAvailable)
                serverManager.SetRegion(SNRRegionJP);
            else
                serverManager.SaveServers();

            Logger.Info($"Removed {removedLegacyTokyoCount} legacy SNR Tokyo region(s) and persisted server regions", "CustomServer");
        }

        selection = StartupSelection.Queued;
        Logger.Info("Queued HTTPS latency-based SNR region selection for MainMenu post-login.", "CustomServer");
    }

    [HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.LateUpdate))]
    public static class MainMenuManager_LateUpdate
    {
        public static void Postfix(MainMenuManager __instance)
        {
            if (selection != StartupSelection.Queued)
                return;

            if (FastDestroyableSingleton<EOSManager>.Instance == null || !FastDestroyableSingleton<EOSManager>.Instance.HasFinishedLoginFlow())
                return;

            selection = StartupSelection.Inactive;
            SelectBestSNRRegionByHttpsLatency("MainMenu.LateUpdate: post-login startup selection");
        }
    }
}
