using System;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class KillDecisionTests
{
    private static TryKillEventData Replay(KillDecision decision)
        => new(null, null, true, CustomDeathType.Kill) { SyncedDecision = decision };

    [Fact]
    public void OnlySelectedGuardAppliesAndNeverRechecksLocalState()
    {
        var sender = new TryKillEventData(null, null, true, CustomDeathType.Kill) { IsEvaluating = true };
        Assert.False(sender.TryResolve(11, () => (true, 3), out _));
        Assert.False(sender.TryResolve(12, () => throw new InvalidOperationException(), out _));
        Assert.False(sender.RefSuccess);

        var receiver = Replay(sender.Decision);
        Assert.False(receiver.TryResolve(12, () => throw new InvalidOperationException(), out _));
        Assert.True(receiver.TryResolve(11, () => throw new InvalidOperationException(), out int activation));
        Assert.Equal(3, activation);
        Assert.False(receiver.TryResolve(11, () => (true, 4), out _));
        Assert.False(receiver.RefSuccess);
    }

    [Fact]
    public void LateGuardCannotCancelSuccessfulKill()
    {
        var receiver = Replay(default);
        Assert.False(receiver.TryResolve(11, () => (true, 1), out _));
        Assert.True(receiver.RefSuccess);
    }

    [Fact]
    public void MissingGuardDoesNotUndoBlock()
    {
        var receiver = Replay(new KillDecision(true, 11, 1));
        TryKillEvent.Dispatch(receiver);
        Assert.False(receiver.RefSuccess);
    }

    [Fact]
    public void NonBlockingEffectPreservesKill()
    {
        var receiver = Replay(new KillDecision(false, 11, 0));
        Assert.True(receiver.TryResolve(11, () => throw new InvalidOperationException(), out _));
        Assert.True(receiver.RefSuccess);
    }

    [Fact]
    public void GuardResultCanArriveBeforeActivationOrAfterNextActivation()
    {
        var guard = new GuardActivation();
        Assert.True(guard.TryConsume(1));
        guard.Begin();
        Assert.True(guard.Consumed);
        guard.Begin();
        Assert.False(guard.TryConsume(1));
        Assert.False(guard.Consumed);
        guard.Begin();
        Assert.True(guard.TryConsume(2));
        Assert.False(guard.Consumed);
        Assert.True(guard.TryConsume(3));
        Assert.True(guard.Consumed);
    }
}
