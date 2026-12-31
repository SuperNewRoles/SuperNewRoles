using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using AmongUs.GameOptions;
using Hazel;
using HarmonyLib;
using InnerNet;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Roles;
using UnityEngine;
namespace SuperNewRoles.Modules;

public static class CustomOptionManager
{
    // [CustomOptionBool("DebugMode", false, parentFieldName: nameof(Categories.GeneralSettings))]
    public static bool DebugMode = true;
    [CustomOptionBool("DebugModeNoGameEnd", false, parentFieldName: nameof(Categories.GeneralSettings))]
    public static bool DebugModeNoGameEnd;
    [CustomOptionBool("NoGameEndUnlimitedEmergencyMeetings", false, parentFieldName: nameof(DebugModeNoGameEnd))]
    public static bool NoGameEndUnlimitedEmergencyMeetings;
    [CustomOptionBool("SkipStartGameCountdown", false, parentFieldName: nameof(Categories.GeneralSettings))]
    public static bool SkipStartGameCountdown;

    private static Dictionary<string, CustomOptionBaseAttribute> CustomOptionAttributes { get; } = new();
    public static List<CustomOption> CustomOptions { get; } = new();
    internal static CustomOption[] OptionsByIndex { get; private set; } = Array.Empty<CustomOption>();
    public static List<CustomOptionCategory> OptionCategories { get; } = new();
    public static Dictionary<string, CustomOptionCategory> CategoryByFieldName { get; } = new();
    public static IReadOnlyList<CustomOption> GetCustomOptions() => CustomOptions.AsReadOnly();
    public static IReadOnlyList<CustomOptionCategory> GetOptionCategories() => OptionCategories.AsReadOnly();

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerJoined))]
    public static class AmongUsClientOnPlayerJoinedPatch
    {
        private static LateTask _lateTask;
        internal static bool IsSyncPending => _lateTask != null;
        internal static void CancelPendingSync()
        {
            _lateTask?.Cancel();
            _lateTask = null;
        }

        public static void Postfix()
        {
            if (!AmongUsClient.Instance.AmHost) return;
            // ゲーム終了後の復帰からの同期で大量に通信を送るのを防ぐために
            // 2秒内に来たプレイヤーは同時に同期する
            if (_lateTask != null)
                _lateTask.UpdateDelay(1.5f);
            else
            {
                LateTask scheduled = null;
                _lateTask = scheduled = new LateTask(() =>
                {
                    if (_lateTask != scheduled) return;
                    _lateTask = null;
                    if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost ||
                        PlayerControl.LocalPlayer == null) return;
                    SyncAllSettings();
                }, 2f, "CustomOptionManager.RpcSyncOptionsAll");
            }
        }
    }
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    public static class AmongUsClientOnGameJoinedPatch
    {
        public static void Postfix(AmongUsClient __instance)
        {
            AmongUsClientOnPlayerJoinedPatch.CancelPendingSync();
            ReceivedSequences.Clear();
            // 新規作成では OnBecomeHost が呼ばれない。以前参加した部屋の値が
            // 役職フィールドに残らないよう、自分の部屋への入室時にも復元する。
            if (__instance.AmHost)
                ApplyLocalOptionValuesToFields();
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnBecomeHost))]
    public static class AmongUsClientOnBecomeHostPatch
    {
        public static void Postfix()
        {
            // ホスト移譲後は CustomOption の参照先がローカル設定へ切り替わるため、
            // 役職の静的な設定フィールドにもローカル値を反映し直す。
            ApplyLocalOptionValuesToFields();
        }
    }

    internal static void ApplyLocalOptionValuesToFields()
    {
        foreach (var option in CustomOptions)
        {
            try
            {
                option.ApplyLocalSelectionToField();
            }
            catch (Exception ex)
            {
                Logger.Error($"ホストのローカルオプション反映に失敗しました ({option.Id}): {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.StartGame))]
    public static class AmongUsClientStartGamePatch
    {
        private const int MaxStartGameSyncAttempts = 20;

        public static void Postfix()
        {
            // ゲーム開始時に一度だけ同期する(AmongUsClient.StartGameが呼ばれるのはホストのみ)
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            AmongUsClientOnPlayerJoinedPatch.CancelPendingSync();
            SyncOptionsWhenLocalPlayerReady();
        }

        private static void SyncOptionsWhenLocalPlayerReady(int attempt = 0)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            // Custom RPC送信元のNetIdが使えるフレームまで待機してから同期する。
            if (PlayerControl.LocalPlayer == null)
            {
                if (attempt < MaxStartGameSyncAttempts)
                {
                    new LateTask(() => SyncOptionsWhenLocalPlayerReady(attempt + 1), 0.25f,
                        "CustomOptionManager.StartGameSync");
                }
                else
                {
                    Logger.Warning("ゲーム開始後にLocalPlayerが生成されず、カスタム設定の同期を中止しました。");
                }
                return;
            }

            SyncAllSettings();
        }
    }
    [HarmonyPatch(typeof(IGameOptionsExtensions), nameof(IGameOptionsExtensions.GetAdjustedNumImpostors))]
    public static class FixAdjustedNumImpostors
    {
        public static bool Prefix(ref int __result)
        {
            __result = GameOptionsManager.Instance.CurrentGameOptions.NumImpostors;
            return false;
        }

    }
    private static ushort sentSequenceId;
    private static int syncHost;
    private static readonly OptionSequences ReceivedSequences = new((next, last) => NetHelpers.SidGreaterThan(next, last));

    private static ushort NextSequenceId() => unchecked(++sentSequenceId);

    private static bool PrepareIncomingSync()
    {
        var client = AmongUsClient.Instance;
        if (client == null || !client.AmConnected || ShouldIgnoreIncomingOptionSync()) return false;
        if (client.HostId != syncHost)
        {
            ReceivedSequences.Clear();
            syncHost = client.HostId;
        }
        return true;
    }

    public static void RpcSyncOption(string optionId, byte selection)
        => _RpcSyncOption(optionId, selection, NextSequenceId());

    [CustomRPC(HostOnly = true)]
    public static void _RpcSyncOption(string optionId, byte selection, ushort sequenceId)
    {
        // 個別変更は送信元のホストでも適用し、受信順の判定はゲストだけで行う。
        bool local = AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost;
        if (!local && !PrepareIncomingSync()) return;
        var option = CustomOptions.FirstOrDefault(o => o.Id == optionId);
        if (option == null)
        {
            Logger.Warning($"オプションが見つかりません: {optionId}");
            return;
        }
        if (!local && !ReceivedSequences.Accept(option.IndexId, sequenceId)) return;
        bool changed = option.Selection != selection;
        option.UpdateSelection(selection);
        if (changed)
            SnrSettingChangeNotifier.NotifyOptionChanged(option, SnrSettingChangeNotifier.ShouldPlayRemoteSound());
    }
    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    public static void _RpcSyncOptionsAll(Dictionary<ushort, byte> options, bool resetToDefault, ushort sequenceId)
    {
        if (options == null || !PrepareIncomingSync()) return;
        ApplySyncedOptions(CustomOptions, options, resetToDefault, ReceivedSequences, sequenceId);
        LogOptionSync("receive", options.Count, resetToDefault);
    }

    internal static bool ShouldIgnoreIncomingOptionSync()
    {
        try
        {
            return AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost;
        }
        catch
        {
            return false;
        }
    }

    // 別チャンクや個別変更が先着しても、更新対象が異なる項目まで破棄しない。
    internal sealed class OptionSequences(Func<ushort, ushort, bool> isNewer)
    {
        private readonly Dictionary<ushort, ushort> lastByOption = new();

        public void Clear() => lastByOption.Clear();

        public bool Accept(ushort id, ushort sequenceId)
        {
            if (lastByOption.TryGetValue(id, out var last) && !isNewer(sequenceId, last)) return false;
            lastByOption[id] = sequenceId;
            return true;
        }
    }

    internal static void ApplySyncedOptions(IList<CustomOption> customOptions, Dictionary<ushort, byte> options,
        bool resetToDefault, OptionSequences? sequences = null, ushort sequenceId = 0)
    {
        if (customOptions == null)
            return;

        // 同じ項目を既定値→受信値の順で二重に反映しない。
        foreach (var option in customOptions)
        {
            if (options == null || !options.TryGetValue(option.IndexId, out var selection))
            {
                if (!resetToDefault) continue;
                selection = option.DefaultSelection;
            }
            if (sequences != null && !sequences.Accept(option.IndexId, sequenceId)) continue;
            option.UpdateSelection(selection);
        }
    }
    internal static void SyncAllSettings()
    {
        RpcSyncOptionsAll();
        RoleOptionManager.RpcSyncRoleOptionsAll();
    }

    public static void RpcSyncOptionsAll()
    {
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
        foreach (var (options, reset) in BuildSyncChunks(CustomOptions))
        {
            LogOptionSync("send", options.Count, reset);
            _RpcSyncOptionsAll(options, reset, NextSequenceId());
        }
    }

    private static void LogOptionSync(string direction, int count, bool reset) =>
        Logger.Info($"RpcSyncOptionsAll {direction}: count={count}, reset={reset}, " +
            $"movement={GeneralSettingOptions.NetworkTransformType}, level={GeneralSettingOptions.NetworkTransformTypeLowLatencyLevel}");

    // 1項目は ushort + byte。1通の辞書本体を最大904バイトに収める。
    private const int MaxOptionsPerMessage = 300;

    internal static IEnumerable<(Dictionary<ushort, byte> Options, bool Reset)> BuildSyncChunks(IEnumerable<CustomOption> options)
    {
        var snapshot = options.Select(o => (o.IndexId, o.Selection, o.DefaultSelection)).ToArray();
        var changed = snapshot.Where(o => o.Selection != o.DefaultSelection).ToArray();
        if (changed.Length <= MaxOptionsPerMessage)
        {
            // 既定値へのリセットと全差分を必ず同じRPCで届ける。
            yield return (changed.ToDictionary(o => o.IndexId, o => o.Selection), true);
            yield break;
        }

        // 分割時は全項目を明示し、他のチャンクの値を消さない。順不同・重複受信でも同じ結果になる。
        foreach (var chunk in snapshot.OrderBy(o => o.IndexId).Chunk(MaxOptionsPerMessage))
            yield return (chunk.ToDictionary(o => o.IndexId, o => o.Selection), false);
    }
    // カスタムオプションをロードするメソッド
    public static void Load()
    {
        LoadCustomOptions();
        LinkParentOptions();
        SortAndAssignIntIds();
        RoleOptionManager.RoleOptionLoad();
        CustomOptionSaver.SaverLoad();
    }

    // 各フィールドからカスタムオプションを走査・生成してリストに追加する処理
    private static void LoadCustomOptions()
    {
        var fieldNames = new HashSet<string>();
        SuperNewRoles.Logger.Info("[Splash] Loading CustomOptions...");
        foreach (var type in SuperNewRolesPlugin.Assembly.GetTypes())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                // カテゴリーフィールドの場合、staticフィールドのみを対象にする
                if (field.FieldType == typeof(CustomOptionCategory))
                {
                    if (!fieldNames.Add(field.Name))
                        throw new InvalidOperationException($"Category field name is duplicated: {field.Name}");
                    var assignFilter = field.GetCustomAttribute<AssignFilterAttribute>();
                    var modifierAttribute = field.GetCustomAttribute<ModifierAttribute>();
                    var category = new CustomOptionCategory(
                        field.Name,
                        isModifier: modifierAttribute != null,
                        modifierRoleId: modifierAttribute?.ModifierRoleId ?? ModifierRoleId.None,
                        hasModifierAssignFilter: assignFilter != null,
                        modifierAssignFilterTeam: assignFilter?.AssignedTeamTypes,
                        modifierDoNotAssignRoles: assignFilter?.HiddenRoleIds);
                    field.SetValue(null, category);
                    CategoryByFieldName[field.Name] = category;
                    continue;
                }

                var attribute = field.GetCustomAttribute<CustomOptionBaseAttribute>();
                if (attribute == null)
                {
                    continue;
                }
                if (attribute is CustomOptionTaskAttribute taskAttribute)
                {
                    taskAttribute.SetupAttributes(field, ref fieldNames, CustomOptions, CustomOptionAttributes);
                    continue;
                }
                if (!fieldNames.Add(field.Name))
                {
                    throw new InvalidOperationException($"Field name is duplicated: {field.Name}");
                }

                // カスタムオプション属性を辞書に追加
                CustomOptionAttributes[field.Name] = attribute;
                // フィールド情報を設定
                attribute.SetFieldInfo(field);
                RoleId? parentRole = null;
                GhostRoleId? parentGhostRole = null;
                ModifierRoleId? parentModifierRole = null;
                if (field.DeclaringType.GetInterfaces().Contains(typeof(IRoleBase)))
                {
                    var baseSingletonType = typeof(BaseSingleton<>).MakeGenericType(field.DeclaringType);
                    var instanceProperty = baseSingletonType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    var roleInstance = instanceProperty.GetValue(null);
                    parentRole = ((IRoleBase)roleInstance).Role;
                }
                if (field.DeclaringType.GetInterfaces().Contains(typeof(IGhostRoleBase)))
                {
                    var baseSingletonType = typeof(BaseSingleton<>).MakeGenericType(field.DeclaringType);
                    var instanceProperty = baseSingletonType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    var roleInstance = instanceProperty.GetValue(null);
                    parentGhostRole = ((IGhostRoleBase)roleInstance).Role;
                }
                if (field.DeclaringType.GetInterfaces().Contains(typeof(IModifierBase)))
                {
                    var baseSingletonType = typeof(BaseSingleton<>).MakeGenericType(field.DeclaringType);
                    var instanceProperty = baseSingletonType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    var roleInstance = instanceProperty.GetValue(null);
                    parentModifierRole = ((IModifierBase)roleInstance).ModifierRole;
                }
                CustomOption option = new(attribute: attribute, fieldInfo: field, parentRole: parentRole, parentGhostRole: parentGhostRole, parentModifierRole: parentModifierRole);
                CustomOptions.Add(option);
            }
        }
        SuperNewRoles.Logger.Info($"[Splash] {CustomOptions.Count} CustomOptions loaded");
    }

    // 属性で指定された親フィールド名があるオプションについて、親オプションと紐付ける処理
    private static void LinkParentOptions()
    {
        SuperNewRoles.Logger.Info("[Splash] Linking parent options...");
        // 各カスタムオプションをフィールド名をキーとするディクショナリに変換してキャッシュ
        var taskOptionNames = new[]
        {
            nameof(CustomOptionTaskAttribute.CommonValue),
            nameof(CustomOptionTaskAttribute.LongValue),
            nameof(CustomOptionTaskAttribute.ShortValue)
        };

        var optionsByFieldName = CustomOptions
            .Where(o => !taskOptionNames.Contains(o.FieldInfo.Name))
            .ToDictionary(o => o.FieldInfo.Name);

        foreach (var option in CustomOptions)
        {
            if (!string.IsNullOrEmpty(option.Attribute.ParentFieldName))
            {
                if (CategoryByFieldName.TryGetValue(option.Attribute.ParentFieldName, out var category))
                {
                    category.AddOption(option);
                    Logger.Info($"オプションをカテゴリーに追加: {option.Name} -> {category.Name}");
                }
                else if (optionsByFieldName.TryGetValue(option.Attribute.ParentFieldName, out var parentOption))
                {
                    option.SetParentOption(parentOption);
                    Logger.Info($"親オプションを設定: {option.Name} -> {parentOption.Name}");
                }
                else
                {
                    Logger.Warning($"親オプションまたはカテゴリーが見つかりませんでした: {option.Attribute.ParentFieldName}");
                }
            }
        }
        SuperNewRoles.Logger.Info("[Splash] Parent options linked");
    }

    internal static void RegisterOptionCategory(CustomOptionCategory category)
    {
        OptionCategories.Add(category);
    }

    public static CustomOption? GetCustomOptionByFieldName(string fieldName)
    {
        return CustomOptions.FirstOrDefault(option => option.FieldInfo.Name == fieldName);
    }

    public static CustomOption? GetCustomOption<T>(System.Linq.Expressions.Expression<Func<T>> expression)
    {
        if (expression.Body is System.Linq.Expressions.MemberExpression memberExpression)
        {
            return GetCustomOptionByFieldName(memberExpression.Member.Name);
        }
        return null;
    }

    private static void SortAndAssignIntIds()
    {
        OptionsByIndex = CustomOptions.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < OptionsByIndex.Length; i++)
        {
            OptionsByIndex[i].IndexId = (ushort)i;
        }
    }
}

