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
    private static bool invalidPaste;
    internal static bool Configured => ValidUrl(ConfigRoles.DiscordWebhookUrl.Value);
    internal static bool CanEnable => !invalidPaste && Configured;
    internal static string PasteLabel => invalidPaste ? "ClientOptions.InvalidWebhook" :
        Configured ? "ClientOptions.ReplaceWebhook" : "ClientOptions.PasteWebhook";

    internal static bool ValidUrl(string url) => url != null && url.Length <= 512 &&
        Regex.IsMatch(url, @"\Ahttps://discord\.com/api/webhooks/[0-9]+/[a-zA-Z0-9_-]+\z");

    internal static void SetUrl(string clipboard)
    {
        string url = clipboard?.Trim();
        // 貼り替え失敗時も以前の送信先には投稿しない。
        ConfigRoles.SendDiscordResults.Value = false;
        invalidPaste = !ValidUrl(url);
        if (invalidPaste) return;
        ConfigRoles.DiscordWebhookUrl.Value = url;
    }

    internal static void ClearUrl()
    {
        invalidPaste = false;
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
            if (url == null || result == null || result.IsHaison || AdditionalTempData.playerRoles.Count == 0) return;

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
                string status = Plain(Translate("FinalStatus." + p.Status));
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

    private static string Translate(string key) =>
        ModTranslation.TryGetString(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : key;

    private static string History<T>(List<T> history, T current) where T : struct, Enum
    {
        if (history == null || history.Count == 0) history = new() { current };
        if (history.All(id => id.Equals(default(T)))) return "";
        return string.Join(" → ", history.Select(id => id.Equals(default(T)) ? "−" : RoleLabel(id)));
    }

    internal static string ModifierHistory(List<ModifierRoleId> history, ModifierRoleId current,
        Func<ModifierRoleId, string> label)
    {
        if (history == null || history.Count == 0) history = new() { current };
        if (history.All(id => id == ModifierRoleId.None)) return "";
        var states = history.Select(id => id == ModifierRoleId.None ? "−" :
            string.Concat(id.ToString().Split(", ").Select(key => label(Enum.Parse<ModifierRoleId>(key)))));
        return history.Count == 1 ? states.First() : $"({string.Join(" → ", states)})";
    }

    // 過去の役職や切断者でも、現在のプレイヤー状態を参照せずに表示する。
    internal static string ModifierSymbol(ModifierRoleId id) => id switch
    {
        ModifierRoleId.ModifierGuesser => "⊕",
        ModifierRoleId.Lovers => "♥",
        ModifierRoleId.RulerModifier => "†",
        ModifierRoleId.JumboModifier => "Ⓙ",
        ModifierRoleId.ModifierSpelunker => "⚠",
        ModifierRoleId.ModifierHawk => "Φ",
        ModifierRoleId.ModifierHauntedWolf => "狼",
        _ => null
    };

    private static string RoleLabel<T>(T id, Color? overrideColor = null) where T : struct, Enum
    {
        Color color = id switch
        {
            RoleId r when CustomRoleManager.TryGetRoleById(r, out var role) => role.RoleColor,
            GhostRoleId g when CustomRoleManager.TryGetGhostRoleById(g, out var ghost) => ghost.RoleColor,
            ModifierRoleId m when CustomRoleManager.TryGetModifierById(m, out var modifier) => modifier.RoleColor,
            _ => Color.white
        };
        var label = id is ModifierRoleId modifierId ? ModifierSymbol(modifierId) : null;
        label ??= Plain(Translate(id.ToString() == "ModifierMadmate" ? "Madmate" : id.ToString()));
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
            using var payload = Payload(message, png);
            using var response = await Client.Value.PostAsync(url + "?wait=true", payload);
            if (!response.IsSuccessStatusCode)
                Logger.Warning($"Discord result HTTP {(int)response.StatusCode}", "Discord");
        }
        catch (Exception ex)
        {
            // Exception messages may contain the webhook token.
            Logger.Warning($"Discord result failed ({ex.GetType().Name})", "Discord");
        }
    }
}
