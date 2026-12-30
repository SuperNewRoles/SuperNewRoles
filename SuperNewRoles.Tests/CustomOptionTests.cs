using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Patches;
using Xunit;

namespace SuperNewRoles.Tests;

// カスタムオプション（Bool/Int）と親子関係、表示モード、
// 既定値/範囲/イベント通知、MD5 ユーティリティを検証するテスト。
public class CustomOptionTests
{
    [Fact]
    public void LobbySyncIgnoresRepliesFromPreviousSettings()
    {
        var round = new LobbyOptionRound();
        round.Begin(42);
        uint first = round.Revision;
        round.Reply(1, first, 42);
        round.Confirmed(1).Should().BeTrue();
        round.Confirmed(2).Should().BeFalse();
        round.NeedsResend([]).Should().BeFalse();
        round.Reply(2, first, 41);
        round.NeedsResend([]).Should().BeTrue();
        round.Begin(43);
        round.Reply(2, first, 42);
        round.Confirmed(1).Should().BeFalse();
        round.Confirmed(2).Should().BeFalse();
        round.NeedsResend([]).Should().BeFalse();
        round.Reply(2, round.Revision, 43);
        round.Confirmed(2).Should().BeTrue();
    }

    [Fact]
    public void LobbySyncKeepsMismatchUntilCurrentReplyOrDeparture()
    {
        var round = new LobbyOptionRound();
        round.Begin(42);
        uint previous = round.Revision;
        round.Reply(1, previous, 41);
        round.Reply(2, previous, 40);
        round.Retry();
        round.Reply(1, previous, 42);
        round.BlocksStart(1, []).Should().BeTrue();
        round.Reply(1, round.Revision, 42);
        round.Confirmed(1).Should().BeTrue();
        round.NeedsResend([]).Should().BeTrue();
        round.Forget(2);
        round.NeedsResend([]).Should().BeFalse();
    }

    [Fact]
    public void LobbySyncOnlyExemptsTheClientWithDifferentDllHash()
    {
        var round = new LobbyOptionRound();
        HashSet<int> warningOnly = [1];
        round.Begin(42);
        round.Reply(1, round.Revision, 41);
        round.HasReply(1).Should().BeTrue();
        round.Confirmed(1).Should().BeFalse();
        round.BlocksStart(1, warningOnly).Should().BeFalse();
        round.NeedsResend(warningOnly).Should().BeFalse();

        round.Reply(2, round.Revision, 40);
        round.BlocksStart(2, warningOnly).Should().BeTrue();
        round.NeedsResend(warningOnly).Should().BeTrue();
        round.Retry();
        round.Reply(2, round.Revision, 42);
        round.NeedsResend(warningOnly).Should().BeFalse();
        round.NeedsResend([]).Should().BeTrue();
    }

    [Fact]
    public void LobbySyncCountdownAllowsMissingReplyButRejectsCurrentMismatch()
    {
        var round = new LobbyOptionRound();
        round.Begin(42);
        round.Reply(1, round.Revision, 42);
        uint previous = round.Revision;
        round.Begin(42);
        round.Reply(1, previous, 41);
        round.Confirmed(1).Should().BeFalse();
        round.NeedsResend([]).Should().BeFalse();
        round.Reply(1, round.Revision, 41);
        round.NeedsResend([]).Should().BeTrue();
    }

    private static FieldInfo GetField(Type t, string name) => t.GetField(name, BindingFlags.Public | BindingFlags.Static)!;
    private static void SetPrivateField<T>(object target, string name, T value)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    public static class DummyOptions
    {
        // Values replaced by CustomOption.UpdateSelection via reflection
        public static bool FeatureToggle = false;
        public static int Level = 0;
        public static bool ParentEnabled = false;
        public static int ChildValue = 0;
        public static NetworkTransformType Movement;
    }