public class CustomOption
{
    public CustomOptionBaseAttribute Attribute { get; }
    public FieldInfo FieldInfo { get; }
    public string Name { get; }
    protected object _value_My;
    protected byte _selection_My;
    protected object _value_Host;
    protected byte _selection_Host;
    private bool _hasLocalSelection;
    private bool _hasHostSelection;
    private readonly object _defaultValue;
    private readonly byte _defaultSelection;

    private static bool IsRemoteClient()
    {
        try
        {
            return AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
        }
        catch
        {
            // In unit tests or non-AU environments, AmongUsClient may not initialize
            return false;
        }
    }
    public object Value => GetCurrentValue(IsRemoteClient());
    public byte Selection => GetCurrentSelection(IsRemoteClient());
    public byte MySelection => _selection_My;
    public string Id => Attribute.Id;
    public ushort IndexId { get; internal set; }
    public object[] Selections { get; }
    public RoleId? ParentRole { get; private set; }
    public GhostRoleId? ParentGhostRole { get; private set; }
    public ModifierRoleId? ParentModifierRole { get; private set; }
    public CustomOption? ParentOption { get; private set; }
    public List<CustomOption> ChildrenOption { get; } = new();
    public DisplayModeId DisplayMode { get; private set; } = DisplayModeId.All;
    public bool IsDefaultValue => Selection == _defaultSelection;
    public object DefaultValue => _defaultValue;
    public byte DefaultSelection => _defaultSelection;
    public bool IsTaskOption { get; }
    /// <summary>
    /// このオプションがブール値（true/false）のオプションかどうかを示します。
    /// CustomOptionBoolAttributeが設定されている場合にtrueを返します。
    /// </summary>
    public bool IsBooleanOption { get; }

    internal object GetCurrentValue(bool isRemoteClient)
    {
        if (isRemoteClient)
        {
            if (_hasHostSelection)
                return _value_Host;
            if (_hasLocalSelection)
                return _value_My;
        }
        else if (_hasLocalSelection)
        {
            return _value_My;
        }

        byte fallbackSelection = GetCurrentSelection(isRemoteClient);
        if (Selections.Length > 0 && fallbackSelection < Selections.Length)
            return Selections[fallbackSelection];

        return _defaultValue;
    }

    internal byte GetCurrentSelection(bool isRemoteClient)
    {
        if (isRemoteClient)
        {
            if (_hasHostSelection)
                return _selection_Host;
            if (_hasLocalSelection)
                return _selection_My;
        }
        else if (_hasLocalSelection)
        {
            return _selection_My;
        }

        return _defaultSelection;
    }

    public string GetCurrentSelectionString()
    {
        if (Attribute is CustomOptionFloatAttribute or CustomOptionIntAttribute or CustomOptionByteAttribute or CustomOptionSelectAttribute)
        {
            return UIHelper.FormatOptionValue(Value, this);
        }
        else if (Attribute is CustomOptionBoolAttribute boolAttr)
        {
            return ModTranslation.GetString(Selection == 0 ? "CustomOptionFalse" : "CustomOptionTrue");
        }
        return Selections[Selection].ToString();
    }

    public CustomOption(CustomOptionBaseAttribute attribute, FieldInfo fieldInfo, RoleId? parentRole = null, GhostRoleId? parentGhostRole = null, ModifierRoleId? parentModifierRole = null, bool isTaskOption = false)
    {
        try
        {
            Attribute = attribute ?? throw new ArgumentNullException(nameof(attribute));
            FieldInfo = fieldInfo ?? throw new ArgumentNullException(nameof(fieldInfo));

            Selections = attribute.GenerateSelections();
            var defaultSelection = attribute.GenerateDefaultSelection();
            Name = attribute.TranslationName;
            ParentRole = parentRole;
            ParentGhostRole = parentGhostRole;
            ParentModifierRole = parentModifierRole;
            IsBooleanOption = attribute is CustomOptionBoolAttribute;
            DisplayMode = attribute.DisplayMode;
            _defaultValue = Selections[defaultSelection];
            _defaultSelection = defaultSelection;
            IsTaskOption = isTaskOption;
            UpdateSelection(defaultSelection);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to create CustomOption: {attribute.TranslationName}");
            throw;
        }
    }

    public override string ToString()
    {
        return $"{Name} ({Id})";
    }

    public virtual void UpdateSelection(byte value)
        => SetSelection(value, hostSelection: IsRemoteClient());

    internal void RestoreLocalSelection(byte value) => SetSelection(value, hostSelection: false);

    private void SetSelection(byte value, bool hostSelection)
    {
        if (value >= Selections.Length)
        {
            Logger.Warning($"Invalid selection value {value} for option {Id}. Using default.");
            value = DefaultSelection;
        }

        try
        {
            if (hostSelection)
            {
                _selection_Host = value;
                _value_Host = Selections[value];
                _hasHostSelection = true;
            }
            else
            {
                _selection_My = value;
                _value_My = Selections[value];
                _hasLocalSelection = true;
            }
            if (hostSelection || !IsRemoteClient() || !_hasHostSelection)
                ApplyValueToField(Value);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to update option {Id}: {ex.Message}");
            throw;
        }
    }

    internal void ApplyLocalSelectionToField()
    {
        if (!_hasLocalSelection)
            return;

        // OnBecomeHost の実行中は接続状態の切替タイミングに依存せず、
        // 新ホスト自身が保持しているローカル値を明示的に反映する。
        ApplyValueToField(_value_My);
    }

    private void ApplyValueToField(object value)
    {
        if (!IsTaskOption)
            FieldInfo.SetValue(null, value);

        // 値が変更されたときにイベントを発火
        if (Attribute is CustomOptionNumericAttribute<int> intAttr)
        {
            intAttr.OnValueChanged((int)value);
        }
        else if (Attribute is CustomOptionNumericAttribute<float> floatAttr)
        {
            floatAttr.OnValueChanged((float)value);
        }
        else if (Attribute is CustomOptionNumericAttribute<byte> byteAttr)
        {
            byteAttr.OnValueChanged((byte)value);
        }
    }

    public void SetParentOption(CustomOption parent)
    {
        ParentOption = parent;
        parent.ChildrenOption.Add(this);
    }

    public bool ShouldDisplay()
    {        // 親オプションがある場合、親オプションの値をチェック
        if (ParentOption != null)
        {
            // ParentActiveValueが設定されている場合、親の値がそれと一致するかチェック
            if (Attribute.ParentActiveValue != null)
            {
                // 親の値が指定された値と一致しない場合は表示しない
                if (!ParentOption.Value.Equals(Attribute.ParentActiveValue))
                {
                    return false;
                }
            }
            else if (ParentOption.Selection == 0)
            {
                return false;
            }

            // 親オプションをチェック
            var parent = ParentOption;
            while (parent != null)
            {
                // 親オプションが無効（Selectionが0）ならfalse
                if (!parent.ShouldDisplay())
                    return false;
                parent = parent.ParentOption;
            }
        }

        return Modules.DisplayMode.HasMode(
            Modules.DisplayMode.GetCurrentMode(),
            this.DisplayMode);
    }

    public void SetDisplayMode(DisplayModeId mode)
    {
        DisplayMode = mode;
    }
}

public static class RoleOptionManager
{
    // 遅延同期用のディクショナリとLateTaskを追加
    public static readonly Dictionary<RoleId, LateTask> DelayedSyncTasks = new();
    public static readonly Dictionary<ModifierRoleId, LateTask> DelayedSyncTasksModifier = new();
    public static readonly Dictionary<GhostRoleId, LateTask> DelayedSyncTasksGhost = new(); // GhostRole用 RoleId -> GhostRoleId
    private static readonly float SyncDelay = 0.5f; // 0.5秒の遅延
    internal static bool HasPendingSync =>
        DelayedSyncTasks.Count != 0 || DelayedSyncTasksModifier.Count != 0 || DelayedSyncTasksGhost.Count != 0;

    internal static void CancelPendingSync()
    {
        Cancel(DelayedSyncTasks);
        Cancel(DelayedSyncTasksModifier);
        Cancel(DelayedSyncTasksGhost);

        static void Cancel<TKey>(Dictionary<TKey, LateTask> tasks) where TKey : notnull
        {
            foreach (var task in tasks.Values) task.Cancel();
            tasks.Clear();
        }
    }

    public static List<ExclusivityData> LocalExclusivitySettings { get; } = new();
    public static List<ExclusivityData> HostExclusivitySettings { get; } = new();

    internal static bool IsRemoteClient()
    {
        try
        {
            return AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
        }
        catch
        {
            // In unit tests or non-AU environments, AmongUsClient may not initialize
            return false;
        }
    }

    private static List<ExclusivityData> GetWritableExclusivitySettings()
    {
        return IsRemoteClient() ? HostExclusivitySettings : LocalExclusivitySettings;
    }

    public class RoleOption
    {
        internal byte LocalNumberOfCrews { get => _numberOfCrews_My; set => _numberOfCrews_My = value; }
        internal int LocalPercentage { get => _percentage_My; set => _percentage_My = value; }

