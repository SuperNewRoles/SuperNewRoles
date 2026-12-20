using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.AiAssist.MiniJson;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;

namespace SuperNewRoles.AiAssist;

/// <summary>
/// AIアシストで AI が使える道具。すべてメインスレッドで実行される。
/// AI に見せる説明文は日本語（AI は読めるので翻訳しない）。
/// </summary>
public static class AiAssistTools
{
    public const string Instructions =
        "これは Among Us の MOD「SuperNewRoles」のロビー（開始前の画面）につながる MCP サーバーです。" +
        "部屋主があなたに、役職の編成やゲーム設定をおすすめに整えてほしいと頼んでいます。\n" +
        "進め方: 1) get_lobby_state で人数・マップ・今の設定を見る 2) list_roles で使える役職と今の編成を見る " +
        "3) set_roles / set_options / set_vanilla_settings で変える 4) 最後に say で、何をなぜそうしたかを短く部屋主に伝える。\n" +
        "人数に対してインポスター陣営・第三陣営が強すぎないように、初めての人がいそうなら分かりやすい役職を中心に。" +
        "部屋主から希望（わいわい・ガチ・短時間など）があればそれに合わせる。" +
        "全体設定の「最大 ○○ 選出数」（list_options）が、陣営ごとに配られる特別な役職の上限です。" +
        "変えた内容は部屋主が「元に戻す」で取り消せます（undo_changes でも戻せます）。" +
        "役職の count は配る最大人数、percent は 1 人ぶんごとの出る確率（0〜100）。count か percent が 0 なら出ません。";

    // ───────── 道具の一覧（一度だけ作る） ─────────

    private static readonly Lazy<JsonArray> toolList = new(BuildToolList);
    public static JsonArray ToolList => toolList.Value;

