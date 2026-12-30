using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using FluentAssertions;
using SuperNewRoles.Ability;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Modifiers;
using SuperNewRoles.Roles.Neutral;
using Xunit;

namespace SuperNewRoles.Tests;

// ExPlayerControl の能力キャッシュや切断時の後始末など、
// コアまわりの詳細挙動を集中的に検証するテスト群。
public class ExPlayerControlMoreTests
{
    [Fact]
    public void Moira_PreservesRemainingTaskIndicesAcrossReassignment()
    {
        const byte common = 1, longTask = 8, shortTask = 15;
        var progress = new MoiraMeetingAbility.TaskProgress(
            [(11, common, true), (300, 9, false), (44, longTask, false), (2, 16, true), (51, shortTask, false)],
            new Dictionary<uint, bool> { [11] = false, [300] = true });

        progress.TaskIndices.Should().Equal(16, common, longTask, shortTask, 9);
        progress.CompletedPositions.Should().Equal(0, 4);

        // 再配布後にロングを完了してから巻き戻す。
        var restored = new MoiraMeetingAbility.TaskProgress(
            progress.TaskIndices.Select((index, id) => ((uint)id, index, false)),
            new Dictionary<uint, bool> { [0] = true, [2] = true, [4] = true });
        restored.CompletedPositions.Should().Equal(0, 2, 4);
        restored.TaskIndices.Where((_, i) => !restored.CompletedPositions.Contains(i)).Should().Equal(common, shortTask);
    }

    [Fact]
    public void Moira_HiddenTasksUseSamePositionsAsRemoteTasks()
    {
        (uint Id, byte Index, bool IsComplete)[] tasks = [(0, 8, false), (1, 1, true), (2, 15, false)];
        var progress = new Dictionary<uint, bool> { [2] = true };
        var remote = new MoiraMeetingAbility.TaskProgress(tasks, progress);
        var owner = new MoiraMeetingAbility.TaskProgress([tasks[1], tasks[2], tasks[0]], progress);
        owner.TaskIndices.Should().Equal(remote.TaskIndices);
        owner.CompletedPositions.Should().Equal(remote.CompletedPositions);
        var reassigned = new MoiraMeetingAbility.TaskProgress([.. tasks, (0, 9, true)], progress);
        reassigned.TaskIndices.Should().Equal(remote.TaskIndices);
        reassigned.CompletedPositions.Should().Equal(remote.CompletedPositions);
    }

    private class AlphaAbility : AbilityBase { }
    private class BetaAbility : AbilityBase { }
    private class ParentAwareAbility : AbilityBase { }

    private class TrackableAbility : AbilityBase
    {
        public int DetachCount { get; private set; }

        protected override bool IsLocalPlayer(PlayerControl player) => false;

        public override void DetachToAlls()
        {
            DetachCount++;
        }
    }

    // テスト用: コンストラクタを通さずに最小限の状態で ExPlayerControl を初期化する
    private static ExPlayerControl CreateBareEx(byte playerId = 1, RoleId role = RoleId.None)
    {
        var ex = (ExPlayerControl)FormatterServices.GetUninitializedObject(typeof(ExPlayerControl));

        SetAutoProp(ex, nameof(ExPlayerControl.Player), null);
        SetAutoProp(ex, nameof(ExPlayerControl.Data), null);
        SetAutoProp(ex, nameof(ExPlayerControl.PlayerId), playerId);
        SetAutoProp(ex, nameof(ExPlayerControl.AmOwner), false);
        SetAutoProp(ex, nameof(ExPlayerControl.Role), role);
        SetAutoProp(ex, nameof(ExPlayerControl.GhostRole), GhostRoleId.None);
        SetAutoProp(ex, nameof(ExPlayerControl.ModifierRole), ModifierRoleId.None);
        SetAutoProp(ex, nameof(ExPlayerControl.RoleHistory), new List<RoleId>());
        SetAutoProp(ex, nameof(ExPlayerControl.GhostRoleHistory), new List<GhostRoleId>());
        SetAutoProp(ex, nameof(ExPlayerControl.ModifierRoleHistory), new List<ModifierRoleId>());

        SetField(ex, "_playerAbilities", new List<AbilityBase>());
        SetField(ex, "_abilitiesById", new Dictionary<ulong, AbilityBase>());
        SetField(ex, "_issuedAbilityIds", new HashSet<ulong>());
        SetField(ex, "ventEntryBlockers", new HashSet<AbilityBase>());
        SetAutoProp(ex, nameof(ExPlayerControl.ModifierRoleBases), new List<IModifierBase>());

        SetField(ex, "_typeIdAbilityCache", new Dictionary<int, AbilityBase>());
        SetField(ex, "_typeIdReadOnlyCache", new Dictionary<int, IReadOnlyList<object>>());
        SetField(ex, "_prioritizedAbilities", new Dictionary<int, List<AbilityBase>>());

        return ex;
    }