        public RoleId RoleId { get; }
        public AssignedTeamType AssignTeam { get; }
        private byte _numberOfCrews_My;
        private byte _numberOfCrews_Host;
        private int _percentage_My;
        private int _percentage_Host;
        public byte NumberOfCrews
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _numberOfCrews_Host : _numberOfCrews_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _numberOfCrews_Host = value;
                }
                else
                {
                    _numberOfCrews_My = value;
                }
            }
        }
        public int Percentage
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _percentage_Host : _percentage_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _percentage_Host = value;
                }
                else
                {
                    _percentage_My = value;
                    // ホストの場合は、変更を他のプレイヤーに同期
                }
            }
        }
        public CustomOption[] Options { get; }
        public Color32 RoleColor { get; }
        public RoleOption(RoleId roleId, byte numberOfCrews, int percentage, CustomOption[] options)
        {
            RoleId = roleId;
            _numberOfCrews_My = numberOfCrews;
            _percentage_My = percentage;
            Options = options;
            // ロールの色情報を取得
            var roleBase = CustomRoleManager.AllRoles.FirstOrDefault(r => r.Role == roleId);
            if (roleBase == null)
                throw new Exception($"Role {roleId} not found");
            RoleColor = roleBase?.RoleColor ?? new Color32(255, 255, 255, 255);
            AssignTeam = roleBase?.AssignedTeam ?? AssignedTeamType.Crewmate;
        }

        public void UpdateValues(byte numberOfCrews, int percentage)
        {
            bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
            if (isHost)
            {
                _numberOfCrews_Host = numberOfCrews;
                _percentage_Host = percentage;
            }
            else
            {
                _numberOfCrews_My = numberOfCrews;
                _percentage_My = percentage;
            }
        }
    }
    public class ModifierRoleOption
    {
        internal byte LocalNumberOfCrews { get => _numberOfCrews_My; set => _numberOfCrews_My = value; }
        internal int LocalPercentage { get => _percentage_My; set => _percentage_My = value; }
        internal int LocalMaxImpostors { get => _maxImpostors_My; set => _maxImpostors_My = value; }
        internal int LocalImpostorChance { get => _impostorChance_My; set => _impostorChance_My = value; }
        internal int LocalMaxNeutrals { get => _maxNeutrals_My; set => _maxNeutrals_My = value; }
        internal int LocalNeutralChance { get => _neutralChance_My; set => _neutralChance_My = value; }
        internal int LocalMaxCrewmates { get => _maxCrewmates_My; set => _maxCrewmates_My = value; }
        internal int LocalCrewmateChance { get => _crewmateChance_My; set => _crewmateChance_My = value; }

        public ModifierRoleId ModifierRoleId { get; }
        private byte _numberOfCrews_My;
        private byte _numberOfCrews_Host;
        private int _percentage_My;
        private int _percentage_Host;
        public byte NumberOfCrews
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _numberOfCrews_Host : _numberOfCrews_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _numberOfCrews_Host = value;
                }
                else
                {
                    _numberOfCrews_My = value;
                }
            }
        }
        public int Percentage
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _percentage_Host : _percentage_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _percentage_Host = value;
                }
                else
                {
                    _percentage_My = value;
                    // ホストの場合は、変更を他のプレイヤーに同期
                }
            }
        }
        public CustomOption[] Options { get; }
        public Color32 RoleColor { get; }
        internal List<RoleId> LocalAssignFilterList { get; set; } = new();
        internal List<RoleId> HostAssignFilterList { get; set; } = new();
        public List<RoleId> AssignFilterList
        {
            get => IsRemoteClient() ? HostAssignFilterList : LocalAssignFilterList;
            set { if (IsRemoteClient()) HostAssignFilterList = value; else LocalAssignFilterList = value; }
        }
        private int _maxImpostors_My;
        private int _maxImpostors_Host;
        public int MaxImpostors
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _maxImpostors_Host : _maxImpostors_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _maxImpostors_Host = value;
                }
                else
                {
                    _maxImpostors_My = value;
                }
            }
        }
        private int _impostorChance_My;
        private int _impostorChance_Host;
        public int ImpostorChance
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _impostorChance_Host : _impostorChance_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _impostorChance_Host = value;
                }
                else
                {
                    _impostorChance_My = value;
                }
            }
        }
        private int _maxNeutrals_My;
        private int _maxNeutrals_Host;
        public int MaxNeutrals
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _maxNeutrals_Host : _maxNeutrals_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _maxNeutrals_Host = value;
                }
                else
                {
                    _maxNeutrals_My = value;
                }
            }
        }
        private int _neutralChance_My;
        private int _neutralChance_Host;
        public int NeutralChance
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _neutralChance_Host : _neutralChance_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _neutralChance_Host = value;
                }
                else
                {
                    _neutralChance_My = value;
                }
            }
        }
        private int _maxCrewmates_My;
        private int _maxCrewmates_Host;
        public int MaxCrewmates
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _maxCrewmates_Host : _maxCrewmates_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _maxCrewmates_Host = value;
                }
                else
                {
                    _maxCrewmates_My = value;
                }
            }
        }
        private int _crewmateChance_My;
        private int _crewmateChance_Host;
        public int CrewmateChance
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _crewmateChance_Host : _crewmateChance_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _crewmateChance_Host = value;
                }
                else
                {
                    _crewmateChance_My = value;
                }
            }
        }
        public ModifierRoleOption(ModifierRoleId modifierRoleId, byte numberOfCrews, int percentage, CustomOption[] options)
        {
            ModifierRoleId = modifierRoleId;
            _numberOfCrews_My = numberOfCrews;
            _percentage_My = percentage;
            Options = options;
            // ロールの色情報を取得
            var roleBase = CustomRoleManager.AllModifiers.FirstOrDefault(r => r.ModifierRole == modifierRoleId);
            if (roleBase == null)
                throw new Exception($"Role {modifierRoleId} not found");
            RoleColor = roleBase?.RoleColor ?? new Color32(255, 255, 255, 255);
            // AssignFilterが有効な場合は初期値をセット
            if (roleBase != null && roleBase.AssignFilter)
            {
                AssignFilterList = new List<RoleId>();
            }
        }

        public void UpdateValues(byte numberOfCrews, int percentage, int maxImpostors, int impostorChance, int maxNeutrals, int neutralChance, int maxCrewmates, int crewmateChance)
        {
            bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
            if (isHost)
            {
                _numberOfCrews_Host = numberOfCrews;
                _percentage_Host = percentage;
                _maxImpostors_Host = maxImpostors;
                _impostorChance_Host = impostorChance;
                _maxNeutrals_Host = maxNeutrals;
                _neutralChance_Host = neutralChance;
                _maxCrewmates_Host = maxCrewmates;
                _crewmateChance_Host = crewmateChance;
            }
            else
            {
                _numberOfCrews_My = numberOfCrews;
                _percentage_My = percentage;
                _maxImpostors_My = maxImpostors;
                _impostorChance_My = impostorChance;
                _maxNeutrals_My = maxNeutrals;
                _neutralChance_My = neutralChance;
                _maxCrewmates_My = maxCrewmates;
                _crewmateChance_My = crewmateChance;
            }
        }
    }
    public class GhostRoleOption
    {
        internal byte LocalNumberOfCrews { get => _numberOfCrews_My; set => _numberOfCrews_My = value; }
        internal int LocalPercentage { get => _percentage_My; set => _percentage_My = value; }

        public GhostRoleId RoleId { get; } // RoleId -> GhostRoleId
        private byte _numberOfCrews_My;
        private byte _numberOfCrews_Host;
        private int _percentage_My;
        private int _percentage_Host;
        public byte NumberOfCrews
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _numberOfCrews_Host : _numberOfCrews_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _numberOfCrews_Host = value;
                }
                else
                {
                    _numberOfCrews_My = value;
                }
            }
        }
        public int Percentage
        {
            get => (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) ? _percentage_Host : _percentage_My;
            set
            {
                bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
                if (isHost)
                {
                    _percentage_Host = value;
                }
                else
                {
                    _percentage_My = value;
                    // ホストの場合は、変更を他のプレイヤーに同期
                }
            }
        }
        public CustomOption[] Options { get; }
        public Color32 RoleColor { get; }
        public GhostRoleOption(GhostRoleId roleId, byte numberOfCrews, int percentage, CustomOption[] options) // RoleId -> GhostRoleId
        {
            RoleId = roleId;
            _numberOfCrews_My = numberOfCrews;
            _percentage_My = percentage;
            Options = options;
            // ロールの色情報を取得
            var roleBase = CustomRoleManager.AllGhostRoles.FirstOrDefault(r => r.Role == roleId);
            if (roleBase == null)
                throw new Exception($"GhostRole {roleId} not found");
            RoleColor = roleBase?.RoleColor ?? new Color32(255, 255, 255, 255);
        }

        public void UpdateValues(byte numberOfCrews, int percentage)
        {
            bool isHost = AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost;
            if (isHost)
            {
                _numberOfCrews_Host = numberOfCrews;
                _percentage_Host = percentage;
            }
            else
            {
                _numberOfCrews_My = numberOfCrews;
                _percentage_My = percentage;
            }
        }
    }

    public static RoleOption[] RoleOptions { get; private set; }
    public static ModifierRoleOption[] ModifierRoleOptions { get; private set; }
    public static GhostRoleOption[] GhostRoleOptions { get; private set; } // GhostRole用
    public static List<ExclusivityData> ExclusivitySettings => IsRemoteClient() ? HostExclusivitySettings : LocalExclusivitySettings;

    // キャッシュ用のディクショナリ
    private static Dictionary<ushort, RoleOption> _roleOptionsByByte = new();
    private static Dictionary<ModifierRoleId, ModifierRoleOption> _modifierRoleOptionsById = new();
    private static Dictionary<ushort, GhostRoleOption> _ghostRoleOptionsByByte = new();

    /// <summary>
    /// RoleIdをbyteにキャストしたものからRoleOptionを取得します
    /// </summary>
    /// <param name="roleIdByte">RoleIdをbyteにキャストした値</param>
    /// <returns>対応するRoleOption、見つからない場合はnull</returns>
    public static RoleOption? GetRoleOption(RoleId role)
    {
        return _roleOptionsByByte.TryGetValue((ushort)role, out var roleOption) ? roleOption : null;
    }

    // 一括同期では単一ビットの位置を送る。None (0) はどのビット位置とも重ならない 32 になる。
    internal static byte ModifierSyncKey(ModifierRoleId id)
        => (byte)System.Numerics.BitOperations.TrailingZeroCount(unchecked((uint)id));

    public static ModifierRoleOption? GetModifierRoleOption(ModifierRoleId modifierRoleId)
    {
        return _modifierRoleOptionsById.TryGetValue(modifierRoleId, out var modifierRoleOption) ? modifierRoleOption : null;
    }

    /// <summary>
    /// GhostRoleIdをbyteにキャストしたものからGhostRoleOptionを取得します
    /// </summary>
    /// <param name="ghostRoleIdByte">GhostRoleIdをbyteにキャストした値</param>
    /// <returns>対応するGhostRoleOption、見つからない場合はnull</returns>
    public static GhostRoleOption? GetGhostRoleOption(GhostRoleId ghostRoleId)
    {
        return _ghostRoleOptionsByByte.TryGetValue((ushort)ghostRoleId, out var ghostRoleOption) ? ghostRoleOption : null;
    }

    public static bool TryGetRoleOption(RoleId roleId, out RoleOption roleOption)
    {
        return _roleOptionsByByte.TryGetValue((ushort)roleId, out roleOption);
    }

    public static bool TryGetModifierRoleOption(ModifierRoleId modifierRoleId, out ModifierRoleOption modifierRoleOption)
    {
        return _modifierRoleOptionsById.TryGetValue(modifierRoleId, out modifierRoleOption);
    }

    public static bool TryGetGhostRoleOption(GhostRoleId ghostRoleId, out GhostRoleOption ghostRoleOption)
    {
        return _ghostRoleOptionsByByte.TryGetValue((ushort)ghostRoleId, out ghostRoleOption);
    }

    /// <summary>
    /// キャッシュを更新します。RoleOptionLoadの後に呼び出される必要があります。
    /// </summary>
    private static void UpdateCaches()
    {
        // RoleOptionsのキャッシュを更新
        _roleOptionsByByte.Clear();
        if (RoleOptions != null)
        {
            foreach (var roleOption in RoleOptions)
            {
                _roleOptionsByByte[(byte)roleOption.RoleId] = roleOption;
            }
        }

        // ModifierRoleOptionsのキャッシュを更新
        _modifierRoleOptionsById.Clear();
        if (ModifierRoleOptions != null)
        {
            foreach (var modifierRoleOption in ModifierRoleOptions)
            {
                _modifierRoleOptionsById[modifierRoleOption.ModifierRoleId] = modifierRoleOption;
            }
        }

        // GhostRoleOptionsのキャッシュを更新
        _ghostRoleOptionsByByte.Clear();
        if (GhostRoleOptions != null)
        {
            foreach (var ghostRoleOption in GhostRoleOptions)
            {
                _ghostRoleOptionsByByte[(byte)ghostRoleOption.RoleId] = ghostRoleOption;
            }
        }
    }

    [CustomRPC]
    public static void RpcSyncRoleOption(RoleId roleId, byte numberOfCrews, int percentage)
    {
        var roleOption = RoleOptions.FirstOrDefault(o => o.RoleId == roleId);
        if (roleOption == null)
        {
            Logger.Warning($"ロールオプションが見つかりません: {roleId}");
            return;
        }
        bool changed = roleOption.NumberOfCrews != numberOfCrews || roleOption.Percentage != percentage;
        roleOption.UpdateValues(numberOfCrews, percentage);
        if (changed)
            SnrSettingChangeNotifier.NotifyRoleOptionChanged(roleOption, SnrSettingChangeNotifier.ShouldPlayRemoteSound());
    }

    [CustomRPC]
    public static void RpcSyncModifierRoleOption(ModifierRoleId modifierRoleId, byte numberOfCrews, int percentage, int maxImpostors, int impostorChance, int maxNeutrals, int neutralChance, int maxCrewmates, int crewmateChance)
    {
        var roleOption = ModifierRoleOptions.FirstOrDefault(o => o.ModifierRoleId == modifierRoleId);
        if (roleOption == null)
        {
            Logger.Warning($"モディファイアロールオプションが見つかりません: {modifierRoleId}");
            return;
        }
        var changedSettings = SnrSettingChangeNotifier.GetChangedModifierSettings(roleOption, numberOfCrews, percentage, maxImpostors, impostorChance, maxNeutrals, neutralChance, maxCrewmates, crewmateChance).ToArray();
        bool playSound = SnrSettingChangeNotifier.ShouldPlayRemoteSound();
        roleOption.UpdateValues(numberOfCrews, percentage, maxImpostors, impostorChance, maxNeutrals, neutralChance, maxCrewmates, crewmateChance);
        foreach (var changedSetting in changedSettings)
            SnrSettingChangeNotifier.NotifyModifierRoleSettingChanged(roleOption, changedSetting.Label, changedSetting.Value, playSound);
    }

    /// <summary>
    /// 遅延付きでロールオプションを同期します。
    /// 同じロールに対する複数の変更は、最後の変更のみが送信されます。
    /// </summary>
    /// <param name="roleId">ロールID</param>
    /// <param name="numberOfCrews">クルー数</param>
    /// <param name="percentage">確率</param>
    public static void RpcSyncRoleOptionDelay(RoleId roleId, byte numberOfCrews, int percentage)
    {
        QueueRoleSync(DelayedSyncTasks, roleId, "SyncRoleOption", () =>
        {
            var opt = RoleOptions.FirstOrDefault(o => o.RoleId == roleId);
            if (opt == null) return;
            RpcSyncRoleOption(roleId, opt.NumberOfCrews, opt.Percentage);
        });
    }

    public static void RpcSyncModifierRoleOptionDelay(ModifierRoleId modifierRoleId, byte numberOfCrews, int percentage)
    {
        QueueRoleSync(DelayedSyncTasksModifier, modifierRoleId, "SyncModifierRoleOption", () =>
        {
            var opt = ModifierRoleOptions.FirstOrDefault(o => o.ModifierRoleId == modifierRoleId);
            if (opt == null) return;
            RpcSyncModifierRoleOption(modifierRoleId, opt.NumberOfCrews, opt.Percentage, opt.MaxImpostors, opt.ImpostorChance, opt.MaxNeutrals, opt.NeutralChance, opt.MaxCrewmates, opt.CrewmateChance);
        });
    }

    public static void RpcSyncGhostRoleOptionDelay(GhostRoleId roleId, byte numberOfCrews, int percentage)
    {
        QueueRoleSync(DelayedSyncTasksGhost, roleId, "SyncGhostRoleOption", () =>
        {
            var opt = GhostRoleOptions.FirstOrDefault(o => o.RoleId == roleId);
            if (opt == null) return;
            RpcSyncGhostRoleOption(roleId, opt.NumberOfCrews, opt.Percentage);
        });
    }

    private static void QueueRoleSync<TKey>(Dictionary<TKey, LateTask> tasks, TKey key, string name, Action send)
        where TKey : notnull
    {
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
        if (tasks.TryGetValue(key, out var pending))
        {
            pending.UpdateDelay(SyncDelay);
            return;
        }

        LateTask task = null;
        task = new LateTask(() =>
        {
            // Cancel はフレーム末に反映されるため、前のロビーの処理で新しい予約を消さない。
            if (!tasks.TryGetValue(key, out var current) || !ReferenceEquals(current, task)) return;
            tasks.Remove(key);
            if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost) send();
        }, SyncDelay, $"{name}_{key}");
        tasks[key] = task;
    }

    [CustomRPC]
    public static void RpcSyncGhostRoleOption(GhostRoleId roleId, byte numberOfCrews, int percentage) // RoleId -> GhostRoleId
    {
        var roleOption = GhostRoleOptions.FirstOrDefault(o => o.RoleId == roleId);
        if (roleOption == null)
        {
            Logger.Warning($"ゴーストロールオプションが見つかりません: {roleId}");
            return;
        }
        bool changed = roleOption.NumberOfCrews != numberOfCrews || roleOption.Percentage != percentage;
        roleOption.UpdateValues(numberOfCrews, percentage);
        if (changed)
            SnrSettingChangeNotifier.NotifyGhostRoleOptionChanged(roleOption, SnrSettingChangeNotifier.ShouldPlayRemoteSound());
    }

    [CustomRPC]
    public static void _RpcSyncRoleOptionsAll(Dictionary<byte, (byte, int)> options)
    {
        foreach (var roleOption in RoleOptions)
        {
            if (options.TryGetValue((byte)roleOption.RoleId, out var values))
            {
                roleOption.UpdateValues(values.Item1, values.Item2);
            }
        }
    }
    // 旧方式と引数の型が同じため、RPC名で同期キーの違いを識別する。
    [CustomRPC]
    public static void _RpcSyncModifierRoleOptionsByBitIndex(Dictionary<byte, (byte, int, int, int, int, int, int, int)> options)
    {
        foreach (var modifierRoleOption in ModifierRoleOptions)
        {
            if (options.TryGetValue(ModifierSyncKey(modifierRoleOption.ModifierRoleId), out var values))
            {
                modifierRoleOption.UpdateValues(values.Item1, values.Item2, values.Item3, values.Item4, values.Item5, values.Item6, values.Item7, values.Item8);
            }
        }
    }
    [CustomRPC]
    public static void _RpcSyncGhostRoleOptionsAll(Dictionary<byte, (byte, int)> options) // GhostRole用
    {
        foreach (var ghostRoleOption in GhostRoleOptions)
        {
            if (options.TryGetValue((byte)ghostRoleOption.RoleId, out var values))
            {
                ghostRoleOption.UpdateValues(values.Item1, values.Item2);
            }
        }
    }

    [CustomRPC]
    public static void RpcSyncExclusivitySettings(ExclusivitySettingsRpcData data, bool notifyChanges)
    {
        var oldSettings = notifyChanges
            ? ExclusivitySettings
                .Select(setting => new ExclusivitySettingSnapshot(setting.MaxAssign, setting.Roles.ToArray()))
                .ToArray()
            : Array.Empty<ExclusivitySettingSnapshot>();
        var newSettings = data?.Settings?.ToArray() ?? Array.Empty<ExclusivitySettingRpcData>();

        ClearExclusivitySettings();

        foreach (var setting in newSettings)
        {
            AddExclusivitySetting(setting.MaxAssign, setting.Roles?.ToArray() ?? Array.Empty<string>());
        }

        if (notifyChanges)
            NotifyChangedExclusivitySettings(oldSettings, newSettings);
        ExclusivityOptionMenu.RefreshDisplayedMenu();
    }

    private static void NotifyChangedExclusivitySettings(
        IReadOnlyList<ExclusivitySettingSnapshot> oldSettings,
        IReadOnlyList<ExclusivitySettingRpcData> newSettings)
    {
        int maxCount = Math.Max(oldSettings.Count, newSettings.Count);
        bool playSound = SnrSettingChangeNotifier.ShouldPlayRemoteSound();

        for (int i = 0; i < maxCount; i++)
        {
            ExclusivitySettingSnapshot? oldSetting = i < oldSettings.Count ? oldSettings[i] : null;
            var newSetting = i < newSettings.Count ? newSettings[i] : null;
            if (newSetting == null) continue;

            if (!oldSetting.HasValue || oldSetting.Value.MaxAssign != newSetting.MaxAssign)
            {
                SnrSettingChangeNotifier.NotifyExclusivitySettingsChanged(
                    i,
                    ModTranslation.GetString("ExclusivityOptionMenuMaxText"),
                    newSetting.MaxAssign.ToString(),
                    playSound);
            }

            var newRoles = newSetting.Roles?
                .Select(role => Enum.Parse<RoleId>(role))
                .ToList() ?? new List<RoleId>();
            var oldRoles = oldSetting.HasValue ? oldSetting.Value.Roles : Array.Empty<RoleId>();
            if (!oldSetting.HasValue || !oldRoles.SequenceEqual(newRoles))
            {
                SnrSettingChangeNotifier.NotifyExclusivitySettingsChanged(
                    i,
                    ModTranslation.GetString("ExclusivityOptionMenuAssignedRoleText"),
                    FormatExclusivityAssignedRoles(newRoles),
                    playSound);
            }
        }
    }

    private static string FormatExclusivityAssignedRoles(IReadOnlyCollection<RoleId> roles)
    {
        return roles.Count == 0
            ? ModTranslation.GetString("HelpMenu.Exclusivity.Empty")
            : string.Join(", ", roles.Select(role => ModTranslation.GetString(role.ToString())));
    }

    private readonly struct ExclusivitySettingSnapshot
    {
        public int MaxAssign { get; }
        public RoleId[] Roles { get; }

        public ExclusivitySettingSnapshot(int maxAssign, RoleId[] roles)
        {
            MaxAssign = maxAssign;
            Roles = roles;
        }
    }

    // 辞書の件数(int)を除いた本体をカスタム設定と同じ900バイト以内に収める。
    // 役職・幽霊役職はIDと人数と確率、モディファイアはさらに陣営別の設定6個。
    internal const int RoleEntryBytes = 2 * sizeof(byte) + sizeof(int);
    internal const int ModifierEntryBytes = RoleEntryBytes + 6 * sizeof(int);

    internal static IEnumerable<Dictionary<byte, T>> BuildRoleSyncChunks<T>(Dictionary<byte, T> options, int entryBytes)
    {
        int limit = 900 / entryBytes;
        if (options.Count <= limit)
        {
            yield return options;
            yield break;
        }
        foreach (var chunk in options.Chunk(limit))
            yield return chunk.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public static void RpcSyncRoleOptionsAll()
    {
        var roleOptions = RoleOptions.ToDictionary(
            o => (byte)o.RoleId,
            o => (o.NumberOfCrews, o.Percentage));
        foreach (var chunk in BuildRoleSyncChunks(roleOptions, RoleEntryBytes))
            _RpcSyncRoleOptionsAll(chunk);
        var modifierRoleOptions = ModifierRoleOptions.ToDictionary(
            o => ModifierSyncKey(o.ModifierRoleId),
            o => (o.NumberOfCrews, o.Percentage, o.MaxImpostors, o.ImpostorChance, o.MaxNeutrals, o.NeutralChance, o.MaxCrewmates, o.CrewmateChance));
        foreach (var chunk in BuildRoleSyncChunks(modifierRoleOptions, ModifierEntryBytes))
            _RpcSyncModifierRoleOptionsByBitIndex(chunk);
        var ghostRoleOptions = GhostRoleOptions.ToDictionary( // GhostRole用
            o => (byte)o.RoleId,
            o => (o.NumberOfCrews, o.Percentage));
        foreach (var chunk in BuildRoleSyncChunks(ghostRoleOptions, RoleEntryBytes))
            _RpcSyncGhostRoleOptionsAll(chunk);
        RpcSyncExclusivitySettingsAll();
        SyncAssignFilters();
    }

    internal static void SyncAssignFilters()
    {
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
        var data = new AssignFiltersRpcData();
        foreach (var option in ModifierRoleOptions)
            if (option.LocalAssignFilterList.Count > 0)
                data.Modifiers[option.ModifierRoleId] = option.LocalAssignFilterList;
        foreach (var category in CustomOptionManager.OptionCategories)
            if (category.HasModifierAssignFilter && category.LocalModifierAssignFilter.Count > 0)
                data.Categories[category.Name] = category.LocalModifierAssignFilter;
        RpcSyncAssignFilters(data);
    }

    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    public static void RpcSyncAssignFilters(AssignFiltersRpcData data)
    {
        foreach (var option in ModifierRoleOptions)
            option.HostAssignFilterList = data.Modifiers.TryGetValue(option.ModifierRoleId, out var roles) ? roles : new();
        foreach (var category in CustomOptionManager.OptionCategories.Where(c => c.HasModifierAssignFilter))
            category.HostModifierAssignFilter = data.Categories.TryGetValue(category.Name, out var roles) ? roles : new();
        SuperNewRoles.CustomOptions.ModifierOptionMenu.RefreshOpenAssignFilter();
    }

    public static void RpcSyncExclusivitySettingsAll(bool notifyChanges = false)
    {
        if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost)
            return;

        RpcSyncExclusivitySettings(new ExclusivitySettingsRpcData(ExclusivitySettings), notifyChanges);
    }

    public static void RoleOptionLoad()
    {
        // パフォーマンス向上のため、カスタムオプションを一度だけ取得
        var customOptions = CustomOptionManager.CustomOptions; // IReadOnlyListではなく直接Listを使用

        // RoleIdがNoneでなく、Vanillaロールでないロールだけを集める
        var validRoles = CustomRoleManager.AllRoles
            .Where(role => role.Role != RoleId.None && !role.IsVanillaRole)
            .OrderBy(role => role.OptionTeam)  // まずOptionTeamで並び替え
            .ThenBy(role => role.Role);        // 次にRoleIdで並び替え

        // 各ロールに対応するカスタムオプションをフィルタリングしてRoleOptionを生成
        RoleOptions = validRoles
            .Select(role =>
            {
                // CustomOptionsの順序を保持したまま、該当するロールのオプションを取得
                var optionsForRole = customOptions
                    .Where(option => option.ParentRole == role.Role) // GhostRoleでないもののみ
                    .OrderBy(option => customOptions.IndexOf(option))  // CustomOptionsの順序を維持
                    .ToArray();
                return new RoleOption(role.Role, 0, 0, optionsForRole);
            })
            .ToArray();

        var validModifiers = CustomRoleManager.AllModifiers
            .Where(role => role.ModifierRole != ModifierRoleId.None)
            .OrderBy(role => role.ModifierRole)
            .ThenBy(role => role.ModifierRole)
            .ToArray();
        ModifierRoleOptions = validModifiers
            .Select(role =>
            {
                var optionsForRole = customOptions
                    .Where(option => option.ParentModifierRole == role.ModifierRole)
                    .ToArray();
                return new ModifierRoleOption(role.ModifierRole, 0, 0, optionsForRole);
            })
            .ToArray();

        // GhostRoleのオプションを読み込む
        var validGhostRoles = CustomRoleManager.AllGhostRoles
            .Where(role => role.Role != GhostRoleId.None && !role.IsVanillaRole)
            .OrderBy(role => role.Role); // RoleIdで並び替え
        GhostRoleOptions = validGhostRoles
            .Select(role =>
            {
                var optionsForRole = customOptions
                    .Where(option => option.ParentGhostRole == role.Role) // Use ParentGhostRole
                    .OrderBy(option => customOptions.IndexOf(option))
                    .ToArray();
                return new GhostRoleOption(role.Role, 0, 0, optionsForRole);
            })
            .ToArray();

        UpdateCaches();
    }

    public static void AddExclusivitySetting(int maxAssign, string[] roles)
    {
        GetWritableExclusivitySettings().Add(new ExclusivityData(maxAssign, roles));
    }

    public static void ClearExclusivitySettings()
    {
        GetWritableExclusivitySettings().Clear();
    }

    public static void AddLocalExclusivitySetting(int maxAssign, string[] roles)
    {
        LocalExclusivitySettings.Add(new ExclusivityData(maxAssign, roles));
    }

    public static void ClearLocalExclusivitySettings()
    {
        LocalExclusivitySettings.Clear();
    }

    public static void AddHostExclusivitySetting(int maxAssign, string[] roles)
    {
        HostExclusivitySettings.Add(new ExclusivityData(maxAssign, roles));
    }

    public static void ClearHostExclusivitySettings()
    {
        HostExclusivitySettings.Clear();
    }

    /// <summary>
    /// 排他設定を適用します。
    /// 役職がアサインされた際に、同じ排他グループ内の他の役職をアサインテーブルから除外します。
    /// 最大数が0のグループは最初から除外対象です（まだ何もアサインされていない場合も除外します）。
    /// </summary>
    /// <param name="assignedRoleIds">既にアサインされた役職のIDリスト</param>
    /// <param name="ticketsToUpdate">更新するチケットリスト</param>
    public static void ApplyExclusivitySettings(List<RoleId> assignedRoleIds, List<AssignTickets>[] ticketsToUpdatesNotHandred, List<AssignTickets>[] ticketsToUpdatesHundred)
    {
        if (ExclusivitySettings.Count == 0 || ticketsToUpdatesNotHandred.Length == 0 || ticketsToUpdatesHundred.Length == 0)
            return;

        // チケットを削除する役職IDのセットを作成
        HashSet<RoleId> rolesToRemove = new();

        // 各排他設定をチェック
        foreach (var exclusivity in ExclusivitySettings)
        {
            // この排他グループ内の既にアサインされた役職の数をカウント
            var assignedInGroupCount = exclusivity.Roles.Count(roleId => assignedRoleIds.Contains(roleId));

            // 設定された最大数に達した場合、このグループの残りの役職をアサインから除外
            if (assignedInGroupCount >= exclusivity.MaxAssign)
            {
                foreach (var roleId in exclusivity.Roles)
                {
                    rolesToRemove.Add(roleId);
                }
            }
        }

        // 除外すべき役職のチケットをリストから削除
        if (rolesToRemove.Count > 0)
        {
            foreach (var ticketsToUpdate in ticketsToUpdatesNotHandred)
            {
                ticketsToUpdate.RemoveAll(ticket => rolesToRemove.Contains(ticket.RoleOption.RoleId));
            }
            foreach (var ticketsToUpdate in ticketsToUpdatesHundred)
            {
                ticketsToUpdate.RemoveAll(ticket => rolesToRemove.Contains(ticket.RoleOption.RoleId));
            }
        }
    }
}

