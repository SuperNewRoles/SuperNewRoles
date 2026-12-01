using SuperNewRoles.Modules.Events.Bases;

namespace SuperNewRoles.Events;

public class GuesserShotEventData : IEventData
{
    public PlayerControl killer { get; }
    public PlayerControl target { get; }
    public bool isMisFire { get; }
    public bool TargetSurvived { get; }

    public GuesserShotEventData(PlayerControl killer, PlayerControl target, bool isMisFire, bool targetSurvived = false)
    {
        this.killer = killer;
        this.target = target;
        this.isMisFire = isMisFire;
        TargetSurvived = targetSurvived;
    }
}

public class GuesserShotEvent : EventTargetBase<GuesserShotEvent, GuesserShotEventData>
{
    public static void Invoke(PlayerControl killer, PlayerControl target, bool isMisFire, bool targetSurvived = false)
    {
        var data = new GuesserShotEventData(killer, target, isMisFire, targetSurvived);
        Instance.Awake(data);
    }
}
