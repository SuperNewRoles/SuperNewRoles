using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.CustomOptions;

namespace SuperNewRoles.Roles.Ability;
public class MadJesterAbility : AbilityBase
{
    private readonly MadJesterData _data;
    private MadmateAbility _madmateAbility;

    public MadJesterAbility(MadJesterData data)
    {
        _data = data;
    }

    public override void AttachToAlls()
    {
        var madmateData = new MadmateData(
            _data.HasImpostorVision,
            _data.CanUseVent,
            _data.CanKnowImpostors,
            _data.KnowImpostorTaskCount,
            _data.IsSpecialTasks ? _data.CustomTasks : null
        );
        _madmateAbility = new MadmateAbility(madmateData);

        Player.AttachAbility(_madmateAbility, new AbilityParentAbility(this));

        SubscribeWithAbility(WrapUpEvent.Instance, OnPlayerExiled);
        SubscribeWithAbility(AdditionalMeetingExileEvent.Instance, OnPlayerExiled);
    }

    internal bool MeetsExileTaskRequirement
    {
        get
        {
            var (completed, total) = ModHelpers.TaskCompletedData(Player.Data);
            return total > 0 && completed == total;
        }
    }

    private void OnPlayerExiled(WrapUpEventData data)
    {
        if (!AmongUsClient.Instance.AmHost || data.exiled?.PlayerId != Player.PlayerId || !data.exiled.IsDead)
            return;

        if (MeetsExileTaskRequirement)
            EndGamer.RpcEndGameImpostorWin();
    }
}

public class MadJesterData
{
    public bool CanUseVent { get; }
    public bool HasImpostorVision { get; }
    public bool CanKnowImpostors { get; }
    public int KnowImpostorTaskCount { get; }
    public bool IsSpecialTasks { get; }
    public TaskOptionData CustomTasks { get; }

    public MadJesterData(bool canUseVent, bool hasImpostorVision, bool canKnowImpostors, int knowImpostorTaskCount, bool isSpecialTasks, TaskOptionData customTasks)
    {
        CanUseVent = canUseVent;
        HasImpostorVision = hasImpostorVision;
        CanKnowImpostors = canKnowImpostors;
        KnowImpostorTaskCount = knowImpostorTaskCount;
        IsSpecialTasks = isSpecialTasks;
        CustomTasks = customTasks;
    }
}