public static partial class CustomOptionSaver
{
    private static readonly IOptionStorage Storage;
    internal const byte CurrentVersion = 1;
    /// <summary>
    /// 保存できるプリセットスロット数（0〜MaxPresetCount-1 が有効）
    /// </summary>
    public const int MaxPresetCount = int.MaxValue;
    private static int currentPreset = 0;
    public static bool IsLoaded { get; private set; } = false;
    public static Dictionary<int, string> presetNames = new();
    public static IReadOnlyDictionary<int, string> PresetNames => presetNames;

    public static int CurrentPreset
    {
        get => currentPreset;
        set => currentPreset = value;
    }

    public static string GetPresetName(int preset)
    {
        if (presetNames.TryGetValue(preset, out var name))
        {
            return name;
        }
        return ModTranslation.GetString("PresetDefault", preset + 1);
    }

    public static bool SetPresetName(int preset, string name)
    {
        if (preset < 0 || preset >= MaxPresetCount) return false;
        if (!presetNames.ContainsKey(preset) && presetNames.Count >= PresetRawDataLimits.MaxPresetNames)
        {
            Logger.Warning($"No free preset name slot available (max {PresetRawDataLimits.MaxPresetNames}).");
            return false;
        }
        if (!PresetRawDataLimits.IsPresetNameWithinLimits(name))
        {
            Logger.Warning("Preset name is too long.");
            return false;
        }
        presetNames[preset] = name;
        return true;
    }

