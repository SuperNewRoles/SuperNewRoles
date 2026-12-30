namespace SuperNewRoles.Roles.Ability;

// 発動通知と別端末からの防御結果は前後し得る。古い結果で次の発動を消費しない。
internal sealed class GuardActivation
{
    private int lastConsumed;
    public int Current { get; private set; }
    public bool Consumed => Current <= lastConsumed;

    public void Begin() => Current++;

    public bool TryConsume(int id)
    {
        if (id <= lastConsumed) return false;
        lastConsumed = id;
        return true;
    }
}