    // リフレクションを用いて自動実装プロパティのバックフィールドへ直接代入する
    private static void SetAutoProp(object obj, string propName, object? value)
    {
        var f = obj.GetType().GetField($"<{propName}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        if (f == null) throw new InvalidOperationException($"Backing field for '{propName}' not found");
        f.SetValue(obj, value);
    }
    // 非公開フィールドへ直接代入するユーティリティ
    private static void SetField(object obj, string fieldName, object? value)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (f == null) throw new InvalidOperationException($"Field '{fieldName}' not found");
        f.SetValue(obj, value);
    }
    // 非公開フィールドの値を取得するユーティリティ
    private static T GetField<T>(object obj, string fieldName)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (T)f.GetValue(obj)!;
    }
    private static void SetAbilityParent(AbilityBase ability, AbilityParentBase parent)
    {
        var f = typeof(AbilityBase).GetField("<Parent>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        f.SetValue(ability, parent);
    }

    // 本番の AttachAbility 経路を通して登録する。
    private static ulong Attach(ExPlayerControl ex, AbilityBase ability)
    {
        ex.AttachAbility(ability, new AbilityParentPlayer(ex));
        return ability.AbilityId;
    }
    // 本番の DetachAbility 経路を通して解除する。
    private static void Detach(ExPlayerControl ex, AbilityBase ability)
        => ex.DetachAbility(ability.AbilityId);
    // 自動実装プロパティのバックフィールドから値を取得する
    private static TProp GetAutoProp<TProp>(object obj, string propName)
    {
        var f = obj.GetType().GetField($"<{propName}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (TProp)f.GetValue(obj)!;
    }

    [Fact]
    public void RpcCustomSetRole_DoesNotRecordInitialAssignmentHistory()
    {
        var rolesByIdField = typeof(CustomRoleManager).GetField("<AllRolesByRoleId>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var originalRolesById = (Dictionary<int, IRoleBase>?)rolesByIdField.GetValue(null);
        rolesByIdField.SetValue(null, new Dictionary<int, IRoleBase>());

        try
        {
            var ex = CreateBareEx(role: RoleId.None);

            ex.RpcCustomSetRole(RoleId.Crewmate);
            ex.RpcCustomSetRole(RoleId.SpeedBooster);

            ex.Role.Should().Be(RoleId.SpeedBooster);
            ex.RoleHistory.Should().BeEmpty();
        }
        finally
        {
            rolesByIdField.SetValue(null, originalRolesById);
        }
    }

    [Fact]
    public void AddRoleHistory_RecordsOldRoleOnFirstInGameChange()
    {
        var history = new List<RoleId>();

        ExPlayerControl.AddRoleHistory(history, RoleId.Crewmate, RoleId.SpeedBooster);

        history.Should().Equal(RoleId.Crewmate, RoleId.SpeedBooster);
    }

    [Fact]
    public void AddRoleHistoryIfNeeded_CanSkipTemporaryTargetHistory()
    {
        var amnesiacHistory = new List<RoleId>();
        var deadPlayerHistory = new List<RoleId>();

        ExPlayerControl.AddRoleHistoryIfNeeded(amnesiacHistory, RoleId.Amnesiac, RoleId.Sheriff, recordHistory: true);
        ExPlayerControl.AddRoleHistoryIfNeeded(deadPlayerHistory, RoleId.Sheriff, RoleId.Amnesiac, recordHistory: false);
        ExPlayerControl.AddRoleHistoryIfNeeded(deadPlayerHistory, RoleId.Amnesiac, RoleId.Sheriff, recordHistory: false);

        amnesiacHistory.Should().Equal(RoleId.Amnesiac, RoleId.Sheriff);
        deadPlayerHistory.Should().BeEmpty();
    }

    [Fact]
    public void Moira_SwapsModifiersWithoutMovingLoversOrJumboAndCanRollBack()
    {
        var a = CreateBareEx(playerId: 21);
        var b = CreateBareEx(playerId: 22);
        var first = ModifierRoleId.Lovers | ModifierRoleId.ModifierSpelunker | ModifierRoleId.ModifierGuesser;
        var second = ModifierRoleId.JumboModifier | ModifierRoleId.ModifierGuesser;
        SetAutoProp(a, nameof(a.ModifierRole), first);
        SetAutoProp(b, nameof(b.ModifierRole), second);
        a.ModifierRoleBases.AddRange([Lovers.Instance, ModifierSpelunker.Instance, ModifierGuesser.Instance]);
        b.ModifierRoleBases.AddRange([JumboModifier.Instance, ModifierGuesser.Instance]);

        void Swap()
        {
            var saved = new ExPlayerControl.MoiraModifierState(a);
            new ExPlayerControl.MoiraModifierState(b).Restore(a);
            saved.Restore(b);
        }

        Swap();
        a.ModifierRole.Should().Be(ModifierRoleId.Lovers | ModifierRoleId.ModifierGuesser);
        b.ModifierRole.Should().Be(second | ModifierRoleId.ModifierSpelunker);
        a.ModifierRoleBases.Should().Equal(Lovers.Instance, ModifierGuesser.Instance);
        b.ModifierRoleBases.Should().Equal(JumboModifier.Instance, ModifierSpelunker.Instance, ModifierGuesser.Instance);
        Swap();
        a.ModifierRole.Should().Be(first);
        b.ModifierRole.Should().Be(second);
        a.ModifierRoleHistory.Should().Equal(first, ModifierRoleId.Lovers | ModifierRoleId.ModifierGuesser, first);
    }

    [Fact]
    public void Moira_RestoresSavedModifiersAfterSourceClearedAndSkipsDuplicateHistory()
    {
        var source = CreateBareEx(21);
        var destination = CreateBareEx(22);
        var fixedFlags = ModifierRoleId.Lovers | ModifierRoleId.JumboModifier;
        SetAutoProp(source, nameof(source.ModifierRole), ModifierRoleId.ModifierGuesser);
        source.ModifierRoleBases.Add(ModifierGuesser.Instance);
        SetAutoProp(destination, nameof(destination.ModifierRole), fixedFlags);
        destination.ModifierRoleBases.AddRange([Lovers.Instance, JumboModifier.Instance]);
        var saved = new ExPlayerControl.MoiraModifierState(source);
        var empty = new ExPlayerControl.MoiraModifierState(destination);
        empty.Restore(source);
        source.ModifierRole.Should().Be(ModifierRoleId.None);
        source.ModifierRoleBases.Should().BeEmpty();

        saved.Restore(destination);
        saved.Restore(destination);
        var expected = fixedFlags | ModifierRoleId.ModifierGuesser;
        destination.ModifierRole.Should().Be(expected);
        destination.ModifierRoleBases.Should().Equal(Lovers.Instance, JumboModifier.Instance, ModifierGuesser.Instance);
        destination.ModifierRoleHistory.Should().Equal(fixedFlags, expected);
    }

    [Fact]
    public void Moira_MovesModifierChildrenButAmnesiacLeavesThemInPlace()
    {
        var a = CreateBareEx(playerId: 21);
        var b = CreateBareEx(playerId: 22);
        foreach (IModifierBase modifier in new IModifierBase[] { Lovers.Instance, JumboModifier.Instance, ModifierSpelunker.Instance })
        {
            var root = new AbilityParentModifier(a, modifier);
            var ability = new ParentAwareAbility();
            SetAbilityParent(ability, root);
            var child = new AbilityParentAbility(ability);
            bool moves = modifier == ModifierSpelunker.Instance;
            ExPlayerControl.IsTransferableAbility(child, false).Should().BeFalse();
            ExPlayerControl.IsTransferableAbility(child, true).Should().Be(moves);
            ExPlayerControl.TryMoveRoleParent(child, b).Should().Be(moves);
            root.Player.Should().BeSameAs(moves ? b : a);
        }
    }

    [Fact]
    public void ReverseRoleFilter_OnlyTreatsRoleRootedAbilitiesAsRoleAbilities()
    {
        var ex = CreateBareEx(playerId: 21);
        var roleParent = new AbilityParentRole(ex, null!);
        var roleAbility = new ParentAwareAbility();
        SetAbilityParent(roleAbility, roleParent);

        var ghostParent = new AbilityParentGhostRole(ex, null!);
        var ghostAbility = new ParentAwareAbility();
        SetAbilityParent(ghostAbility, ghostParent);

        var modifierParent = new AbilityParentModifier(ex, null!);

        foreach (bool includeModifiers in new[] { false, true })
        {
            ExPlayerControl.IsTransferableAbility(roleParent, includeModifiers).Should().BeTrue();
            ExPlayerControl.IsTransferableAbility(new AbilityParentAbility(roleAbility), includeModifiers).Should().BeTrue();
            ExPlayerControl.IsTransferableAbility(ghostParent, includeModifiers).Should().BeFalse();
            ExPlayerControl.IsTransferableAbility(new AbilityParentAbility(ghostAbility), includeModifiers).Should().BeFalse();
            ExPlayerControl.IsTransferableAbility(modifierParent, includeModifiers).Should().BeFalse();
            ExPlayerControl.IsTransferableAbility(new AbilityParentPlayer(ex), includeModifiers).Should().BeFalse();
        }
    }

    [Fact]
    public void ReverseRoleFilter_MovesRoleRootButNotGhostRoot()
    {
        var source = CreateBareEx(playerId: 22);
        var destination = CreateBareEx(playerId: 23);

        var roleParent = new AbilityParentRole(source, null!);
        var roleAbility = new ParentAwareAbility();
        SetAbilityParent(roleAbility, roleParent);
        ExPlayerControl.TryMoveRoleParent(new AbilityParentAbility(roleAbility), destination).Should().BeTrue();
        roleParent.Player.Should().BeSameAs(destination);

        var ghostParent = new AbilityParentGhostRole(source, null!);
        var ghostAbility = new ParentAwareAbility();
        SetAbilityParent(ghostAbility, ghostParent);
        ExPlayerControl.TryMoveRoleParent(new AbilityParentAbility(ghostAbility), destination).Should().BeFalse();
        ghostParent.Player.Should().BeSameAs(source);
    }

    // 目的: TryGetAbility のキャッシュ動作と Detach 後の反映を検証
    [Fact]
    public void TryGetAbility_Caches_And_Reflects_Detach()
    {
        var ex = CreateBareEx(playerId: 5, role: RoleId.Sheriff);
        var alpha = new AlphaAbility();
        var id = Attach(ex, alpha);

        // 目的: 最初の取得が成功すること
        ex.TryGetAbility<AlphaAbility>(out var first).Should().BeTrue();
        // 目的: 取得したインスタンスが同一参照であること
        first.Should().BeSameAs(alpha);

        // Should hit cache now
        // 目的: キャッシュ利用後も取得が成功すること
        ex.TryGetAbility<AlphaAbility>(out var second).Should().BeTrue();
        // 目的: キャッシュ経由でも同一参照が返ること
        second.Should().BeSameAs(alpha);

        // Detach and ensure the production path invalidates the cache.
        Detach(ex, alpha);
        // 目的: Detach 後は取得に失敗すること
        ex.TryGetAbility<AlphaAbility>(out var after).Should().BeFalse();
        // 目的: 取得結果が null であること
        after.Should().BeNull();

        // Also GetAbility(ulong) should return null after detach
        // 目的: ID 指定の取得も Detach 後は null を返すこと
        ex.GetAbility(id).Should().BeNull();
    }

    // 目的: GetAbilities<T>() の ReadOnly キャッシュが適切に再利用・更新されるかを検証
    [Fact]
    public void GetAbilities_ReadOnly_Is_Cached_And_Refreshed()
    {
        var ex = CreateBareEx(playerId: 6, role: RoleId.Crewmate);
        var a1 = new AlphaAbility();
        var a2 = new AlphaAbility();
        Attach(ex, a1);

        var list1 = ex.GetAbilities<AlphaAbility>();
        // 目的: 初回は1件のみであること
        list1.Count.Should().Be(1);

        // Repeated call should return same reference due to read-only cache
        var list2 = ex.GetAbilities<AlphaAbility>();
        // 目的: ReadOnly キャッシュにより同一参照が返ること
        ReferenceEquals(list1, list2).Should().BeTrue();

        // Now attach another AlphaAbility and ensure the production path clears the cache.
        Attach(ex, a2);
        var list3 = ex.GetAbilities<AlphaAbility>();
        // 目的: 追加後は2件に増えること
        list3.Count.Should().Be(2);
        // 目的: キャッシュが更新され参照が変わること
        ReferenceEquals(list1, list3).Should().BeFalse();

        // Detach and check refresh again
        Detach(ex, a1);
        var list4 = ex.GetAbilities<AlphaAbility>();
        // 目的: Detach 後は1件へ減ること
        list4.Count.Should().Be(1);
    }

    // 目的: ジェネリック版と ID 指定版の GetAbility が同一オブジェクトを返すことを検証
    [Fact]
    public void GetAbility_Generic_And_ById_Work_Together()
    {
        var ex = CreateBareEx(playerId: 7, role: RoleId.None);
        var beta = new BetaAbility();
        var id = Attach(ex, beta);

        // 目的: ジェネリック版取得で同一参照が得られること
        ex.GetAbility<BetaAbility>().Should().BeSameAs(beta);
        // 目的: ID 取得でも同一参照が得られること
        ex.GetAbility(id).Should().BeSameAs(beta);
        // 目的: ジェネリック+ID 取得でも同一参照が得られること
        ex.GetAbility<BetaAbility>(id).Should().BeSameAs(beta);
    }

    // 目的: Equals/GetHashCode が PlayerId ベースで動作することを検証
    [Fact]
    public void Equals_And_HashCode_Based_On_PlayerId()
    {
        var ex1 = CreateBareEx(playerId: 9);
        var ex2 = CreateBareEx(playerId: 9);
        var ex3 = CreateBareEx(playerId: 10);

        // 目的: 同一 PlayerId なら等値であること
        ex1.Equals(ex2).Should().BeTrue();
        // 目的: 同一 PlayerId ならハッシュも一致すること
        ex1.GetHashCode().Should().Be(ex2.GetHashCode());
        // 目的: 異なる PlayerId なら非等値であること
        ex1.Equals(ex3).Should().BeFalse();
    }

    // 目的: 静的配列からの ById 取得が期待通りであることを検証
    [Fact]
    public void ById_Returns_From_Static_Array()
    {
        var field = typeof(ExPlayerControl).GetField("_exPlayerControlsArray", BindingFlags.Static | BindingFlags.NonPublic)!;
        var original = (ExPlayerControl[]?)field.GetValue(null);
        try
        {
            var arr = new ExPlayerControl[256];
            var ex = CreateBareEx(playerId: 11);
            arr[11] = ex;
            field.SetValue(null, arr);

            var got = ExPlayerControl.ById(11);
            // 目的: 静的配列から同一インスタンスが取得できること
            got.Should().BeSameAs(ex);
        }
        finally
        {
            field.SetValue(null, original);
        }
    }

    // 目的: Disconnected() がコレクションと静的状態をクリーンアップすることを検証
    [Fact]
    public void Disconnected_Clears_Collections_And_Statics()
    {
        var ex = CreateBareEx(playerId: 12);
        var first = new TrackableAbility();
        var second = new TrackableAbility();
        var firstId = Attach(ex, first);
        var secondId = Attach(ex, second);

        ex.HasAbility<TrackableAbility>().Should().BeTrue();
        ex.GetAbility<TrackableAbility>().Should().BeSameAs(first);
        ex.GetAbilities<TrackableAbility>().Should().Equal(first, second);

        // Prepare statics
        var field = typeof(ExPlayerControl).GetField("_exPlayerControlsArray", BindingFlags.Static | BindingFlags.NonPublic)!;
        var original = (ExPlayerControl[]?)field.GetValue(null);
        var arr = new ExPlayerControl[256];
        arr[12] = ex;
        field.SetValue(null, arr);
        ExPlayerControl.ExPlayerControls.Add(ex);

        try
        {
            ex.Disconnected();

            first.DetachCount.Should().Be(1);
            second.DetachCount.Should().Be(1);
            ex.AbilityCount.Should().Be(0);
            ex.GetAbility(firstId).Should().BeNull();
            ex.GetAbility(secondId).Should().BeNull();
            ExPlayerControl.ExPlayerControls.Should().NotContain(ex);
            ((ExPlayerControl[])field.GetValue(null)!)[12].Should().BeNull();

            GetField<Dictionary<int, AbilityBase>>(ex, "_typeIdAbilityCache").Should().BeEmpty();
            GetField<Dictionary<int, IReadOnlyList<object>>>(ex, "_typeIdReadOnlyCache").Should().BeEmpty();
            GetField<Dictionary<int, List<AbilityBase>>>(ex, "_prioritizedAbilities").Should().BeEmpty();
            GetField<HashSet<ulong>>(ex, "_issuedAbilityIds").Should().BeEmpty();

            ex.HasAbility<TrackableAbility>().Should().BeFalse();
            ex.GetAbility<TrackableAbility>().Should().BeNull();
            ex.GetAbilities<TrackableAbility>().Should().BeEmpty();
        }
        finally
        {
            ExPlayerControl.ExPlayerControls.RemoveAll(player => ReferenceEquals(player, ex));
            field.SetValue(null, original);
        }
    }
}