    public static void RemovePreset(int preset) => RemovePreset(preset, Storage);
    public static string TryRemovePreset(int preset) => RemovePreset(preset, Storage);
    internal static string TryRemovePreset(int preset, string displayedName) => RemovePreset(preset, Storage, displayedName);

    internal static string RemovePreset(int preset, IOptionStorage storage, string displayedName = null)
    {
        try
        {
            using var presetLock = BeginPresetUpdate(storage);
            if (presetNames.Count <= 1 || !presetNames.ContainsKey(preset)) return "Cannot remove this preset.";
            if (displayedName != null && presetNames[preset] != displayedName)
                return "The preset list changed. Check the updated name before deleting.";
            var names = new Dictionary<int, string>(presetNames);
            names.Remove(preset);
            int next = CurrentPreset;
            PresetSnapshot replacement = null;
            if (storage.IsPresetReadOnly(preset))
                throw new IOException($"Preset {preset} is read-only.");
            if (preset == CurrentPreset)
            {
                if (!currentPresetUnreadable && storage is FileOptionStorage files)
                    files.CheckPresetUnchanged(preset);
                next = names.Keys.Where(id => id < preset).DefaultIfEmpty(names.Keys.Min()).Max();
                var (loaded, snapshot) = storage.LoadPresetSnapshot(next);
                if (!loaded) throw new IOException($"Could not load replacement preset {next}.");
                replacement = snapshot;
            }
            CommitPresetSelection(next, replacement, names, storage, preset);
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error($"Preset removal failed: {ex.Message}");
            return ex.Message;
        }
    }

    public static bool TryCreatePreset(int preset, string name) => TryCreatePreset(preset, name, Storage, out _);
    public static bool TryCreatePreset(int preset, string name, out string error) => TryCreatePreset(preset, name, Storage, out error);

    internal static bool TryCreatePreset(int preset, string name, IOptionStorage storage, out string error)
    {
        error = null;
        if (currentPresetUnreadable || preset < 0 ||
            !PresetRawDataLimits.IsPresetNameWithinLimits(name))
        {
            error = "Cannot create this preset. Check the current preset, name length and available slots.";
            return false;
        }

        int originalPreset = CurrentPreset;
        bool createdOriginal = false;
        IDisposable presetLock = null;
        try
        {
            presetLock = BeginPresetUpdate(storage);
            if (presetNames.Count >= PresetRawDataLimits.MaxPresetNames)
                throw new InvalidOperationException("No free preset name slots.");
            bool readOnly = storage.IsPresetReadOnly(originalPreset);
            if (!readOnly)
                createdOriginal = SaveCurrentPresetBody(storage, originalPreset);
            if (!readOnly && preset == CurrentPreset && !presetNames.ContainsKey(preset))
            {
                var firstNames = new Dictionary<int, string>(presetNames) { [preset] = name };
                storage.SaveOptionData(CurrentVersion, preset, firstNames);
                presetNames = firstNames;
                return true;
            }
            var usedIds = new HashSet<int>(storage.GetExistingPresetDataIds());
            usedIds.UnionWith(presetNames.Keys);
            long candidate = preset;
            preset = PresetImportExportService.GetNextFreePresetId(usedIds, ref candidate);

            var names = new Dictionary<int, string>(presetNames);
            if (!names.ContainsKey(CurrentPreset))
                names.Add(CurrentPreset, GetPresetName(CurrentPreset));
            names.Add(preset, name);
            PresetRawDataLimits.ValidatePresetNamesForWrite(names);
            var files = storage as FileOptionStorage;
            var options = CustomOptionManager.GetCustomOptions();
            (byte[] settings, byte[] file) saved = default;
            if (files != null)
                saved = files.SavePresetSettings(preset, options);
            else
                storage.SavePresetData(preset, options);
            try
            {
                storage.SaveOptionData(CurrentVersion, preset, names);
            }
            catch
            {
                storage.DeletePresetRawData(preset);
                throw;
            }
            presetNames = names;
            CurrentPreset = preset;
            files?.RememberLoadedSettings(preset, saved.settings, saved.file);
            return true;
        }
        catch (Exception ex)
        {
            if (createdOriginal)
                RemoveUncommittedPreset(storage, originalPreset);
            error = ex.Message;
            Logger.Error($"Preset creation failed: {error}");
            return false;
        }
        finally { presetLock?.Dispose(); }
    }

    static CustomOptionSaver()
    {
        Storage = new FileOptionStorage(
            new DirectoryInfo(SuperNewRolesPlugin.BaseDirectory + "/SaveData/"),
            "Options.data",
            "PresetOptions_"
        );
    }

    private static bool currentPresetUnreadable;
    private static readonly HashSet<string> failedRestoreSections = new();

    internal static void RequireRecoverySections(PresetSnapshot snapshot, IEnumerable<string> sections)
    {
        foreach (string section in sections)
        {
            if ((section == nameof(snapshot.ExclusivitySettings) && !snapshot.HasExclusivitySettingsSection) ||
                (section == nameof(snapshot.CategoryAssignFilters) && !snapshot.HasCategoryAssignFilterSection && snapshot.CategoryAssignFilters.Count == 0))
                throw new InvalidDataException($"Select a preset containing {section} to resume saving.");
        }
    }

    public static void SaverLoad() => SaverLoad(Storage);

    internal static void SaverLoad(IOptionStorage storage)
    {
        currentPresetUnreadable = true;
        try
        {
            using var presetLock = (storage as FileOptionStorage)?.AcquirePresetLock(waitForWriter: true);
            storage.EnsureStorageExists();
            var (success, version, preset) = storage.LoadOptionData();
            if (!success)
            {
                if (storage is FileOptionStorage { NeedsDirectoryRecovery: true })
                {
                    Logger.Warning("Options.data could not be read. Select a preset in the preset menu to recover it.");
                    return;
                }
                ApplyLoadedOptions(new Dictionary<string, byte>());
                if (storage is FileOptionStorage freshStorage)
                    freshStorage.RememberLoadedSettings(CurrentPreset, null, null);
                currentPresetUnreadable = failedRestoreSections.Count != 0;
                return;
            }

            CurrentPreset = preset;
            var (loaded, snapshot) = storage.LoadPresetSnapshot(preset);
            if (!loaded)
            {
                Logger.Warning($"Could not load preset {preset}. Select a readable preset to resume saving.");
                ApplyLoadedOptions(new Dictionary<string, byte>());
                return;
            }
            RequireRecoverySections(snapshot, failedRestoreSections);
            var failures = new List<string>();
            PresetSnapshotRuntimeApplier.Apply(snapshot, (section, message) =>
            {
                failedRestoreSections.Add(section);
                failures.Add(message);
            });
            if (failures.Count != 0)
                throw new InvalidDataException(string.Join("; ", failures));
            ApplyLoadedOptions(snapshot.Options, throwOnFailure: true);
            if (storage is FileOptionStorage files)
                files.RememberLoadedSettings(preset, FileOptionStorage.SerializeSettings(CustomOptionManager.GetCustomOptions()), snapshot.SourceFile);
            currentPresetUnreadable = false;
            failedRestoreSections.Clear();
        }
        catch (Exception ex)
        {
            Logger.Error($"Option loading failed: {ex.Message}");
        }
        finally
        {
            IsLoaded = true;
        }
    }

