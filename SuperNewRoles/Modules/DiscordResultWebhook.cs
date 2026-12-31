using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Text.Json;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using UnityEngine;

namespace SuperNewRoles.Modules;

internal static class DiscordResultWebhook
{
    private static bool pending;
    private static string destination;
    internal static bool Configured => ValidUrl(ConfigRoles.DiscordWebhookUrl?.Value);

    internal static bool ValidUrl(string url) => url != null && url.Length <= 512 &&
        Regex.IsMatch(url, @"\Ahttps://discord\.com/api/webhooks/[0-9]+/[a-zA-Z0-9_-]+\z");

    internal static string MaskedUrl(string url)
    {
        if (!ValidUrl(url)) return "";
        string id = url.Split('/')[5];
        return "discord.com/api/webhooks/..." + id[Math.Max(0, id.Length - 4)..] + "/********";
    }

    internal static bool SaveUrl(string url)
    {
        if (!ValidUrl(url)) return false;
        if (url == ConfigRoles.DiscordWebhookUrl.Value) return true;
        ConfigRoles.SendDiscordResults.Value = false;
        ConfigRoles.DiscordWebhookUrl.Value = url;
        return true;
    }

    internal static void ClearUrl()
    {
        ConfigRoles.SendDiscordResults.Value = false;
        ConfigRoles.DiscordWebhookUrl.Value = "";
    }

    internal static void BeginMatch()
    {
        pending = true;
        destination = null;
    }

    // リザルト画面の読み込み中にホストが交代しても、終了時のホストだけが送信する。
    internal static void CaptureHost(bool host, bool freePlay, bool disbanded, string enabledUrl)
    {
        if (!pending) return;
        pending = false;
        if (host && !freePlay && !disbanded && ValidUrl(enabledUrl))
            destination = enabledUrl;
    }

    internal static string TakeDestination(bool enabled, string currentUrl)
    {
        string url = destination;
        destination = null;
        return enabled && url == currentUrl ? url : null;
    }

    internal static void OnResult(EndGameCondition result, TMPro.TMP_Text template)
    {
        try
        {
            var url = TakeDestination(ConfigRoles.SendDiscordResults.Value, ConfigRoles.DiscordWebhookUrl.Value);
            if (url == null)
            {
                Logger.Info("Result skipped: no eligible host destination or settings changed", "Discord");
                return;
            }
            if (result == null || result.IsHaison || AdditionalTempData.playerRoles.Count == 0)
            {
                Logger.Warning($"Result skipped: result={result != null}, disbanded={result?.IsHaison}, players={AdditionalTempData.playerRoles.Count}", "Discord");
                return;
            }
            Logger.Info($"Rendering results for {AdditionalTempData.playerRoles.Count} players", "Discord");

            string title = ResultTitle(result.UpperText, result.additionalWinTexts,
                result.IndependentAdditionalWinText, result.winText);
            var message = new StringBuilder(title);
            var rows = new List<DiscordResultImage.Entry>();
            foreach (var p in AdditionalTempData.playerRoles)
            {
                var roles = History(p.RoleHistory, p.RoleId);
                var ghost = History(p.GhostRoleHistory, p.GhostRoleId);
                var modifiers = ModifierHistory(p.ModifierRoleHistory, p.ModifierRoleId, id =>
                    RoleLabel(id, id == ModifierRoleId.Lovers ? p.LoversHeartColor : null));
                if (ghost.Length > 0) roles += $" [{ghost}]";
                if (modifiers.Length > 0) roles += " " + modifiers;
                bool winner = result.winners.Contains((byte)p.PlayerId);
                string status = Plain(ModTranslation.GetString("FinalStatus." + p.Status));
                rows.Add(new(winner, PlayerName(p.PlayerName), roles, status));
                message.Append('\n').Append(Row(winner, p.PlayerName, roles, status));
            }
            byte[] png = null;
            try
            {
                png = DiscordResultImage.Draw(template, title, result.UpperTextColor, rows);
            }
            catch (Exception ex)
            {
                Logger.Warning($"Discord image failed ({ex.GetType().Name}), using text", "Discord");
            }
            _ = SendAsync(url, message.ToString(), png);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to prepare Discord result ({ex.GetType().Name})", "Discord");
        }
    }

    internal static string ResultTitle(string main, IEnumerable<string> extras, string independent, string suffix)
    {
        var winners = new[] { main }.Concat(extras ?? Array.Empty<string>()).Append(independent)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(value => value.Split('\n')).Select(Plain).Where(value => value.Length > 0);
        return (string.Join(" & ", winners) + " " + Plain(suffix)).Trim();
    }

