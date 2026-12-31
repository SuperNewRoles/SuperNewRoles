using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using Xunit;

namespace SuperNewRoles.Tests;

public class DiscordResultTests
{
    [Fact]
    public void EditorMasksTokenAndRejectsInvalidInput()
    {
        Assert.Equal("discord.com/api/webhooks/...6789/********",
            DiscordResultWebhook.MaskedUrl("https://discord.com/api/webhooks/123456789/private_token"));
        Assert.Empty(DiscordResultWebhook.MaskedUrl("some clipboard text"));
        Assert.Empty(DiscordResultWebhook.MaskedUrl(""));
        Assert.False(DiscordResultWebhook.SaveUrl("invalid"));
    }

    [Fact]
    public void SeparatesSharedAndAdditionalWinners()
    {
        Assert.Equal("神 & マグロ & フリーター & オポチュニスト 勝利",
            DiscordResultWebhook.ResultTitle("神\nマグロ", ["フリーター"], "オポチュニスト", "勝利"));
        Assert.Equal("勝者なし", DiscordResultWebhook.ResultTitle("勝者なし", [], "", ""));
    }

    [Fact]
    public void NamesCannotImitateWinnerMarkersOrAddRows()
    {
        Assert.Equal("★A B", DiscordResultWebhook.PlayerName("☆A\r\nB"));
        Assert.Equal("?", DiscordResultWebhook.PlayerName("<color=red></color>"));
    }

    [Fact]
    public void InitialModifiersAreOneStateBeforeInGameChanges()
    {
        const ModifierRoleId guesser = ModifierRoleId.ModifierGuesser;
        const ModifierRoleId pair = guesser | ModifierRoleId.Lovers;
        static string Symbol(ModifierRoleId id) => id == ModifierRoleId.Lovers ? "♥" : "⊕";
        List<ModifierRoleId> history = new();
        ExPlayerControl.RecordModifierChange(history, ModifierRoleId.None, guesser, true);
        ExPlayerControl.RecordModifierChange(history, guesser, pair, true);
        Assert.Equal(pair, Assert.Single(history));
        Assert.Equal("⊕♥", DiscordResultWebhook.ModifierHistory(history, pair, Symbol));

        ExPlayerControl.RecordModifierChange(history, pair, guesser, false);
        ExPlayerControl.RecordModifierChange(history, guesser, pair, false);
        Assert.Equal("(⊕♥ → ⊕ → ⊕♥)", DiscordResultWebhook.ModifierHistory(history, pair, Symbol));
    }

    [Fact]
    public void InitialNonLoversModifiersStayTogetherWhenCupidAddsLovers()
    {
        const ModifierRoleId hawk = ModifierRoleId.ModifierHawk;
        const ModifierRoleId initial = hawk | ModifierRoleId.ModifierGuesser;
        const ModifierRoleId current = initial | ModifierRoleId.Lovers;
        List<ModifierRoleId> history = new();
        ExPlayerControl.RecordModifierChange(history, ModifierRoleId.None, hawk, true);
        ExPlayerControl.RecordModifierChange(history, hawk, initial, true);
        ExPlayerControl.RecordModifierChange(history, initial, current, false);
        Assert.Equal(new[] { initial, current }, history);
        Assert.Equal("(⊕Φ → ⊕♥Φ)", DiscordResultWebhook.ModifierHistory(history, current, id => id switch
        {
            ModifierRoleId.ModifierGuesser => "⊕",
            ModifierRoleId.Lovers => "♥",
            ModifierRoleId.ModifierHawk => "Φ",
            _ => "?"
        }));
    }

    [Fact]
    public void FirstInGameModifierIsDistinctFromAnInitialModifier()
    {
        const ModifierRoleId lovers = ModifierRoleId.Lovers;
        List<ModifierRoleId> history = new();
        ExPlayerControl.RecordModifierChange(history, ModifierRoleId.None, lovers, false);
        ExPlayerControl.RecordModifierChange(history, lovers, lovers, false);
        Assert.Equal("(− → ♥)", DiscordResultWebhook.ModifierHistory(history, lovers, _ => "♥"));
        ExPlayerControl.RecordModifierChange(history, lovers, ModifierRoleId.None, false);
        Assert.Equal("(− → ♥ → −)", DiscordResultWebhook.ModifierHistory(history, ModifierRoleId.None, _ => "♥"));
    }