    public static void LoadPreset(int preset) => SelectPreset(preset, Storage, out _);
    internal static bool CurrentPresetFileExists() => Storage.PresetDataExists(CurrentPreset);
    internal static bool NeedsDirectoryRecovery => Storage is FileOptionStorage { NeedsDirectoryRecovery: true };
    internal static IEnumerable<int> RecoveryCandidates() => Storage.GetExistingPresetDataIds()
        .Where(id => id >= 0 && id < MaxPresetCount).Distinct().OrderBy(id => id);

    internal static bool TryRecoverDirectory(int preset, out string error)
        => TryRecoverDirectory(preset, (FileOptionStorage)Storage, out error);

    internal static bool TryRecoverDirectory(int preset, FileOptionStorage files, out string error)
    {
        error = null;
        try
        {
            using var presetLock = files.AcquirePresetLock();
            if (!files.NeedsDirectoryRecovery || preset < 0 || preset >= MaxPresetCount)
                throw new InvalidOperationException("Preset recovery is not available.");
            var (loaded, selected) = files.LoadPresetSnapshot(preset);
            if (!loaded) throw new InvalidDataException($"Cannot recover from preset {preset}.");
            var names = new Dictionary<int, string>();
            foreach (int id in files.GetExistingPresetDataIds().Distinct().OrderBy(id => id))
            {
                if (id < 0 || id >= MaxPresetCount) continue;
                try
                {
                    if (id != preset && !files.LoadPresetSnapshot(id).success) continue;
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or PresetImportExportException)
                {
                    Logger.Warning($"Skipping invalid preset {id}: {ex.Message}");
                    continue;
                }
                names.Add(id, $"Preset {id + 1}");
            }
            if (!names.ContainsKey(preset)) throw new IOException("Recovery source disappeared.");
            PresetRawDataLimits.ValidatePresetNamesForWrite(names);
            CommitPresetSelection(preset, selected, names, files, recoverDirectory: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Logger.Error($"Preset recovery failed: {error}");
            return false;
        }
    }

    internal static bool TrySwitchPreset(int preset, IOptionStorage storage)
        => TrySwitchPreset(preset, storage, out _);

    internal static bool TrySwitchPreset(int preset, IOptionStorage storage, out string error)
        => TrySwitchPreset(preset, storage, out error, out _);

    internal static bool TrySwitchPreset(int preset, IOptionStorage storage, out string error, out bool conflict)
    {
        return SelectPreset(preset, storage, out error, out conflict, saveCurrent: !currentPresetUnreadable, discardEdits: false);
    }

    public static bool TrySwitchPreset(int preset) => TrySwitchPreset(preset, Storage);
    public static bool TrySwitchPreset(int preset, out string error) => TrySwitchPreset(preset, Storage, out error);
    internal static bool TrySwitchPreset(int preset, out string error, out bool conflict)
        => TrySwitchPreset(preset, Storage, out error, out conflict);
    internal static bool ReloadPresetDiscardingEdits(int preset, out string error)
        => SelectPreset(preset, Storage, out error, discardEdits: true);

    internal static bool SelectPreset(int preset, IOptionStorage storage, out string error, bool discardEdits = false)
        => SelectPreset(preset, storage, out error, out _, saveCurrent: false, discardEdits);

    private static bool SelectPreset(int preset, IOptionStorage storage, out string error, out bool conflict, bool saveCurrent, bool discardEdits)
    {
        error = null;
        conflict = false;
        try
        {
            if (preset < 0 || preset >= MaxPresetCount)
                throw new ArgumentOutOfRangeException(nameof(preset));
            using var presetLock = BeginPresetUpdate(storage, discardEdits);
            if (saveCurrent)
                SaveUnderLock(storage);
            var (success, snapshot) = storage.LoadPresetSnapshot(preset);
            if (!success)
                throw new IOException(storage.PresetDataExists(preset) ? "Invalid preset checksum." : "Preset file is missing.");
            CommitPresetSelection(preset, snapshot, presetNames, storage);
            return true;
        }
        catch (Exception ex)
        {
            conflict = ex is PresetConflictException;
            string name = presetNames.TryGetValue(preset, out var savedName) ? savedName : $"Preset {preset}";
            error = $"Could not switch to '{name}' (ID {preset}): {ex.Message}";
            Logger.Error(error);
            return false;
        }
    }

    private static void CommitPresetSelection(int next, PresetSnapshot replacement, Dictionary<int, string> names,
        IOptionStorage storage, int? removedPreset = null, bool recoverDirectory = false)
    {
        if (replacement != null)
            RequireRecoverySections(replacement, failedRestoreSections);
        PresetSnapshot previous = null;
        string[] sectionsWithoutBackup = null;
        if (replacement != null)
        {
            try
            {
                previous = FileOptionStorage.CaptureCurrentSettings(CurrentPreset);
            }
            catch (Exception ex) when (currentPresetUnreadable)
            {
                sectionsWithoutBackup = new[] { nameof(replacement.ExclusivitySettings), nameof(replacement.CategoryAssignFilters) };
                Logger.Warning($"Could not capture preset {CurrentPreset} for rollback: {ex.Message}");
                RequireRecoverySections(replacement, sectionsWithoutBackup);
            }
        }
        byte[] nextSettings = null;
        bool directorySaved = false;
        try
        {
            if (replacement != null)
            {
                PresetSnapshotRuntimeApplier.Apply(replacement);
                ApplyLoadedOptions(replacement.Options, throwOnFailure: true);
                nextSettings = FileOptionStorage.SerializeSettings(CustomOptionManager.GetCustomOptions());
            }
            if (recoverDirectory)
                ((FileOptionStorage)storage).RecoverDirectory(CurrentVersion, next, names);
            else
                storage.SaveOptionData(CurrentVersion, next, names);
            directorySaved = true;
            if (removedPreset.HasValue)
                storage.DeletePresetRawData(removedPreset.Value);
        }
        catch (Exception selectionError)
        {
            if (sectionsWithoutBackup != null)
                failedRestoreSections.UnionWith(sectionsWithoutBackup);
            var failures = new List<string>();
            if (previous != null)
            {
                PresetSnapshotRuntimeApplier.Apply(previous, (section, message) =>
                {
                    failedRestoreSections.Add(section);
                    failures.Add(message);
                });
                foreach (var option in CustomOptionManager.GetCustomOptions())
                    try
                    {
                        option.RestoreLocalSelection(previous.Options.TryGetValue(option.Id, out var value) ? value : option.DefaultSelection);
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{option.Id}: {ex.Message}");
                    }
            }
            if (directorySaved)
            {
                try
                {
                    storage.SaveOptionData(CurrentVersion, CurrentPreset, presetNames);
                }
                catch (Exception ex)
                {
                    failures.Add($"Options.data: {ex.Message}");
                }
            }
            if (failures.Count > 0)
            {
                currentPresetUnreadable = true;
                throw new InvalidOperationException($"{selectionError.Message} Restoration failed: {string.Join("; ", failures)}. Select a readable preset to resume saving.", selectionError);
            }
            throw;
        }
        if (replacement != null)
        {
            if (storage is FileOptionStorage files)
                files.RememberLoadedSettings(next, nextSettings, replacement.SourceFile);
            currentPresetUnreadable = false;
            failedRestoreSections.Clear();
            CurrentPreset = next;
        }
        presetNames = names;
    }

    private static void ApplyLoadedOptions(Dictionary<string, byte> options, bool throwOnFailure = false)
    {
        foreach (var option in CustomOptionManager.GetCustomOptions())
        {
            if (options.TryGetValue(option.Id, out var value))
            {
                try
                {
                    option.RestoreLocalSelection(value);
                }
                catch when (!throwOnFailure)
                {
                    Logger.Warning($"Failed to apply option {option.Id}. Using default.");
                }
            }
            else
            {
                option.RestoreLocalSelection(option.DefaultSelection);
            }
        }
    }

    public static bool Save() => Save(Storage);

    internal static bool Save(IOptionStorage storage)
        => Save(storage, out _);

    private static IDisposable BeginPresetUpdate(IOptionStorage storage, bool discardEdits = false)
    {
        if (storage is not FileOptionStorage files) return null;
        var presetLock = files.AcquirePresetLock();
        try
        {
            presetNames = files.ReadPresetNamesForUpdate(CurrentVersion, CurrentPreset, presetNames, discardEdits) ?? presetNames;
            return presetLock;
        }
        catch (Exception ex)
        {
            presetLock.Dispose();
            if (ex is PresetConflictException { LatestNames: not null } conflict)
                presetNames = conflict.LatestNames;
            throw;
        }
    }

    private static bool SaveCurrentPresetBody(IOptionStorage storage, int preset)
    {
        bool existed = storage.PresetDataExists(preset);
        storage.SavePresetData(preset, CustomOptionManager.GetCustomOptions());
        return !existed;
    }

    private static void RemoveUncommittedPreset(IOptionStorage storage, int preset)
    {
        try { storage.DeletePresetRawData(preset); }
        catch (Exception ex) { Logger.Error($"Could not roll back preset {preset}: {ex.Message}"); }
    }

    private static void SaveUnderLock(IOptionStorage storage)
    {
        int preset = CurrentPreset;
        bool created = SaveCurrentPresetBody(storage, preset);
        try
        {
            storage.SaveOptionData(CurrentVersion, preset);
        }
        catch
        {
            if (created)
                RemoveUncommittedPreset(storage, preset);
            throw;
        }
    }

    internal static bool Save(out string error) => Save(Storage, out error);

    private static bool Save(IOptionStorage storage, out string error)
    {
        error = null;
        if (currentPresetUnreadable)
        {
            error = "Settings could not be saved. Load a readable preset first.";
            return false;
        }
        try
        {
            using var presetLock = BeginPresetUpdate(storage);
            SaveUnderLock(storage);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Option saving failed: {ex.Message}";
            Logger.Error(error);
            return false;
        }
    }
}

public interface IOptionStorage
{
    void EnsureStorageExists();
    (bool success, byte version, int preset) LoadOptionData();
    (bool success, Dictionary<string, byte> options) LoadPresetData(int preset);
    (bool success, PresetSnapshot snapshot) LoadPresetSnapshot(int preset);
    (bool success, byte[] data) LoadPresetRawData(int preset);
    (bool success, Dictionary<int, string> names) LoadPresetNames();
    byte[] BuildOptionDataBytes(byte version, int preset, IReadOnlyDictionary<int, string> presetNames);
    void SaveOptionData(byte version, int preset);
    void SaveOptionData(byte version, int preset, IReadOnlyDictionary<int, string> presetNames);
    void SavePresetData(int preset, IEnumerable<CustomOption> options);
    void SavePresetSnapshot(int preset, PresetSnapshot snapshot);
    void SavePresetRawData(int preset, byte[] data);
    void DeletePresetRawData(int preset);
    bool IsPresetReadOnly(int preset);
    bool PresetDataExists(int preset);
    IReadOnlyCollection<int> GetExistingPresetDataIds();
}

public partial class FileOptionStorage : IOptionStorage
{
    private readonly DirectoryInfo _directory;
    private readonly string _optionFileName;
    private readonly string _presetFileNameBase;
    private static readonly object FileLocker = new();

    public FileOptionStorage(DirectoryInfo directory, string optionFileName, string presetFileNameBase)
    {
        _directory = directory;
        _optionFileName = Path.Combine(directory.FullName, optionFileName);
        _presetFileNameBase = Path.Combine(directory.FullName, presetFileNameBase);
    }

    public void EnsureStorageExists()
    {
        if (!_directory.Exists)
        {
            _directory.Create();
            _directory.Attributes |= FileAttributes.Hidden;
        }
    }

    private bool optionDataUnreadable;
    internal bool NeedsDirectoryRecovery => optionDataUnreadable;
    private Dictionary<int, string> lastDirectoryNames;

    private void EnsureOptionsWritable()
    {
        if (optionDataUnreadable)
            throw new IOException("Cannot save presets until Options.data has been successfully reloaded.");
    }