    private static string History<T>(List<T> history, T current) where T : struct, Enum
    {
        if (history == null || history.Count == 0) history = new() { current };
        if (history.All(id => id.Equals(default(T)))) return "";
        return string.Join(" → ", history.Select(id => id.Equals(default(T)) ? "−" : RoleLabel(id)));
    }

    // x & (x - 1) は最下位の立っているビットを1つ消す。
    // None（0）を除き、結果が0になる単独フラグだけを残して、複合値による記号の重複表示を防ぐ。
    private static readonly ModifierRoleId[] ModifierFlags = Enum.GetValues<ModifierRoleId>()
        .Where(id => id != ModifierRoleId.None && ((int)id & ((int)id - 1)) == 0)
        .ToArray();

    internal static string ModifierHistory(List<ModifierRoleId> history, ModifierRoleId current,
        Func<ModifierRoleId, string> label)
    {
        if (history == null || history.Count == 0) history = new() { current };
        if (history.All(id => id == ModifierRoleId.None)) return "";
        string FormatState(ModifierRoleId state) => state == ModifierRoleId.None ? "−" :
            string.Concat(ModifierFlags.Where(flag => (state & flag) != 0).Select(label));
        return history.Count == 1 ? FormatState(history[0]) : $"({string.Join(" → ", history.Select(FormatState))})";
    }

    private static string RoleLabel<T>(T id, Color? overrideColor = null) where T : struct, Enum
    {
        Color color = id switch
        {
            RoleId r when CustomRoleManager.TryGetRoleById(r, out var role) => role.RoleColor,
            GhostRoleId g when CustomRoleManager.TryGetGhostRoleById(g, out var ghost) => ghost.RoleColor,
            ModifierRoleId m when CustomRoleManager.TryGetModifierById(m, out var modifier) => modifier.RoleColor,
            _ => Color.white
        };
        var label = id is ModifierRoleId modifierId ? CustomRoleManager.GetModifierById(modifierId)?.ModifierSymbol : null;
        label ??= Plain(ModTranslation.GetString(id.ToString() == "ModifierMadmate" ? "Madmate" : id.ToString()));
        return $"<color=#{ColorUtility.ToHtmlStringRGB(DiscordResultImage.Readable(overrideColor ?? color))}>{label}</color>";
    }

    private static string Plain(string text) =>
        Regex.Replace(Regex.Replace(text ?? "", "<[^<>]*>", ""), @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]+", " ")
            .Replace('`', '｀').Trim();

    internal static string PlayerName(string name)
    {
        var value = Plain(name).Replace('☆', '★');
        return value.Length == 0 ? "?" : value;
    }

    internal static string Row(bool winner, string name, string roles, string status) =>
        $"{(winner ? "☆" : "　")} {PlayerName(name)} ｜ {Plain(roles)} ｜ {Plain(status)}";

    internal static HttpContent Payload(string message, byte[] png = null)
    {
        if (png is { Length: > 0 })
        {
            var image = new ByteArrayContent(png);
            image.Headers.ContentType = new("image/png");
            return new MultipartFormDataContent { { image, "files[0]", "results.png" } };
        }
        string block = "```\n" + message + "\n```";
        bool attach = block.Length > 2000;
        var json = new StringContent(JsonSerializer.Serialize(new
        {
            content = attach ? "SuperNewRoles" : block,
            allowed_mentions = new { parse = Array.Empty<string>() }
        }), Encoding.UTF8, "application/json");
        if (!attach) return json;
        return new MultipartFormDataContent
        {
            { json, "payload_json" },
            { new StringContent(message, Encoding.UTF8), "files[0]", "results.txt" }
        };
    }

    private static readonly Lazy<HttpClient> Client = new(() =>
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) });

    private static async Task SendAsync(string url, string message, byte[] png)
    {
        try
        {
            Logger.Info(png is { Length: > 0 } ? $"Posting image ({png.Length} bytes)" : "Posting text fallback", "Discord");
            using var payload = Payload(message, png);
            using var response = await Client.Value.PostAsync(url + "?wait=true", payload);
            if (response.IsSuccessStatusCode)
                Logger.Info($"Result posted (HTTP {(int)response.StatusCode})", "Discord");
            else
                Logger.Warning($"Discord result HTTP {(int)response.StatusCode}", "Discord");
        }
        catch (Exception ex)
        {
            // Exception messages may contain the webhook token.
            Logger.Warning($"Discord result failed ({ex.GetType().Name})", "Discord");
        }
    }
}