    [Fact]
    public void ModifierSymbolsPreserveChangesAndRemoval()
    {
        const ModifierRoleId guesser = ModifierRoleId.ModifierGuesser;
        static string Symbol(ModifierRoleId id) => id == ModifierRoleId.Lovers ? "♥" : "⊕";
        const ModifierRoleId pair = guesser | ModifierRoleId.Lovers;
        Assert.Equal("⊕", DiscordResultWebhook.ModifierHistory([], guesser, Symbol));
        Assert.Equal("(⊕ → ⊕♥ → −)", DiscordResultWebhook.ModifierHistory(
            [guesser, pair, ModifierRoleId.None], ModifierRoleId.None, Symbol));
    }

    [Theory]
    [InlineData("https://discord.com/api/webhooks/123/token_1-2", true)]
    [InlineData("https://discord.com.example.org/api/webhooks/123/token", false)]
    [InlineData("http://discord.com/api/webhooks/123/token", false)]
    [InlineData("https://discord.com/api/webhooks/123/token?thread_id=42", false)]
    [InlineData("https://discord.com/api/webhooks/123/..", false)]
    [InlineData("", false)]
    public void ChecksDestination(string url, bool valid) =>
        Assert.Equal(valid, DiscordResultWebhook.ValidUrl(url));

    [Fact]
    public async Task FormatsOneLinePerPlayerAndDisablesMentions()
    {
        string winner = DiscordResultWebhook.Row(true, "A", "<color=red>クルー</color> → 犬", "生存");
        string other = DiscordResultWebhook.Row(false, "B\n☆```@everyone", "神", "追放");
        Assert.Equal("☆ A ｜ クルー → 犬 ｜ 生存", winner);
        Assert.DoesNotContain("☆", other);
        Assert.DoesNotContain("\n", other);
        Assert.DoesNotContain("```", other, System.StringComparison.Ordinal);
        using var payload = DiscordResultWebhook.Payload(winner + "\n" + other);
        using var doc = JsonDocument.Parse(await payload.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
        Assert.Contains(winner, doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void OnlyEnabledHostCanPostOncePerCompletedMatch()
    {
        const string url = "https://discord.com/api/webhooks/123/test";
        foreach (var (host, freePlay, disbanded, endpoint) in new[] { (false,false,false,url), (true,false,false,""),
            (true,true,false,url), (true,false,true,url) })
        {
            DiscordResultWebhook.BeginMatch();
            DiscordResultWebhook.CaptureHost(host, freePlay, disbanded, endpoint);
            DiscordResultWebhook.CaptureHost(true, false, false, url);
            Assert.Null(DiscordResultWebhook.TakeDestination(true, url));
        }
        for (int i = 0; i < 2; i++)
        {
            DiscordResultWebhook.BeginMatch();
            DiscordResultWebhook.CaptureHost(true, false, false, url);
            Assert.Equal(url, DiscordResultWebhook.TakeDestination(true, url));
            Assert.Null(DiscordResultWebhook.TakeDestination(true, url));
        }
        DiscordResultWebhook.BeginMatch();
        DiscordResultWebhook.CaptureHost(true, false, false, url);
        Assert.Null(DiscordResultWebhook.TakeDestination(true, url + "2"));
        DiscordResultWebhook.BeginMatch();
        DiscordResultWebhook.CaptureHost(true, false, false, url);
        Assert.Null(DiscordResultWebhook.TakeDestination(false, url));
    }

    [Fact]
    public async Task SendsOnlyOnePngWithoutTextWhenRendered()
    {
        byte[] bytes = { 137, 80, 78, 71, 13, 10, 26, 10 };
        using var payload = DiscordResultWebhook.Payload("fallback", bytes);
        var file = Assert.Single(Assert.IsType<MultipartFormDataContent>(payload));
        Assert.Equal("image/png", file.Headers.ContentType?.MediaType);
        Assert.Equal("results.png", file.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("files[0]", file.Headers.ContentDisposition?.Name?.Trim('"'));
        Assert.Equal(bytes, await file.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task LongHistoryIsAttachedInFull()
    {
        string message = new string('猫', 1992);
        using var exact = DiscordResultWebhook.Payload(message);
        Assert.IsType<StringContent>(exact);
        using var longer = DiscordResultWebhook.Payload(message + "犬");
        var parts = Assert.IsType<MultipartFormDataContent>(longer);
        Assert.Equal(message + "犬", await parts.Last().ReadAsStringAsync());
    }
}
