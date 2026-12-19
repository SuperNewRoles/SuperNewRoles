using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;

namespace SuperNewRoles.Roles;


[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.AssignRoleOnDeath))]
public class GhostAssignRole
{
    public static int ImpostorGhostRolePlayerNum = 0;
    public static int NeutralGhostRolePlayerNum = 0;
    public static int CrewmateGhostRolePlayerNum = 0;
    public static Dictionary<GhostRoleId, int> GhostRolePlayerNum = new();
    public static void ClearAndReloads()
    {
        ImpostorGhostRolePlayerNum = int.MaxValue;
        NeutralGhostRolePlayerNum = int.MaxValue;
        CrewmateGhostRolePlayerNum = int.MaxValue;
        GhostRolePlayerNum.Clear();
    }
    public static bool Prefix([HarmonyArgument(0)] PlayerControl player, bool specialRolesAllowed)
    {
        ExPlayerControl exPlayer = player;
        
        // バスカーが偽装死を使っている場合は処理をスキップ
        if (IsBuskerInFakeDeath(exPlayer)) 
        {
            Logger.Debug($"Prefix: バスカー {player.Data.PlayerName} の偽装死により幽霊役職配布をスキップ", "GhostAssignRoles");
            return false;
        }
        
        if (exPlayer.IsAlive()) return false; //生存者は弾く

        // バニラの候補・確率・人数制限を使う。GuardianAngel のみを再実装すると
        // 2026.9.29 で追加された SpiritGuide が配布されなくなる。
        return GetReleaseHauntAbility(exPlayer);
    }

    public static void Postfix([HarmonyArgument(0)] PlayerControl player)
    {
        ExPlayerControl exPlayer = player;
        
        // バスカーが偽装死を使っている場合は幽霊役職を配布しない
        if (IsBuskerInFakeDeath(exPlayer)) 
        {
            Logger.Debug($"Postfix: バスカー {player.Data.PlayerName} の偽装死により幽霊役職配布をスキップ", "GhostAssignRoles");
            return;
        }
        
        if (exPlayer.IsAlive() || exPlayer.GhostRole != GhostRoleId.None) return; // 生存者と割り当て済みの人は弾く
        if (IsSpecialVanillaGhostRole(player.Data.Role.Role)) return;

        bool isAssign = HandleAssign(player);
    }

    // 通常の幽霊にはMOD役職を追加できるが、固有能力を持つバニラ幽霊とは重ねない。
    public static bool IsSpecialVanillaGhostRole(RoleTypes role)
        => RoleManager.IsGhostRole(role)
            && role != RoleTypes.CrewmateGhost
            && role != RoleTypes.ImpostorGhost;

    /// <summary>
    /// 憑依能力を開放するか判定する
    /// </summary>
    /// <param name="player">判定するプレイヤー</param>
    /// <returns>true : 開放する / false : 開放しない</returns>
    public static bool GetReleaseHauntAbility(ExPlayerControl player)
    {
        // バスカーが偽装死を使っている場合は憑依能力を開放しない
        if (IsBuskerInFakeDeath(player)) return false;
        
        if (player.IsAlive()) return false; // 生存している場合は開放しない物として早期return
        
        return true;
        /*
                // 無効化しない設定なら早期リターン
                if (!Mode.PlusMode.PlusGameOptions.IsNotGhostHaveHaunt) return true;
                if (player == null || player.IsBot()) return true; // PLCのnullチェック

                if (!Mode.PlusMode.PlusGameOptions.IsReleasingHauntAfterCompleteTasks) return false;
                else // タスク完了後に開放する設定なら, タスク数の確認処理を行う
                {
                    bool isCompleteTasks;
                    if (player.IsCrew() && !(player.IsMadRoles() || player.IsFriendRoles())) // クルーはタスクが完了次第解放, クルー以外は初期開放
                    {
                        var taskdata = TaskCount.TaskDate(player.Data); // タスク状況の取得
                        isCompleteTasks = taskdata.Item1 >= taskdata.Item2; // 全タスクが完了しているなら, true
                    }
                    else isCompleteTasks = true;

                    return isCompleteTasks;
                }*/
    }

    internal static void RestoreAfterMoiraSwap(ExPlayerControl recipient, GhostRoleId incoming)
    {
        if (recipient.IsDead())
        {
            recipient.SetGhostRole(incoming);
            return;
        }

        ReleaseGhostRole(recipient, incoming);
    }

    internal static void ReleaseGhostRole(ExPlayerControl recipient, GhostRoleId released)
    {
        recipient.SetGhostRole(GhostRoleId.None);
        if (released == GhostRoleId.None || !AmongUsClient.Instance.AmHost ||
            !GhostRolePlayerNum.TryGetValue(released, out int assigned) || assigned <= 0)
            return;

        GhostRolePlayerNum[released] = assigned - 1;
        switch (CustomRoleManager.GetGhostRoleById(released).AssignedTeam)
        {
            case AssignedTeamType.Impostor: ImpostorGhostRolePlayerNum++; break;
            case AssignedTeamType.Neutral: NeutralGhostRolePlayerNum++; break;
            case AssignedTeamType.Crewmate: CrewmateGhostRolePlayerNum++; break;
        }
    }

