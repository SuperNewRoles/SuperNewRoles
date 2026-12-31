using SuperNewRoles.Modules.Events.Bases;

namespace SuperNewRoles.Events;

public sealed class MovementCheckEventData : IEventData
{
    public bool Blocked { get; private set; }
    public void Block() => Blocked = true;
    internal void Reset() => Blocked = false;
}

// ローカルプレイヤーの移動制限だけを問い合わせる。購読側では CanMove を再参照しない。
public sealed class MovementCheckEvent : EventTargetBase<MovementCheckEvent, MovementCheckEventData>
{
    private readonly MovementCheckEventData data = new();
    private bool checking;

    internal bool IsBlocked()
    {
        if (checking || !HasListeners) return false;
        checking = true;
        try
        {
            data.Reset();
            Awake(data);
            return data.Blocked;
        }
        finally
        {
            checking = false;
        }
    }
}