    // 目的: Int オプションの既定値/インデックス境界/ValueChanged イベントを検証
    [Fact]
    public void CustomOptionInt_DefaultAndBounds_Behavior()
    {
        var attr = new CustomOptionIntAttribute("Level", 0, 10, 2, 4, translationName: "Level");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.Level)));

        // 既定値チェック: 既定値4はインデックス(4-0)/2=2に対応すること
        // 目的: 既定選択インデックスが期待通り(2)
        option.DefaultSelection.Should().Be(2);
        // 目的: 現在選択も既定と同じ(2)
        option.Selection.Should().Be(2);
        // 目的: バッキングフィールドへ値(4)が反映
        DummyOptions.Level.Should().Be(4);

        // 値変更イベントの通知確認: インデックス3へ変更すると値6が通知され、反映されること
        int? observed = null;
        attr.ValueChanged += v => observed = v;
        option.UpdateSelection(3);
        // 目的: 値変更イベントで 6 が通知
        observed.Should().Be(6);
        // 目的: バッキングフィールドも 6 に更新
        DummyOptions.Level.Should().Be(6);

        // 範囲外のインデックスは定義された既定値に戻す。
        option.UpdateSelection(200);
        option.Selection.Should().Be(option.DefaultSelection);
        DummyOptions.Level.Should().Be(4);
    }

    // 目的: 親の特定値（false）時のみ子が表示される指定が機能することを検証
    [Fact]
    public void CustomOption_ParentActiveValue_ShouldMatchOnlySpecificValue()
    {
        // 親オプションがfalse(既定)のときのみ子を表示する指定の検証
        var parentAttr = new CustomOptionBoolAttribute("ParentEnabled", false, translationName: "ParentEnabled");
        var parent = new CustomOption(parentAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.ParentEnabled)));

        var childAttr = new CustomOptionIntAttribute("ChildValue", 0, 10, 1, 5, translationName: "ChildValue", parentFieldName: nameof(DummyOptions.ParentEnabled), parentActiveValue: false);
        var child = new CustomOption(childAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.ChildValue)));
        child.SetParentOption(parent);

        // 親がfalseのとき: 子は表示される
        // 目的: 親が false のとき子は表示される
        child.ShouldDisplay().Should().BeTrue();

        // 親をtrueに切り替え: 子は非表示になる
        parent.UpdateSelection(1);
        // 目的: 親が true になったら子は非表示
        child.ShouldDisplay().Should().BeFalse();
    }

    // 目的: DisplayMode None/All の動作を検証
    [Fact]
    public void CustomOption_DisplayMode_All_And_None()
    {
        var attr = new CustomOptionBoolAttribute("AnyMode", true, translationName: "AnyMode");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle)));

        // DisplayMode.None: 現在のモードに関係なく常に非表示
        option.SetDisplayMode(DisplayModeId.None);
        Categories.ModeOption = ModeId.Default;
        // 目的: DisplayMode.None では常に非表示
        option.ShouldDisplay().Should().BeFalse();
        Categories.ModeOption = ModeId.SuperHostRoles;
        // 目的: モード変更しても非表示のまま
        option.ShouldDisplay().Should().BeFalse();

        // DisplayMode.All: 常に表示
        option.SetDisplayMode(DisplayModeId.All);
        Categories.ModeOption = ModeId.Default;
        // 目的: DisplayMode.All では常に表示
        option.ShouldDisplay().Should().BeTrue();
        Categories.ModeOption = ModeId.SuperHostRoles;
        // 目的: モード変更後も表示
        option.ShouldDisplay().Should().BeTrue();
    }
    // 目的: Bool オプションの既定選択がフィールドへ反映され、変更で更新されることを検証
    [Fact]
    public void CustomOptionBool_DefaultSelection_AppliesToField()
    {
        var attr = new CustomOptionBoolAttribute("FeatureToggle", true, translationName: "FeatureToggle");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle)));

        // 生成時に既定値(true)がフィールドへ反映されること
        // 目的: 既定選択が 1 (true) である
        option.DefaultSelection.Should().Be(1);
        // 目的: バッキングフィールドが true に設定
        DummyOptions.FeatureToggle.Should().BeTrue();

        // UpdateSelectionでフィールドも更新されること
        option.UpdateSelection(0);
        // 目的: UpdateSelection(0) で false へ更新
        DummyOptions.FeatureToggle.Should().BeFalse();
        // 目的: 現在選択が 0 へ更新
        option.Selection.Should().Be(0);
    }

    // 目的: 親の選択に応じて子の表示が切り替わることを検証
    [Fact]
    public void CustomOption_ShouldDisplay_DependsOnParentSelection()
    {
        // 親(既定はfalse=選択肢0)と連動した表示/非表示の検証
        var parentAttr = new CustomOptionBoolAttribute("ParentEnabled", false, translationName: "ParentEnabled");
        var parent = new CustomOption(parentAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.ParentEnabled)));

        var childAttr = new CustomOptionIntAttribute("ChildValue", 0, 10, 1, 5, translationName: "ChildValue");
        var child = new CustomOption(childAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.ChildValue)));

        child.SetParentOption(parent);

        // 親が無効(false)の間は子は非表示
        // 目的: デフォルト(false=選択肢0)の親では子は非表示
        child.ShouldDisplay().Should().BeFalse();

        // 親を有効(true)にすると子は表示
        parent.UpdateSelection(1);
        // 目的: 親を true にすると子は表示
        child.ShouldDisplay().Should().BeTrue();
    }

    // 目的: DisplayMode が SuperHostRolesOnly の場合に対象モードのみ表示されることを検証
    [Fact]
    public void CustomOption_ShouldRespect_DisplayMode()
    {
        // DisplayModeがSuperHostRolesOnlyのとき、SuperHostRolesモードのみで表示されること
        var attr = new CustomOptionBoolAttribute("ShrOnly", true, translationName: "ShrOnly");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle)));
        option.SetDisplayMode(DisplayModeId.SuperHostRolesOnly);

        // デフォルトモード(Default)では非表示
        Categories.ModeOption = ModeId.Default;
        // 目的: Default モードでは非表示
        option.ShouldDisplay().Should().BeFalse();

        // SuperHostRolesモードに切り替えると表示
        Categories.ModeOption = ModeId.SuperHostRoles;
        // 目的: SuperHostRoles モードで表示
        option.ShouldDisplay().Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(30, 1)]
    [InlineData(31, 1)]
    [InlineData(240, 1)]
    [InlineData(300, 1)]
    [InlineData(301, 2)]
    [InlineData(600, 3)]
    public void BuildSyncChunks_RestoresHostSelectionsWithSparseIds(int changedCount, int expectedChunks)
    {
        var field = GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle));
        var options = Enumerable.Range(0, changedCount + 1)
            .Select(i => new CustomOption(new CustomOptionBoolAttribute($"Toggle{i}", false), field)
            {
                IndexId = (ushort)(100 + i * 41)
            }).ToArray();
        foreach (var option in options.Take(changedCount))
            option.UpdateSelection(1);

        var chunks = CustomOptionManager.BuildSyncChunks(options.Reverse()).ToArray();
        chunks.Should().HaveCount(expectedChunks);
        chunks.All(c => c.Reset == (expectedChunks == 1)).Should().BeTrue();
        chunks.All(c => c.Options.Count <= 300).Should().BeTrue();

        // ホストとは逆の設定を持つゲストに、配役前の同期を適用する。
        foreach (var option in options)
            option.UpdateSelection((byte)(1 - option.Selection));
        // 先頭が最後に届き、同じ同期を配役時に再度受信しても結果が変わらない。
        foreach (var (values, reset) in chunks.Reverse().Concat(chunks.Reverse()))
            CustomOptionManager.ApplySyncedOptions(options, values, reset);

        options.Take(changedCount).All(o => o.Selection == 1).Should().BeTrue();
        options.Last().Selection.Should().Be(0);
    }

    [Fact]
    public void FullSync_LateFirstChunk_DoesNotResetLowLatencyMovement()
    {
        var movement = new CustomOption(
            new CustomOptionSelectAttribute("NetworkTransformType", typeof(NetworkTransformType), "NetworkTransformType."),
            GetField(typeof(DummyOptions), nameof(DummyOptions.Movement))) { IndexId = 450 };
        var field = GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle));
        var options = Enumerable.Range(0, 300)
            .Select(i => new CustomOption(new CustomOptionBoolAttribute($"Toggle{i}", false), field) { IndexId = (ushort)i })
            .Append(movement).ToArray();
        foreach (var option in options)
            option.UpdateSelection(1);

        var chunks = CustomOptionManager.BuildSyncChunks(options).ToArray();
        movement.UpdateSelection(0);
        foreach (var (values, reset) in chunks.Reverse())
            CustomOptionManager.ApplySyncedOptions(options, values, reset);

        movement.Value.Should().Be(NetworkTransformType.ModdedLowLatency);
        DummyOptions.Movement.Should().Be(NetworkTransformType.ModdedLowLatency);
    }

    [Theory]
    [InlineData(RoleOptionManager.RoleEntryBytes, 0, 1)]
    [InlineData(RoleOptionManager.RoleEntryBytes, 150, 1)]
    [InlineData(RoleOptionManager.RoleEntryBytes, 151, 2)]
    [InlineData(RoleOptionManager.RoleEntryBytes, 256, 2)]
    [InlineData(RoleOptionManager.ModifierEntryBytes, 30, 1)]
    [InlineData(RoleOptionManager.ModifierEntryBytes, 31, 2)]
    public void RoleSyncChunks_KeepEveryEntryWithinMessageBudget(int bytes, int count, int expected)
    {
        var options = Enumerable.Range(0, count).ToDictionary(i => (byte)i, i => i);
        var chunks = RoleOptionManager.BuildRoleSyncChunks(options, bytes).ToArray();
        chunks.Should().HaveCount(expected);
        chunks.Should().OnlyContain(chunk => chunk.Count * bytes <= 900);
        chunks.SelectMany(chunk => chunk).ToDictionary(pair => pair.Key, pair => pair.Value).Should().Equal(options);
    }

    // ゲーム外ではIL2CPPのNetHelpersを呼べないため、比較関数だけ差し替える。
    private static CustomOptionManager.OptionSequences NewSequences()
        => new((next, last) => unchecked((short)(next - last)) > 0);

    [Fact]
    public void OptionSequences_TrackWrapPerOptionAndClearOnHostChange()
    {
        var sequences = NewSequences();
        sequences.Accept(1, ushort.MaxValue).Should().BeTrue();
        sequences.Accept(1, 0).Should().BeTrue();
        sequences.Accept(1, 0).Should().BeFalse();
        sequences.Accept(1, ushort.MaxValue).Should().BeFalse();
        sequences.Accept(2, ushort.MaxValue).Should().BeTrue();
        sequences.Clear();
        sequences.Accept(1, ushort.MaxValue).Should().BeTrue();
    }

    [Fact]
    public void OlderReset_PreservesNewerIndividualChangeAndAppliesOtherOptions()
    {
        var movement = new CustomOption(
            new CustomOptionSelectAttribute("NetworkTransformType", typeof(NetworkTransformType), "NetworkTransformType."),
            GetField(typeof(DummyOptions), nameof(DummyOptions.Movement))) { IndexId = 450 };
        var flag = new CustomOption(new CustomOptionBoolAttribute("Flag", false),
            GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle))) { IndexId = 2 };
        var options = new[] { movement, flag };
        var revisions = NewSequences();

        CustomOptionManager.ApplySyncedOptions(options, new() { [450] = 1 }, false, revisions, 12);
        CustomOptionManager.ApplySyncedOptions(options, new() { [2] = 1 }, true, revisions, 11);
        CustomOptionManager.ApplySyncedOptions(options, new() { [450] = 0 }, false, revisions, 12);
        DummyOptions.Movement.Should().Be(NetworkTransformType.ModdedLowLatency);
        DummyOptions.FeatureToggle.Should().BeTrue();

        CustomOptionManager.ApplySyncedOptions(options, new(), true, revisions, 13);
        CustomOptionManager.ApplySyncedOptions(options, new() { [450] = 1 }, false, revisions, 12);
        DummyOptions.Movement.Should().Be(NetworkTransformType.Vanilla);
        DummyOptions.FeatureToggle.Should().BeFalse();
    }

    [Fact]
    public void ApplySyncedOptions_ResetToDefault_KeepsOnlyProvidedSelections()
    {
        var toggleAttr = new CustomOptionBoolAttribute("FeatureToggle", false, translationName: "FeatureToggle");
        var toggle = new CustomOption(toggleAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.FeatureToggle)));
        toggle.IndexId = 1;
        toggle.UpdateSelection(1);

        var levelAttr = new CustomOptionIntAttribute("Level", 0, 10, 2, 4, translationName: "Level");
        var level = new CustomOption(levelAttr, GetField(typeof(DummyOptions), nameof(DummyOptions.Level)));
        level.IndexId = 2;
        level.UpdateSelection(3);

        DummyOptions.FeatureToggle.Should().BeTrue();
        DummyOptions.Level.Should().Be(6);

        CustomOptionManager.ApplySyncedOptions(
            new[] { toggle, level },
            new Dictionary<ushort, byte> { [toggle.IndexId] = 1 },
            resetToDefault: true);

        DummyOptions.FeatureToggle.Should().BeTrue();
        toggle.Selection.Should().Be(1);
        DummyOptions.Level.Should().Be(4);
        level.Selection.Should().Be(level.DefaultSelection);
    }

    [Fact]
    public void ShouldIgnoreIncomingOptionSync_WithoutAmongUsClient_IsFalse()
    {
        CustomOptionManager.ShouldIgnoreIncomingOptionSync().Should().BeFalse();
    }

    [Fact]
    public void CustomOption_RemoteFallback_UsesLocalState_UntilHostStateArrives()
    {
        var attr = new CustomOptionIntAttribute("Level", 0, 10, 2, 4, translationName: "Level");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.Level)));

        option.GetCurrentSelection(isRemoteClient: true).Should().Be(option.MySelection);
        option.GetCurrentValue(isRemoteClient: true).Should().Be(4);

        SetPrivateField(option, "_selection_Host", (byte)1);
        SetPrivateField(option, "_value_Host", 2);
        SetPrivateField(option, "_hasHostSelection", true);

        option.GetCurrentSelection(isRemoteClient: true).Should().Be(1);
        option.GetCurrentValue(isRemoteClient: true).Should().Be(2);
    }

    [Fact]
    public void CustomOption_ApplyLocalSelectionToField_RestoresLocalValueAfterHostPromotion()
    {
        var attr = new CustomOptionIntAttribute("Level", 0, 10, 2, 4, translationName: "Level");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.Level)));

        int? observed = null;
        attr.ValueChanged += value => observed = value;
        option.UpdateSelection(1);

        // ホストから受信した値が静的フィールドに残っている状態を再現する。
        SetPrivateField(option, "_selection_Host", (byte)2);
        SetPrivateField(option, "_value_Host", 4);
        SetPrivateField(option, "_hasHostSelection", true);
        DummyOptions.Level = 4;

        option.ApplyLocalSelectionToField();

        DummyOptions.Level.Should().Be(2);
        observed.Should().Be(2);
    }

    [Fact]
    public void FormatOptionValue_NullValue_FallsBackWithoutThrowing()
    {
        var attr = new CustomOptionIntAttribute("Level", 0, 10, 2, 4, translationName: "Level");
        var option = new CustomOption(attr, GetField(typeof(DummyOptions), nameof(DummyOptions.Level)));

        UIHelper.FormatOptionValue(null!, option).Should().Be("4");
    }

    // 目的: MD5 ハッシュの決定論性と小文字化出力を検証
    [Fact]
    public void Md5Hash_IsDeterministic_AndLowercase()
    {
        // MD5ハッシュが決定論的で、常に小文字16進数になること
        // 目的: MD5 の既知値と一致
        ComputeMD5Hash.Compute("abc").Should().Be("900150983cd24fb0d6963f7d28e17f72");
        // 目的: 同一入力で同一ハッシュ
        ComputeMD5Hash.Compute("abc").Should().Be(ComputeMD5Hash.Compute("abc"));
    }
}