    public static bool HandleAssign(ExPlayerControl player)
    {
        // バスカーの偽装死時は幽霊役職を配布しない
        if (IsBuskerInFakeDeath(player))
        {
            return false;
        }

        AssignedTeamType assignTeam;
        if (player.IsCrewmate())
            assignTeam = AssignedTeamType.Crewmate;
        else if (player.IsNeutral())
            assignTeam = AssignedTeamType.Neutral;
        else if (player.IsImpostor() && !player.IsMadRoles())
            assignTeam = AssignedTeamType.Impostor;
        else
            return false;
        List<RoleOptionManager.GhostRoleOption> ghostRoles = new();
        foreach (var opt in RoleOptionManager.GhostRoleOptions)
        {
            var ghostRoleBase = CustomRoleManager.GetGhostRoleById(opt.RoleId);
            if (ghostRoleBase == null) continue;
            if (ghostRoleBase.AssignedTeam != assignTeam) continue;
            ghostRoles.Add(opt);
        }
        var assignrole = Assing(ghostRoles);
        if (assignrole == GhostRoleId.None) return false;
        switch (assignTeam)
        {
            case AssignedTeamType.Impostor:
                if (ImpostorGhostRolePlayerNum <= 0)
                    return false;
                ImpostorGhostRolePlayerNum--;
                break;
            case AssignedTeamType.Neutral:
                if (NeutralGhostRolePlayerNum <= 0)
                    return false;
                NeutralGhostRolePlayerNum--;
                break;
            case AssignedTeamType.Crewmate:
                if (CrewmateGhostRolePlayerNum <= 0)
                    return false;
                CrewmateGhostRolePlayerNum--;
                break;

        }

        GhostRolePlayerNum.AddOrUpdate(assignrole, 1);
        player.RpcCustomSetGhostRoleInGame(assignrole);
        return true;
    }

    //アサインする役職を決める
    public static GhostRoleId Assing(List<RoleOptionManager.GhostRoleOption> ghostRoles)
    {
        List<GhostRoleId> Assigns = new();
        List<GhostRoleId> Assignnos = new();
        foreach (var data in ghostRoles)
        {
            //その役職のプレイヤー数を取得
            var count = data.NumberOfCrews;
            //確率を取得
            var selection = data.Percentage;

            //確率が0%ではないかつ、
            //もう割り当てきられてないか(最大人数まで割り当てられていないか)
            if (selection != 0 && count > GhostRolePlayerNum.GetOrDefault(data.RoleId, 0))
            {
                //100%なら100%アサインListに入れる
                if (selection >= 100)
                {
                    Assigns.Add(data.RoleId);
                    //100%アサインリストの中身が0だったら処理しない(100%アサインリストのほうがアサインされるため)
                }
                else if (Assigns.Count <= 0)
                {
                    //確率分だけRoleIdを入れる
                    for (int i = 0; i < selection; i++)
                    {
                        Assignnos.Add(data.RoleId);
                    }
                }
            }
        }
        //100%アサインリストの中身が0ではなかったらランダムに選んでアサイン
        if (Assigns.Count > 0)
        {
            return ModHelpers.GetRandom(Assigns);
            //100%ではない、アサインリストの中身が0ではなかったらランダムに選んでアサイン
        }
        else if (Assignnos.Count > 0)
        {
            return ModHelpers.GetRandom(Assignnos);
        }
        //どっちも中身が0だったら通常の役職(DefaultRole)を返す
        return GhostRoleId.None;
    }

    /// <summary>
    /// バスカーが偽装死を使っているかどうかを判定する
    /// </summary>
    /// <param name="player">判定するプレイヤー</param>
    /// <returns>true : 偽装死中 / false : 偽装死中ではない</returns>
    private static bool IsBuskerInFakeDeath(ExPlayerControl player)
    {
        if (player == null) return false;
        
        // バスカーの役職チェック
        if (player.Role != RoleId.Busker) return false;
        
        // バスカーの偽装死アビリティを取得
        var buskerAbility = player.GetAbility<BuskerPseudocideAbility>();
        if (buskerAbility == null) return false;
        
        // 偽装死エフェクトがアクティブかどうかを確認
        bool isActive = buskerAbility.isEffectActive;
        
        // デバッグログを出力
        Logger.Debug($"バスカー偽装死判定: {player.Data?.PlayerName ?? "Unknown"} - Role={player.Role}, isEffectActive={isActive}, EffectTimer={buskerAbility.EffectTimer}", "GhostAssignRoles");
        
        return isActive;
    }
}