    // Called under the preset lock, after applying the selected snapshot successfully.
    internal void RecoverDirectory(byte version, int preset, Dictionary<int, string> names)
    {
        lock (FileLocker)
        {
            if (!optionDataUnreadable) throw new InvalidOperationException("Options.data is already loaded.");
            var bytes = BuildOptionDataBytes(version, preset, names);
            try
            {
                using var reader = new BinaryReader(File.OpenRead(_optionFileName));
                if (reader.ReadByte() == version && ValidateChecksum(reader))
                {
                    PresetRawDataLimits.ReadPresetDirectory(reader);
                    throw new IOException("Options.data has been repaired. Restart to load it.");
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or FileNotFoundException)
            {
                // Truncated, malformed or missing. Other I/O errors must abort recovery.
            }
            string backup = _optionFileName + "." + Guid.NewGuid().ToString("N") + ".bak";
            bool backedUp = false;
            try
            {
                File.Copy(_optionFileName, backup);
                backedUp = true;
            }
            catch (FileNotFoundException)
            {
                // A missing index can be created, but never overwrite a file without a backup.
            }
            WriteAtomically(_optionFileName, stream => stream.Write(bytes), overwrite: backedUp);
            lastDirectoryNames = new(names);
            optionDataUnreadable = false;
        }
    }

    public (bool success, byte version, int preset) LoadOptionData()
    {
        lock (FileLocker)
        {
            optionDataUnreadable = true;
            FileStream fileStream;
            try
            {
                fileStream = File.OpenRead(_optionFileName);
            }
            catch (FileNotFoundException)
            {
                if (GetExistingPresetDataIds().Count != 0)
                    throw new IOException("Options.data is missing while preset files exist. Restore Options.data before saving.");
                optionDataUnreadable = false;
                lastDirectoryNames = null;
                CustomOptionSaver.presetNames.Clear(); // ファイルがない場合は内部のpresetNamesもクリア
                return (false, 0, 0);
            }

            using var reader = new BinaryReader(fileStream);

            byte version = reader.ReadByte();
            if (version != CustomOptionSaver.CurrentVersion || !ValidateChecksum(reader))
            {
                return (false, version, 0);
            }

            var (preset, names) = PresetRawDataLimits.ReadPresetDirectory(reader);

            CustomOptionSaver.presetNames = names;
            lastDirectoryNames = new(names);
            optionDataUnreadable = false;
            return (true, version, preset);
        }
    }

    public (bool success, Dictionary<string, byte> options) LoadPresetData(int preset)
    {
        var (success, snapshot) = LoadPresetSnapshot(preset);
        if (!success)
            return (false, new());

        PresetSnapshotRuntimeApplier.Apply(snapshot);
        return (true, snapshot.Options);
    }

    public (bool success, Dictionary<int, string> names) LoadPresetNames()
    {
        // LoadOptionData() によって更新された可能性のある内部の presetNames フィールドのコピーを返す
        lock (FileLocker) // presetNamesへのアクセスを保護
        {
            return (true, new Dictionary<int, string>(CustomOptionSaver.presetNames));
        }
    }

    public void SaveOptionData(byte version, int preset)
        => SaveOptionData(version, preset, CustomOptionSaver.presetNames);

    public byte[] BuildOptionDataBytes(byte version, int preset, IReadOnlyDictionary<int, string> presetNames)
    {
        PresetRawDataLimits.ValidatePresetNamesForWrite(presetNames);

        using var memoryStream = new MemoryStream();
        using var writer = new BinaryWriter(memoryStream);

        writer.Write(version);
        WriteChecksum(writer);
        writer.Write(preset);

        writer.Write(presetNames.Count);
        foreach (KeyValuePair<int, string> pair in presetNames)
        {
            writer.Write(pair.Key);
            writer.Write(pair.Value ?? string.Empty);
        }

        return memoryStream.ToArray();
    }

    public void SaveOptionData(byte version, int preset, IReadOnlyDictionary<int, string> presetNames)
    {
        lock (FileLocker)
        {
            EnsureOptionsWritable();
            EnsureStorageExists();
            WriteAtomically(_optionFileName, stream => stream.Write(BuildOptionDataBytes(version, preset, presetNames)));
            lastDirectoryNames = new(presetNames);
        }
    }

    private int rememberedPreset = -1;
    private byte[] rememberedSettings;
    private byte[] rememberedFile;

    internal void RememberLoadedSettings(int preset, byte[] settings, byte[] file)
    {
        rememberedFile = file;
        rememberedSettings = settings;
        rememberedPreset = preset;
    }

    internal static byte[] SerializeSettings(IEnumerable<CustomOption> options)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteOptions(writer, options);
        WriteRoleOptionsData(writer);
        WriteExclusivitySettingsData(writer);
        WriteModifierRoleOptionsData(writer);
        WriteGhostRoleOptionsData(writer);
        WriteCategoryAssignFilterData(writer);
        return stream.ToArray();
    }

    public void SavePresetData(int preset, IEnumerable<CustomOption> options)
        => SavePresetSettings(preset, options);

    internal void CheckPresetUnchanged(int preset)
    {
        if (rememberedPreset != preset) return;
        var (exists, currentFile) = LoadPresetRawData(preset);
        if (exists != (rememberedFile != null) || exists && !currentFile.AsSpan().SequenceEqual(rememberedFile))
            throw new PresetConflictException($"Preset {preset} has changed on disk. Reload it before saving changes.");
    }

    internal (byte[] settings, byte[] file) SavePresetSettings(int preset, IEnumerable<CustomOption> options)
    {
        lock (FileLocker)
        {
            EnsureOptionsWritable();
            EnsureStorageExists();
            string fileName = $"{_presetFileNameBase}{preset}.data";
            byte[] settings = SerializeSettings(options);
            if (rememberedPreset == preset)
            {
                if (rememberedFile != null && File.Exists(fileName) && settings.AsSpan().SequenceEqual(rememberedSettings))
                    return (settings, rememberedFile);
                CheckPresetUnchanged(preset);
            }
            if (File.Exists(fileName) && (File.GetAttributes(fileName) & FileAttributes.ReadOnly) != 0)
                throw new PresetConflictException($"Preset {preset} is read-only.");
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                WriteChecksum(writer);
                writer.Write(settings);
            }
            byte[] file = buffer.ToArray();
            WriteAtomically(fileName, stream => stream.Write(file), PresetImportExportService.MaxPresetEntryBytes);
            if (preset == CustomOptionSaver.CurrentPreset)
                RememberLoadedSettings(preset, settings, file);
            return (settings, file);
        }
    }

    internal static void WriteAtomically(string path, Action<FileStream> write, int? maxBytes = null, bool overwrite = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            if (maxBytes.HasValue && new FileInfo(temporary).Length > maxBytes.Value)
                throw new PresetImportExportException("Preset exceeds the file size limit.");
            File.Move(temporary, path, overwrite: overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void WriteRoleOptionsData(BinaryWriter writer)
    {
        var roleOptions = RoleOptionManager.RoleOptions;
        // テスト環境などで未初期化の場合に備えてnullセーフに処理
        if (roleOptions == null)
        {
            writer.Write(0);
            return;
        }
        writer.Write(roleOptions.Length);

        foreach (var roleOption in roleOptions)
        {
            writer.Write(roleOption.RoleId.ToString());
            writer.Write(roleOption.LocalNumberOfCrews);
            writer.Write(roleOption.LocalPercentage);
        }
    }

    private static void WriteExclusivitySettingsData(BinaryWriter writer)
    {
        var exclusivitySettings = RoleOptionManager.LocalExclusivitySettings;
        WriteExclusivityCount(writer, exclusivitySettings.Count);
        foreach (var setting in exclusivitySettings)
        {
            writer.Write(setting.MaxAssign);
            writer.Write(setting.Roles.Count);
            foreach (var role in setting.Roles)
            {
                writer.Write(role.ToString());
            }
        }
    }

    private static void WriteModifierRoleOptionsData(BinaryWriter writer)
    {
        var modifierRoleOptions = RoleOptionManager.ModifierRoleOptions;
        if (modifierRoleOptions == null)
        {
            writer.Write(0);
            return;
        }
        writer.Write(modifierRoleOptions.Length);
        foreach (var roleOption in modifierRoleOptions)
        {
            writer.Write(roleOption.ModifierRoleId.ToString());
            writer.Write(roleOption.LocalNumberOfCrews);
            writer.Write(roleOption.LocalPercentage);

            // 陣営別設定を保存
            writer.Write(roleOption.LocalMaxImpostors);
            writer.Write(roleOption.LocalImpostorChance);
            writer.Write(roleOption.LocalMaxNeutrals);
            writer.Write(roleOption.LocalNeutralChance);
            writer.Write(roleOption.LocalMaxCrewmates);
            writer.Write(roleOption.LocalCrewmateChance);

            // AssignFilterListの保存
            var roleBase = CustomRoleManager.AllModifiers.FirstOrDefault(r => r.ModifierRole == roleOption.ModifierRoleId);
            if (roleOption.LocalAssignFilterList.Count > 0 || roleBase?.SupportsAssignFilter == true)
            {
                writer.Write(roleOption.LocalAssignFilterList.Count);
                foreach (var roleId in roleOption.LocalAssignFilterList)
                {
                    writer.Write(roleId.ToString());
                }
            }
        }
    }

    private static void WriteGhostRoleOptionsData(BinaryWriter writer)
    {
        var ghostRoleOptions = RoleOptionManager.GhostRoleOptions;
        if (ghostRoleOptions == null)
        {
            writer.Write(0);
            return;
        }
        writer.Write(ghostRoleOptions.Length);
        foreach (var roleOption in ghostRoleOptions)
        {
            writer.Write(roleOption.RoleId.ToString());
            writer.Write(roleOption.LocalNumberOfCrews);
            writer.Write(roleOption.LocalPercentage);
        }
    }

    private static void WriteCategoryAssignFilterData(BinaryWriter writer)
    {
        var categories = CustomOptionManager.OptionCategories.Where(c => c.HasModifierAssignFilter).ToList();
        writer.Write(categories.Count);
        foreach (var category in categories)
        {
            writer.Write(category.Name);
            writer.Write(category.LocalModifierAssignFilter.Count);
            foreach (var roleId in category.LocalModifierAssignFilter)
            {
                writer.Write(roleId.ToString());
            }
        }
    }

    private static readonly HashSet<string> OneBasedOptionIds = new()
    {
        ComputeMD5Hash.Compute("PartTimerDeathTurn"),
        ComputeMD5Hash.Compute(nameof(Roles.Impostor.Necromancer.RevenantRequiredTasks))
    };

    private static readonly HashSet<string> SafecrackerTaskRateIds = new()
    {
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerKillGuardTask)),
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerExiledGuardTask)),
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerUseVentTask)),
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerUseSaboTask)),
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerIsImpostorLightTask)),
        ComputeMD5Hash.Compute(nameof(Roles.Neutral.Safecracker.SafecrackerCheckImpostorTask))
    };

    // 保存上の0は従来どおりOFF、1～20は5～100%。新しい0%だけを末尾に追加する。
    private const byte ImmediateTaskRateIndex = 21;

    internal static byte DecodePresetSelection(string id, byte stored)
    {
        if (OneBasedOptionIds.Contains(id))
            return stored == 0 ? (byte)0 : (byte)(stored - 1);
        if (!SafecrackerTaskRateIds.Contains(id) || stored == 0 || stored > ImmediateTaskRateIndex)
            return stored;
        return stored == ImmediateTaskRateIndex ? (byte)1 : (byte)(stored + 1);
    }

    internal static byte EncodePresetSelection(string id, byte selection)
    {
        if (OneBasedOptionIds.Contains(id))
            return (byte)(selection + 1);
        if (!SafecrackerTaskRateIds.Contains(id) || selection == 0 || selection > ImmediateTaskRateIndex)
            return selection;
        return selection == 1 ? ImmediateTaskRateIndex : (byte)(selection - 1);
    }

    private static Dictionary<string, byte> ReadOptions(BinaryReader reader)
    {
        int optionCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxOptions, "option count");
        var options = new Dictionary<string, byte>();

        for (int i = 0; i < optionCount; i++)
        {
            string id = PresetRawDataLimits.ReadOptionId(reader);
            options[id] = DecodePresetSelection(id, reader.ReadByte());
        }

        return options;
    }

    private static void WriteOptions(BinaryWriter writer, IEnumerable<CustomOption> options)
    {
        var optionsList = options.Where(o => o.MySelection != o.DefaultSelection).ToList();
        writer.Write(optionsList.Count);

        foreach (var option in optionsList)
            WriteOption(writer, option.Id, option.MySelection);
    }

    private static void WriteOption(BinaryWriter writer, string id, byte selection)
    {
        writer.Write(id);
        writer.Write(EncodePresetSelection(id, selection));
    }

    private static void WriteChecksum(BinaryWriter writer)
    {
        int random = ModHelpers.GetRandomInt(15);
        writer.Write((byte)random);
        writer.Write((byte)(random * random));
    }

    private static bool ValidateChecksum(BinaryReader reader)
    {
        int random = reader.ReadByte();
        int random2 = reader.ReadByte();
        return (random * random) == random2;
    }
}

public enum CustomOptionType
{
    None,
    Float,
    Int,
    Bool,
    Byte,
    Select
}

public static class ComputeMD5Hash
{
    private static readonly MD5 md5 = MD5.Create();
    public static string Compute(string str)
    {
        var inputBytes = System.Text.Encoding.UTF8.GetBytes(str);
        var hashBytes = md5.ComputeHash(inputBytes);
        return BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant(); // ハッシュを16進数の文字列に変換
    }
}

[AttributeUsage(AttributeTargets.Field)]
public abstract class CustomOptionBaseAttribute : Attribute
{
    public string Id { get; }
    [AllowNull]
    public FieldInfo FieldInfo { get; private set; }
    public string TranslationName { get; }
    public CustomOptionType OptionType { get; private set; } = CustomOptionType.None;
    public string? ParentFieldName { get; }
    public DisplayModeId DisplayMode { get; }
    public object? ParentActiveValue { get; }