    private static JsonArray BuildToolList() => new()
    {
        Tool("get_lobby_state",
            "ロビーの状態（参加者・人数・マップ・モード・バニラの主な設定・今出る設定の役職）を返します。最初に呼んでください。",
            "{\"type\":\"object\",\"properties\":{}}"),
        Tool("list_roles",
            "役職の一覧と今の編成（count・percent）を返します。team で絞り込み、include_options で役職ごとの細かい設定も返します。",
            "{\"type\":\"object\",\"properties\":{" +
            "\"team\":{\"type\":\"string\",\"enum\":[\"crewmate\",\"impostor\",\"neutral\",\"ghost\",\"modifier\",\"all\"],\"description\":\"絞り込む陣営（省略で all）\"}," +
            "\"enabled_only\":{\"type\":\"boolean\",\"description\":\"今出る設定の役職だけ\"}," +
            "\"include_options\":{\"type\":\"boolean\",\"description\":\"役職ごとの設定も返す（多くなるので必要な役職だけ roles で指定するのがおすすめ）\"}," +
            "\"include_description\":{\"type\":\"boolean\",\"description\":\"役職の説明文も返す\"}," +
            "\"roles\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"この役職だけ返す（id か表示名）\"}}}"),
        Tool("set_roles",
            "役職の編成を変えます。changes の各要素で役職ごとに count（最大人数）と percent（確率）を指定。disable_others を true にすると、指定しなかった役職はすべて出なくします。",
            "{\"type\":\"object\",\"properties\":{" +
            "\"changes\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{" +
            "\"role\":{\"type\":\"string\",\"description\":\"役職の id（list_roles の id）か表示名\"}," +
            "\"count\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":15}," +
            "\"percent\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}},\"required\":[\"role\"]}}," +
            "\"disable_others\":{\"type\":\"boolean\"}},\"required\":[\"changes\"]}"),
        Tool("list_options",
            "役職以外の MOD の設定（モード・全体の設定など）を返します。category を指定すると、そのカテゴリの選択肢まで返します。",
            "{\"type\":\"object\",\"properties\":{\"category\":{\"type\":\"string\",\"description\":\"カテゴリの id か名前\"}}}"),
        Tool("set_options",
            "MOD の設定（役職ごとの設定・list_options の設定）を変えます。id は list_roles / list_options の option id。value は数値・true/false・選択肢の文字列。",
            "{\"type\":\"object\",\"properties\":{" +
            "\"changes\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{" +
            "\"id\":{\"type\":\"string\"}," +
            "\"value\":{\"description\":\"数値・真偽値・選択肢の文字列\"}},\"required\":[\"id\",\"value\"]}}},\"required\":[\"changes\"]}"),
        Tool("set_vanilla_settings",
            "バニラ（Among Us 本来）の設定を変えます。settings は {名前: 値}。使える名前の例: NumImpostors, KillCooldown, PlayerSpeedMod, CrewLightMod, ImpostorLightMod, KillDistance(0=短い 1=普通 2=長い), NumEmergencyMeetings, EmergencyCooldown, DiscussionTime, VotingTime, NumCommonTasks, NumShortTasks, NumLongTasks, ConfirmImpostor, AnonymousVotes, VisualTasks, TaskBarMode(0=常に 1=会議時 2=なし), MapId(0=スケルド 1=ミラ 2=ポーラス 4=エアシップ 5=ファングル)。",
            "{\"type\":\"object\",\"properties\":{\"settings\":{\"type\":\"object\",\"additionalProperties\":true}},\"required\":[\"settings\"]}"),
        Tool("say",
            "部屋主にメッセージを伝えます（AI ボタンのパネルと、部屋主のチャット欄に表示）。public を true にするとロビーの全員のチャットに送ります。",
            "{\"type\":\"object\",\"properties\":{\"message\":{\"type\":\"string\"},\"public\":{\"type\":\"boolean\"}},\"required\":[\"message\"]}"),
        Tool("undo_changes",
            "AI が変えた設定を、変える前の状態に戻します。",
            "{\"type\":\"object\",\"properties\":{}}"),
    };

    private static JsonObject Tool(string name, string description, string schema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = JsonNode.Parse(schema),
    };

    public static JsonNode Call(string name, JsonObject args)
    {
        EnsureUsable();
        return name switch
        {
            "get_lobby_state" => GetLobbyState(),
            "list_roles" => ListRoles(args),
            "set_roles" => SetRoles(args),
            "set_options" or "set_role_options" => SetOptions(args),
            "list_options" => ListOptions(args),
            "set_vanilla_settings" => SetVanilla(args),
            "say" => Say(args),
            "undo_changes" => new JsonObject { ["result"] = AiAssistUndo.Restore() },
            _ => throw new AiAssistException($"{name} という道具はありません"),
        };
    }

    /// <summary>部屋主・開始前の画面・AIアシストがオンのときだけ使える</summary>
    private static void EnsureUsable()
    {
        if (!AiAssistUI.Enabled) throw new AiAssistException("部屋主が AI アシストをオフにしています");
        if (!AiAssistUI.InLobby) throw new AiAssistException("今は開始前の画面（ロビー）ではないので使えません");
        if (!AmongUsClient.Instance.AmHost) throw new AiAssistException("部屋主ではないので設定を変えられません");
    }

    // ───────── 状態を読む ─────────

    internal static readonly string[] VanillaKeys =
    {
        "NumImpostors", "KillCooldown", "PlayerSpeedMod", "CrewLightMod", "ImpostorLightMod", "KillDistance",
        "NumEmergencyMeetings", "EmergencyCooldown", "DiscussionTime", "VotingTime",
        "NumCommonTasks", "NumShortTasks", "NumLongTasks", "ConfirmImpostor", "AnonymousVotes", "VisualTasks", "TaskBarMode", "MapId",
    };

    private static JsonNode GetLobbyState()
    {
        var players = new JsonArray();
        foreach (PlayerControl p in PlayerControl.AllPlayerControls)
        {
            if (p == null || p.Data == null) continue;
            players.Add(p.Data.PlayerName + (p.AmOwner ? "（部屋主）" : ""));
        }
        var opts = GameOptionsManager.Instance.CurrentGameOptions;
        var vanilla = new JsonObject();
        foreach (var key in VanillaKeys)
        {
            var v = GetVanilla(opts, key);
            if (v != null) vanilla[key] = v;
        }

        var enabled = new JsonArray();
        foreach (var e in AllRoleEntries())
            if (e.Count > 0 && e.Percent > 0) enabled.Add($"{e.Name}（{e.Id}） {e.Count}人 {e.Percent}%");

        var mode = CustomOptionManager.GetCustomOptions().FirstOrDefault(o => o.FieldInfo?.Name == "ModeOption");
        return new JsonObject
        {
            ["player_count"] = players.Count,
            ["players"] = players,
            ["max_players"] = SafeInt(() => opts.MaxPlayers),
            ["map"] = ((MapNames)opts.MapId).ToString(),
            ["mode"] = mode != null ? mode.GetCurrentSelectionString() : "",
            ["vanilla_settings"] = vanilla,
            ["enabled_roles"] = enabled,
            ["note"] = "役職以外の MOD 設定は list_options、役職ごとの細かい設定は list_roles の include_options で見られます。",
        };
    }

    private static int SafeInt(Func<int> f)
    {
        try { return f(); } catch { return 0; }
    }

    private static string SafeString(Func<string> f)
    {
        try { return f() ?? ""; } catch { return ""; }
    }

    /// <summary>設定画面に出ている役職（ふつう・幽霊・モディファイア）ひとつぶん</summary>
    private sealed class RoleEntry
    {
        public string Id;
        public string Name;
        public string Team;
        public int Count;
        public int Percent;
        public CustomOption[] Options;
        public Func<string> Description;
        /// <summary>手元の値だけ変える（同期はまとめて行う）</summary>
        public Action<byte, int> SetLocal;
    }

    private static IEnumerable<RoleEntry> AllRoleEntries()
    {
        foreach (var ro in RoleOptionManager.RoleOptions ?? Array.Empty<RoleOptionManager.RoleOption>())
        {
            if (!CustomRoleManager.AllRolesByRoleId.TryGetValue((int)ro.RoleId, out var rb) || rb.HiddenOption) continue;
            yield return new RoleEntry
            {
                Id = ro.RoleId.ToString(),
                Name = ModTranslation.GetString(rb.RoleName),
                Team = rb.OptionTeam.ToString().ToLowerInvariant(),
                Count = ro.NumberOfCrews,
                Percent = ro.Percentage,
                Options = ro.Options ?? Array.Empty<CustomOption>(),
                Description = () => ModTranslation.GetString(rb.RoleName + ".Description"),
                SetLocal = ro.UpdateValues,
            };
        }
        foreach (var go in RoleOptionManager.GhostRoleOptions ?? Array.Empty<RoleOptionManager.GhostRoleOption>())
        {
            if (!CustomRoleManager.AllGhostRolesByRoleId.TryGetValue((int)go.RoleId, out var gb) || gb.HiddenOption) continue;
            yield return new RoleEntry
            {
                Id = go.RoleId.ToString(),
                Name = ModTranslation.GetString(gb.RoleName),
                Team = "ghost",
                Count = go.NumberOfCrews,
                Percent = go.Percentage,
                Options = go.Options ?? Array.Empty<CustomOption>(),
                Description = () => ModTranslation.GetString(gb.RoleName + ".Description"),
                SetLocal = go.UpdateValues,
            };
        }
        foreach (var mo in RoleOptionManager.ModifierRoleOptions ?? Array.Empty<RoleOptionManager.ModifierRoleOption>())
        {
            if (!CustomRoleManager.AllModifiersByModifierRoleId.TryGetValue((int)mo.ModifierRoleId, out var mb) || mb.HiddenOption) continue;
            yield return new RoleEntry
            {
                Id = mo.ModifierRoleId.ToString(),
                Name = ModTranslation.GetString(mb.RoleName),
                Team = "modifier",
                Count = mo.NumberOfCrews,
                Percent = mo.Percentage,
                Options = mo.Options ?? Array.Empty<CustomOption>(),
                Description = () => ModTranslation.GetString(mb.RoleName + ".Description"),
                SetLocal = (n, p) => mo.UpdateValues(n, p, mo.MaxImpostors, mo.ImpostorChance, mo.MaxNeutrals, mo.NeutralChance, mo.MaxCrewmates, mo.CrewmateChance),
            };
        }
    }

    private static RoleEntry FindRole(List<RoleEntry> entries, string key)
    {
        key = (key ?? "").Trim();
        string compact = key.Replace(" ", "");
        return entries.FirstOrDefault(e => string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault(e => e.Name == key)
            ?? entries.FirstOrDefault(e => e.Name.Replace(" ", "") == compact);
    }

    private static JsonNode ListRoles(JsonObject args)
    {
        string team = Str(args["team"])?.ToLowerInvariant() ?? "all";
        bool enabledOnly = Bool(args["enabled_only"]);
        bool includeOptions = Bool(args["include_options"]);
        bool includeDesc = Bool(args["include_description"]);
        var only = (args["roles"] as JsonArray)?.Select(Str).Where(x => x != null).ToList();

        var entries = AllRoleEntries().ToList();
        IEnumerable<RoleEntry> list = entries;
        if (only != null && only.Count > 0)
            list = only.Select(k => FindRole(entries, k)).Where(e => e != null).Distinct();
        else
        {
            if (team != "all") list = list.Where(e => e.Team == team);
            if (enabledOnly) list = list.Where(e => e.Count > 0 && e.Percent > 0);
        }

        var arr = new JsonArray();
        foreach (var e in list)
        {
            var o = new JsonObject
            {
                ["id"] = e.Id,
                ["name"] = e.Name,
                ["team"] = e.Team,
                ["count"] = e.Count,
                ["percent"] = e.Percent,
            };
            if (includeDesc)
            {
                string d = SafeString(e.Description).Replace("\n", " ");
                o["description"] = d.Length > 300 ? d[..300] + "…" : d;
            }
            if (includeOptions && e.Options.Length > 0)
            {
                var opts = new JsonArray();
                foreach (var x in e.Options) opts.Add(DescribeOption(x, true));
                o["options"] = opts;
            }
            arr.Add(o);
        }
        return new JsonObject { ["roles"] = arr, ["total"] = arr.Count };
    }

    private static JsonObject DescribeOption(CustomOption option, bool withChoices)
    {
        var o = new JsonObject
        {
            ["id"] = option.Id,
            ["name"] = ModTranslation.GetString(option.Name),
            ["value"] = SafeString(option.GetCurrentSelectionString),
        };
        if (option.ParentOption != null && !option.ShouldDisplay()) o["active"] = false;
        if (!withChoices) return o;

        switch (option.Attribute)
        {
            case CustomOptionBoolAttribute:
                o["type"] = "bool";
                break;
            case CustomOptionFloatAttribute f:
                o["type"] = "number"; o["min"] = f.Min; o["max"] = f.Max; o["step"] = f.Step;
                break;
            case CustomOptionIntAttribute i:
                o["type"] = "number"; o["min"] = i.Min; o["max"] = i.Max; o["step"] = i.Step;
                break;
            case CustomOptionByteAttribute b:
                o["type"] = "number"; o["min"] = b.Min; o["max"] = b.Max; o["step"] = b.Step;
                break;
            default:
                o["type"] = "choice";
                var choices = new JsonArray();
                for (int idx = 0; idx < option.Selections.Length; idx++) choices.Add(ChoiceText(option, idx));
                o["choices"] = choices;
                break;
        }
        return o;
    }

    private static string ChoiceText(CustomOption option, int index)
    {
        try { return UIHelper.FormatOptionValue(option.Selections[index], option); }
        catch { return option.Selections[index]?.ToString() ?? index.ToString(); }
    }

    private static JsonNode ListOptions(JsonObject args)
    {
        string category = Str(args["category"]);
        var result = new JsonArray();
        foreach (var cat in CustomOptionManager.GetOptionCategories())
        {
            if (cat.IsModifier) continue;
            var options = cat.Options.Where(o => o.ParentRole == null && o.ParentGhostRole == null && o.ParentModifierRole == null).ToArray();
            if (options.Length == 0) continue;
            string catName = ModTranslation.GetString(cat.Name);
            bool match = category != null && (string.Equals(cat.Id, category, StringComparison.OrdinalIgnoreCase) || cat.Name == category || catName == category);
            if (category != null && !match) continue;
            var opts = new JsonArray();
            foreach (var o in options) opts.Add(DescribeOption(o, match));
            result.Add(new JsonObject { ["category"] = cat.Id, ["name"] = catName, ["options"] = opts });
        }
        if (category != null && result.Count == 0) throw new AiAssistException($"カテゴリ {category} が見つかりません");
        return new JsonObject { ["categories"] = result };
    }

    // ───────── 変える ─────────

    private static JsonNode SetRoles(JsonObject args)
    {
        if (args["changes"] is not JsonArray changes) throw new AiAssistException("changes がありません");
        AiAssistUndo.TakeSnapshotIfNeeded();
        var entries = AllRoleEntries().ToList();
        var done = new JsonArray();
        var errors = new JsonArray();
        var touched = new HashSet<string>();
        foreach (var c in changes.OfType<JsonObject>())
        {
            string key = Str(c["role"]);
            var e = FindRole(entries, key);
            if (e == null) { errors.Add($"{key}: 役職が見つかりません"); continue; }
            int count = Math.Clamp(Int(c["count"]) ?? e.Count, 0, 15);
            int percent = Math.Clamp(Int(c["percent"]) ?? (e.Percent == 0 ? 100 : e.Percent), 0, 100);
            e.SetLocal((byte)count, percent);
            touched.Add(e.Id);
            done.Add($"{e.Name} {count}人 {percent}%");
        }
        int disabled = 0;
        if (Bool(args["disable_others"]))
        {
            foreach (var e in entries)
            {
                if (touched.Contains(e.Id) || e.Count == 0 || e.Percent == 0) continue;
                e.SetLocal(0, e.Percent);
                disabled++;
            }
        }
        // 1 役職ずつ送ると何十回も RPC が飛ぶので、最後に一度だけまとめて同期する
        if (done.Count > 0 || disabled > 0) RoleOptionManager.RpcSyncRoleOptionsAll();
        string log = ModTranslation.GetString("AiAssist.LogRoles", done.Count);
        if (disabled > 0) log += "・" + ModTranslation.GetString("AiAssist.LogDisabled", disabled);
        AfterChange(log);
        return new JsonObject { ["changed"] = done, ["disabled_others"] = disabled, ["errors"] = errors };
    }

    private static JsonNode SetOptions(JsonObject args)
    {
        if (args["changes"] is not JsonArray changes) throw new AiAssistException("changes がありません");
        AiAssistUndo.TakeSnapshotIfNeeded();
        var all = CustomOptionManager.GetCustomOptions();
        var done = new JsonArray();
        var errors = new JsonArray();
        foreach (var c in changes.OfType<JsonObject>())
        {
            string id = Str(c["id"]);
            var option = all.FirstOrDefault(o => o.Id == id) ?? all.FirstOrDefault(o => o.FieldInfo?.Name == id);
            if (option == null) { errors.Add($"{id}: 設定が見つかりません"); continue; }
            int sel = FindSelection(option, c["value"]);
            if (sel < 0) { errors.Add($"{id}: {c["value"]?.ToJsonString()} は選べません"); continue; }
            option.UpdateSelection((byte)sel);
            done.Add($"{ModTranslation.GetString(option.Name)} = {SafeString(option.GetCurrentSelectionString)}");
        }
        if (done.Count > 0) CustomOptionManager.RpcSyncOptionsAll();
        AfterChange(ModTranslation.GetString("AiAssist.LogOptions", done.Count));
        return new JsonObject { ["changed"] = done, ["errors"] = errors };
    }

    /// <summary>AI が渡した値に合う選択肢の番号を探す（見つからなければ -1）</summary>
    private static int FindSelection(CustomOption option, JsonNode value)
    {
        if (value == null) return -1;
        var sels = option.Selections;
        var jv = value as JsonValue;
        string text = value.ToString().Trim();

        if (option.IsBooleanOption)
        {
            if (jv != null && jv.TryGetValue(out bool b)) return b ? 1 : 0;
            switch (text.ToLowerInvariant())
            {
                case "true" or "on" or "1" or "はい" or "オン" or "有効": return 1;
                case "false" or "off" or "0" or "いいえ" or "オフ" or "無効": return 0;
                default: return -1;
            }
        }

        double? num = null;
        if (jv != null && jv.TryGetValue(out double d)) num = d;
        else if (double.TryParse(text.TrimEnd('s', '秒', '%', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d2)) num = d2;

        // 数値の設定なら、いちばん近い選択肢
        if (num != null && option.Attribute is CustomOptionFloatAttribute or CustomOptionIntAttribute or CustomOptionByteAttribute)
        {
            int best = -1;
            double bestDiff = double.MaxValue;
            for (int i = 0; i < sels.Length; i++)
            {
                double diff = Math.Abs(Convert.ToDouble(sels[i], CultureInfo.InvariantCulture) - num.Value);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            return best;
        }

        // 選択肢なら、表示名か内部名が一致するもの
        for (int i = 0; i < sels.Length; i++)
        {
            if (string.Equals(ChoiceText(option, i), text, StringComparison.OrdinalIgnoreCase)) return i;
            if (string.Equals(sels[i]?.ToString(), text, StringComparison.OrdinalIgnoreCase)) return i;
        }
        if (num != null && num >= 0 && num < sels.Length && Math.Floor(num.Value) == num.Value) return (int)num.Value; // 番号での指定
        return -1;
    }

    private static JsonNode SetVanilla(JsonObject args)
    {
        if (args["settings"] is not JsonObject settings) throw new AiAssistException("settings がありません");
        AiAssistUndo.TakeSnapshotIfNeeded();
        var opts = GameOptionsManager.Instance.CurrentGameOptions;
        var done = new JsonArray();
        var errors = new JsonArray();
        foreach (var (key, value) in settings)
        {
            try
            {
                if (SetVanillaValue(opts, key, value)) done.Add($"{key} = {GetVanilla(opts, key)?.ToJsonString()}");
                else errors.Add($"{key}: その名前の設定はありません");
            }
            catch (Exception e) { errors.Add($"{key}: {e.Message}"); }
        }
        if (done.Count > 0) DynamicLobbies.RpcSyncOption(opts);
        AfterChange(ModTranslation.GetString("AiAssist.LogVanilla", done.Count));
        return new JsonObject { ["changed"] = done, ["errors"] = errors };
    }

    internal static JsonNode GetVanilla(IGameOptions opts, string key)
    {
        try
        {
            if (Enum.TryParse(key, true, out Int32OptionNames i)) return opts.GetInt(i);
            if (Enum.TryParse(key, true, out FloatOptionNames f)) return Math.Round(opts.GetFloat(f), 3);
            if (Enum.TryParse(key, true, out BoolOptionNames b)) return opts.GetBool(b);
            if (Enum.TryParse(key, true, out ByteOptionNames by)) return opts.GetByte(by);
        }
        catch { }
        return null;
    }

    internal static bool SetVanillaValue(IGameOptions opts, string key, JsonNode value)
    {
        string s = value?.ToString() ?? "";
        if (Enum.TryParse(key, true, out Int32OptionNames i))
        {
            opts.SetInt(i, (int)Math.Round(double.Parse(s, CultureInfo.InvariantCulture)));
            return true;
        }
        if (Enum.TryParse(key, true, out FloatOptionNames f))
        {
            opts.SetFloat(f, float.Parse(s, CultureInfo.InvariantCulture));
            return true;
        }
        if (Enum.TryParse(key, true, out BoolOptionNames b))
        {
            opts.SetBool(b, s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1");
            return true;
        }
        if (Enum.TryParse(key, true, out ByteOptionNames by))
        {
            opts.SetByte(by, (byte)Math.Round(double.Parse(s, CultureInfo.InvariantCulture)));
            return true;
        }
        return false;
    }

    private static JsonNode Say(JsonObject args)
    {
        string message = Str(args["message"]) ?? "";
        if (message.Length == 0) throw new AiAssistException("message が空です");
        if (message.Length > 1000) message = message[..1000];
        AiAssistUI.LastAiMessage = message;
        if (Bool(args["public"]))
            PlayerControl.LocalPlayer.RpcSendChat("[AI] " + (message.Length > 100 ? message[..100] : message));
        else if (HudManager.Instance?.Chat != null)
            HudManager.Instance.Chat.AddChat(PlayerControl.LocalPlayer, "[AI] " + message);
        return new JsonObject { ["ok"] = true };
    }

    /// <summary>変更のあと：保存して、開いている設定画面は閉じる（古い値が出たままにならないように）</summary>
    internal static void AfterChange(string log)
    {
        try { CustomOptionSaver.Save(); } catch (Exception e) { Logger.Error("[AiAssist] 保存に失敗: " + e.Message); }
        try
        {
            var menu = UnityEngine.Object.FindObjectOfType<GameSettingMenu>();
            if (menu != null) menu.Close();
        }
        catch { }
        AiAssistUI.AddLog(log);
    }

    private static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue(out string s) ? s : null;

    private static bool Bool(JsonNode n)
    {
        if (n is not JsonValue v) return false;
        if (v.TryGetValue(out bool b)) return b;
        return v.TryGetValue(out string s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static int? Int(JsonNode n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return (int)Math.Round(d);
        if (v.TryGetValue(out string s) && int.TryParse(s, out int si)) return si;
        return null;
    }
}

/// <summary>AI が変える前の状態を覚えておき、「元に戻す」で戻す</summary>
public static class AiAssistUndo
{
    private static Dictionary<RoleId, (byte n, int p)> roles;
    private static Dictionary<GhostRoleId, (byte n, int p)> ghosts;
    private static Dictionary<ModifierRoleId, (byte n, int p, int a, int b, int c, int d, int e, int f)> modifiers;
    private static Dictionary<string, byte> options;
    private static Dictionary<string, JsonNode> vanilla;

    public static bool HasSnapshot => roles != null;

    public static void TakeSnapshotIfNeeded()
    {
        if (HasSnapshot) return;
        roles = RoleOptionManager.RoleOptions.ToDictionary(o => o.RoleId, o => (o.NumberOfCrews, o.Percentage));
        ghosts = RoleOptionManager.GhostRoleOptions.ToDictionary(o => o.RoleId, o => (o.NumberOfCrews, o.Percentage));
        modifiers = RoleOptionManager.ModifierRoleOptions.ToDictionary(o => o.ModifierRoleId,
            o => (o.NumberOfCrews, o.Percentage, o.MaxImpostors, o.ImpostorChance, o.MaxNeutrals, o.NeutralChance, o.MaxCrewmates, o.CrewmateChance));
        options = new Dictionary<string, byte>();
        foreach (var o in CustomOptionManager.GetCustomOptions()) options.TryAdd(o.Id, o.Selection);
        var opts = GameOptionsManager.Instance.CurrentGameOptions;
        vanilla = new Dictionary<string, JsonNode>();
        foreach (var key in AiAssistTools.VanillaKeys)
        {
            var v = AiAssistTools.GetVanilla(opts, key);
            if (v != null) vanilla[key] = v;
        }
    }

    public static void Clear()
    {
        roles = null; ghosts = null; modifiers = null; options = null; vanilla = null;
    }

    public static string Restore()
    {
        if (!HasSnapshot) return ModTranslation.GetString("AiAssist.NothingToUndo");
        int roleChanges = 0, optionChanges = 0, vanillaChanges = 0;
        foreach (var ro in RoleOptionManager.RoleOptions)
        {
            if (roles.TryGetValue(ro.RoleId, out var v) && (v.n != ro.NumberOfCrews || v.p != ro.Percentage))
            {
                ro.UpdateValues(v.n, v.p);
                roleChanges++;
            }
        }
        foreach (var go in RoleOptionManager.GhostRoleOptions)
        {
            if (ghosts.TryGetValue(go.RoleId, out var v) && (v.n != go.NumberOfCrews || v.p != go.Percentage))
            {
                go.UpdateValues(v.n, v.p);
                roleChanges++;
            }
        }
        foreach (var mo in RoleOptionManager.ModifierRoleOptions)
        {
            if (modifiers.TryGetValue(mo.ModifierRoleId, out var v) && (v.n != mo.NumberOfCrews || v.p != mo.Percentage))
            {
                mo.UpdateValues(v.n, v.p, v.a, v.b, v.c, v.d, v.e, v.f);
                roleChanges++;
            }
        }
        foreach (var o in CustomOptionManager.GetCustomOptions())
        {
            if (options.TryGetValue(o.Id, out var sel) && o.Selection != sel)
            {
                o.UpdateSelection(sel);
                optionChanges++;
            }
        }
        var opts = GameOptionsManager.Instance.CurrentGameOptions;
        foreach (var (key, value) in vanilla)
        {
            if (AiAssistTools.GetVanilla(opts, key)?.ToJsonString() == value.ToJsonString()) continue;
            AiAssistTools.SetVanillaValue(opts, key, value);
            vanillaChanges++;
        }

        // 変わったものだけ、まとめて同期する
        if (roleChanges > 0) RoleOptionManager.RpcSyncRoleOptionsAll();
        if (optionChanges > 0) CustomOptionManager.RpcSyncOptionsAll();
        if (vanillaChanges > 0) DynamicLobbies.RpcSyncOption(opts);

        int total = roleChanges + optionChanges + vanillaChanges;
        Clear();
        AiAssistTools.AfterChange(ModTranslation.GetString("AiAssist.LogUndo", total));
        return ModTranslation.GetString("AiAssist.Undone", total);
    }
}