    protected CustomOptionBaseAttribute(string id, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null)
    {
        Id = ComputeMD5Hash.Compute(id);
        TranslationName = translationName ?? id;
        ParentFieldName = parentFieldName;
        DisplayMode = displayMode;
        ParentActiveValue = parentActiveValue;
    }

    public void SetFieldInfo(FieldInfo fieldInfo)
    {
        this.FieldInfo = fieldInfo;
        OptionType = DetermineOptionType(fieldInfo);
    }

    private static CustomOptionType DetermineOptionType(FieldInfo fieldInfo)
    {
        return fieldInfo.FieldType switch
        {
            var t when t.IsEnum => CustomOptionType.Select,
            var t when t == typeof(float) => CustomOptionType.Float,
            var t when t == typeof(int) => CustomOptionType.Int,
            var t when t == typeof(bool) => CustomOptionType.Bool,
            var t when t == typeof(byte) => CustomOptionType.Byte,
            _ => CustomOptionType.None
        };
    }

    public abstract object[] GenerateSelections();
    public abstract byte GenerateDefaultSelection();
}

[AttributeUsage(AttributeTargets.Field)]
public class CustomOptionSelectAttribute : CustomOptionBaseAttribute
{
    private readonly string[] _selectionNames;
    private readonly Type _enumType;
    private readonly object _defaultValue;
    public string TranslationPrefix { get; }

    public CustomOptionSelectAttribute(string id, Type enumType, string translationPrefix, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null, object defaultValue = null)
        : base(id, translationName, parentFieldName, displayMode, parentActiveValue)
    {
        if (!enumType.IsEnum) throw new ArgumentException("Type must be an enum", nameof(enumType));
        _enumType = enumType;
        _selectionNames = Enum.GetNames(enumType);
        TranslationPrefix = translationPrefix;
        _defaultValue = defaultValue;
    }

    public override object[] GenerateSelections() =>
        _selectionNames.Select(name => Enum.Parse(_enumType, name)).ToArray();

    public override byte GenerateDefaultSelection()
    {
        if (_defaultValue == null) return 0;
        var selections = GenerateSelections();
        for (byte i = 0; i < selections.Length; i++)
        {
            if (selections[i].Equals(_defaultValue))
            {
                return i;
            }
        }
        Logger.Warning($"Default value {_defaultValue} not found for enum type {_enumType}. Using index 0.");
        return 0;
    }
}

[AttributeUsage(AttributeTargets.Field)]
public abstract class CustomOptionNumericAttribute<T> : CustomOptionBaseAttribute
    where T : struct, IComparable<T>
{
    public T Min { get; }
    public T Max { get; }
    public T Step { get; }
    public T DefaultValue { get; }
    public string? Suffix { get; }
    public event Action<T> ValueChanged;

    protected CustomOptionNumericAttribute(string id, T min, T max, T step, T defaultValue, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null, string? suffix = null)
        : base(id, translationName, parentFieldName, displayMode, parentActiveValue)
    {
        Min = min;
        Max = max;
        Step = step;
        DefaultValue = defaultValue;
        Suffix = suffix;
    }

    public override object[] GenerateSelections()
    {
        var selections = new List<object>();
        T currentValue = Min;
        while (Comparer<T>.Default.Compare(currentValue, Max) <= 0)
        {
            selections.Add(currentValue);
            currentValue = Add(currentValue, Step);
        }
        return selections.ToArray();
    }

    protected abstract T Add(T a, T b);

    public void OnValueChanged(T value)
    {
        ValueChanged?.Invoke(value);
    }
}

[AttributeUsage(AttributeTargets.Field)]
public class CustomOptionFloatAttribute : CustomOptionNumericAttribute<float>
{
    public CustomOptionFloatAttribute(string id, float min, float max, float step, float defaultValue, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null, string? suffix = null)
        : base(id, min, max, step, defaultValue, translationName, parentFieldName, displayMode, parentActiveValue, suffix) { }

    protected override float Add(float a, float b) => a + b;
    public override byte GenerateDefaultSelection() => (byte)((DefaultValue - Min) / Step);
}

[AttributeUsage(AttributeTargets.Field)]
public sealed class CustomOptionTaskRateAttribute : CustomOptionFloatAttribute
{
    // 先頭の1段階をOFFに予約し、0%は親設定としても有効にする。
    public const float Off = -5f;
    public const string OffLabel = "OFF";

    internal static bool IsOff(CustomOptionBaseAttribute attribute, object value)
        => attribute is CustomOptionTaskRateAttribute && value is Off;

    public CustomOptionTaskRateAttribute(string id, string translationName)
        : base(id, Off, 100f, 5f, 50f, translationName, suffix: "%") { }
}

[AttributeUsage(AttributeTargets.Field)]
public class CustomOptionIntAttribute : CustomOptionNumericAttribute<int>
{
    public CustomOptionIntAttribute(string id, int min, int max, int step, int defaultValue, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null, string? suffix = null)
        : base(id, min, max, step, defaultValue, translationName, parentFieldName, displayMode, parentActiveValue, suffix) { }

    protected override int Add(int a, int b) => a + b;
    public override byte GenerateDefaultSelection() => (byte)((DefaultValue - Min) / Step);
}

[AttributeUsage(AttributeTargets.Field)]
public class CustomOptionByteAttribute : CustomOptionNumericAttribute<byte>
{
    public CustomOptionByteAttribute(string id, byte min, byte max, byte step, byte defaultValue, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null, string? suffix = null)
        : base(id, min, max, step, defaultValue, translationName, parentFieldName, displayMode, parentActiveValue, suffix) { }

    protected override byte Add(byte a, byte b) => (byte)(a + b);
    public override byte GenerateDefaultSelection() => (byte)((DefaultValue - Min) / Step);
}

[AttributeUsage(AttributeTargets.Field)]
public class CustomOptionBoolAttribute : CustomOptionBaseAttribute
{
    public bool DefaultValue { get; }

    public CustomOptionBoolAttribute(string id, bool defaultValue, string? translationName = null, string? parentFieldName = null, DisplayModeId displayMode = DisplayModeId.All, object? parentActiveValue = null)
        : base(id, translationName, parentFieldName, displayMode, parentActiveValue)
    {
        DefaultValue = defaultValue;
    }

    public override object[] GenerateSelections() =>
        [false, true];

    public override byte GenerateDefaultSelection() => (byte)(DefaultValue ? 1 : 0);
}

[AttributeUsage(AttributeTargets.Field)]
public class ModifierAttribute : Attribute
{
    public ModifierRoleId ModifierRoleId { get; }
    public ModifierAttribute(ModifierRoleId modifierRoleId = ModifierRoleId.None)
    {
        ModifierRoleId = modifierRoleId;
    }
}
[AttributeUsage(AttributeTargets.Field)]
public class AssignFilterAttribute : Attribute
{
    public AssignedTeamType[] AssignedTeamTypes { get; }
    public RoleId[] HiddenRoleIds { get; }
    public AssignFilterAttribute(AssignedTeamType[] assignedTeamTypes, RoleId[] hiddenRoleIds)
    {
        AssignedTeamTypes = assignedTeamTypes;
        HiddenRoleIds = hiddenRoleIds;
    }
}
public class CustomOptionCategory
{
    public string Id { get; }
    public string Name { get; }
    public CustomOption[] Options { get; private set; } = Array.Empty<CustomOption>();
    private List<CustomOption> _options = new();
    public bool IsModifier { get; }
    public bool HasModifierAssignFilter { get; }
    internal List<RoleId> LocalModifierAssignFilter { get; set; } = new();
    internal List<RoleId> HostModifierAssignFilter { get; set; } = new();
    public List<RoleId> ModifierAssignFilter
    {
        get => RoleOptionManager.IsRemoteClient() ? HostModifierAssignFilter : LocalModifierAssignFilter;
        set { if (RoleOptionManager.IsRemoteClient()) HostModifierAssignFilter = value; else LocalModifierAssignFilter = value; }
    }
    public ModifierRoleId ModifierRoleId { get; }
    public AssignedTeamType[] ModifierAssignFilterTeam { get; set; } = Array.Empty<AssignedTeamType>();
    public RoleId[] ModifierDoNotAssignRoles { get; set; } = Array.Empty<RoleId>();

    public CustomOptionCategory(string name, bool isModifier = false, ModifierRoleId modifierRoleId = ModifierRoleId.None, bool hasModifierAssignFilter = false, List<RoleId> modifierAssignFilter = null, AssignedTeamType[] modifierAssignFilterTeam = null, RoleId[] modifierDoNotAssignRoles = null)
    {
        Id = ComputeMD5Hash.Compute(name);
        Name = name; // 後でTranslationを使用して翻訳する
        RegisterCategory(this);
        IsModifier = isModifier;
        HasModifierAssignFilter = hasModifierAssignFilter;
        ModifierRoleId = modifierRoleId;
        LocalModifierAssignFilter = modifierAssignFilter ?? new();
        ModifierAssignFilterTeam = modifierAssignFilterTeam ?? Array.Empty<AssignedTeamType>();
        ModifierDoNotAssignRoles = modifierDoNotAssignRoles ?? Array.Empty<RoleId>();
    }

    private static void RegisterCategory(CustomOptionCategory category)
    {
        CustomOptionManager.RegisterOptionCategory(category);
    }

    public void AddOption(CustomOption option)
    {
        if (!_options.Contains(option))
        {
            _options.Add(option);
            Options = _options.ToArray();
        }
    }
}

public interface ICustomOptionCategory
{
    string CategoryName { get; }
}

public class ExclusivityData
{
    public int MaxAssign { get; set; }
    public List<RoleId> Roles { get; set; }

    public ExclusivityData(int maxAssign, string[] roles)
    {
        MaxAssign = maxAssign;
        Roles = roles.Select(role => Enum.Parse<RoleId>(role)).ToList();
    }
}

public sealed class AssignFiltersRpcData : ICustomRpcObject
{
    public Dictionary<ModifierRoleId, List<RoleId>> Modifiers { get; } = new();
    public Dictionary<string, List<RoleId>> Categories { get; } = new();

    public void Serialize(MessageWriter writer)
    {
        writer.Write((ushort)Modifiers.Count);
        foreach (var (id, roles) in Modifiers)
        {
            writer.Write((ushort)id);
            WriteRoles(writer, roles);
        }
        writer.Write((ushort)Categories.Count);
        foreach (var (name, roles) in Categories)
        {
            writer.Write(name);
            WriteRoles(writer, roles);
        }
    }

    public void Deserialize(MessageReader reader)
    {
        Modifiers.Clear();
        Categories.Clear();
        int modifiers = reader.ReadUInt16();
        for (int i = 0; i < modifiers; i++)
            Modifiers[(ModifierRoleId)reader.ReadUInt16()] = ReadRoles(reader);
        int categories = reader.ReadUInt16();
        for (int i = 0; i < categories; i++)
            Categories[reader.ReadString()] = ReadRoles(reader);
    }

    private static void WriteRoles(MessageWriter writer, List<RoleId> roles)
    {
        writer.Write((ushort)roles.Count);
        foreach (var role in roles) writer.Write((ushort)role);
    }

    private static List<RoleId> ReadRoles(MessageReader reader)
    {
        int count = reader.ReadUInt16();
        var roles = new List<RoleId>(count);
        for (int i = 0; i < count; i++) roles.Add((RoleId)reader.ReadUInt16());
        return roles;
    }
}

public sealed class ExclusivitySettingsRpcData : ICustomRpcObject
{
    public List<ExclusivitySettingRpcData> Settings { get; private set; } = new();

    public ExclusivitySettingsRpcData()
    {
    }

    public ExclusivitySettingsRpcData(IEnumerable<ExclusivityData> settings)
    {
        Settings = settings?
            .Select(setting => new ExclusivitySettingRpcData(
                setting.MaxAssign,
                setting.Roles.Select(role => role.ToString())))
            .ToList() ?? new();
    }

    public void Serialize(MessageWriter writer)
    {
        writer.Write(Settings.Count);
        foreach (var setting in Settings)
        {
            writer.Write(setting.MaxAssign);
            writer.Write(setting.Roles.Count);
            foreach (var role in setting.Roles)
            {
                writer.Write(role);
            }
        }
    }

    public void Deserialize(MessageReader reader)
    {
        int count = reader.ReadInt32();
        Settings = new List<ExclusivitySettingRpcData>(count);
        for (int i = 0; i < count; i++)
        {
            int maxAssign = reader.ReadInt32();
            int roleCount = reader.ReadInt32();
            var roles = new List<string>(roleCount);
            for (int j = 0; j < roleCount; j++)
            {
                roles.Add(reader.ReadString());
            }
            Settings.Add(new ExclusivitySettingRpcData(maxAssign, roles));
        }
    }
}

public sealed class ExclusivitySettingRpcData
{
    public int MaxAssign { get; }
    public List<string> Roles { get; }

    public ExclusivitySettingRpcData(int maxAssign, IEnumerable<string> roles)
    {
        MaxAssign = maxAssign;
        Roles = roles?.ToList() ?? new();
    }
}
