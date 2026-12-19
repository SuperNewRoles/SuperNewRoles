using System;
using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Assignment;
using Xunit;
using Team = SuperNewRoles.Roles.AssignedTeamType;

namespace SuperNewRoles.Tests;

public class AssignmentPlannerTests
{
    [Fact]
    public void FilteredLoversCannotUseRollsFromUnavailablePairs()
    {
        var lovers = new ModifierDraw(ModifierRoleId.Lovers, 1, s => s.Team == Team.Crewmate, [1]);
        var plan = new AssignmentPlanner(new Random(10), 2, 2, 0, 0, 0, 0, 0, [], [], [], lovers).Build();
        Assert.Empty(plan.Couples);
        Assert.Equal(1, lovers.PairsFor(2));
    }

    [Fact]
    public void ModifierRescueCannotTradeGuaranteedNeutralForGuaranteedCrew()
    {
        var plan = Draw([Single(RoleId.Moira, Team.Neutral), Single(RoleId.Sheriff, Team.Crewmate)],
            crew: 1, modifiers: [new(ModifierRoleId.JumboModifier, 1, s => s.Role == RoleId.Sheriff)]);
        Assert.True(plan.Has(RoleId.Moira));
        Assert.False(plan.Has(RoleId.Sheriff));
    }

    [Fact]
    public void EqualAndWeightedTicketsKeepTheirRelativeChances()
    {
        foreach (var (first, second, expected) in new[] { (100, 100, 5000), (30, 70, 3000) })
        {
            var planner = new AssignmentPlanner(new Random(123), 0, 1, 0, 0, 0, 0, 1,
                [Single(RoleId.Sheriff, Team.Crewmate, first), Single(RoleId.Bait, Team.Crewmate, second)],
                [], [], new(ModifierRoleId.Lovers, 0, _ => false));
            int hits = Enumerable.Range(0, 10000).Count(_ => planner.Build().Has(RoleId.Sheriff));
            Assert.InRange(hits, expected - 200, expected + 200);
        }
    }

    [Fact]
    public void LoversAreUniformAcrossAllowedPairsAndCanStillFillAllPairs()
    {
        var random = new Random(1234);
        int mixed = 0;
        for (int i = 0; i < 10000; i++)
        {
            var plan = new AssignmentPlanner(random, 3, 12, 0, 0, 0, 0, 0,
                [], [], [], new(ModifierRoleId.Lovers, 1, _ => true)).Build();
            var pair = Assert.Single(plan.Couples);
            if (plan.Slots[pair.First].Team == Team.Impostor || plan.Slots[pair.Second].Team == Team.Impostor)
                mixed++;
        }
        // 3*12 / (3*12 + 12*11/2) = 35.29%
        Assert.InRange(mixed, 3300, 3750);
        for (int i = 0; i < 100; i++)
        {
            var full = new AssignmentPlanner(random, 3, 3, 0, 0, 0, 0, 0,
                [], [], [], new(ModifierRoleId.Lovers, 3, _ => true)).Build();
            Assert.Equal(3, full.Couples.Count);
        }
    }

    [Fact]
    public void NeutralRetryReleasesLaterExclusivityClaims()
    {
        var tickets = new List<AssignmentTicket> {
            Single(RoleId.LoversBreaker, Team.Neutral), Single(RoleId.Jackal, Team.Neutral, 10),
            Single(RoleId.Sheriff, Team.Crewmate)
        };
        var plan = new AssignmentPlanner(new Random(1), 1, 3, 0, 0, 1, 1, 1, tickets,
            [new(1, [RoleId.Jackal, RoleId.Sheriff])], [], new(ModifierRoleId.Lovers, 0, _ => false)).Build();
        Assert.True(plan.Has(RoleId.Jackal));
        Assert.False(plan.Has(RoleId.Sheriff));
    }

    [Fact]
    public void RescueCanSwapTwoGuaranteedSlotsWithoutDroppingEither()
    {
        var tickets = new List<AssignmentTicket> {
            Single(RoleId.Bait, Team.Crewmate, 100, 2), Single(RoleId.Sheriff, Team.Crewmate, 100, 2)
        };
        for (int seed = 0; seed < 30; seed++)
        {
            var plan = new AssignmentPlanner(new Random(seed), 0, 2, 0, 0, 0, 0, 2, tickets,
                [], [], new(ModifierRoleId.Lovers, 1, s => s.Role == RoleId.Sheriff)).Build();
            Assert.Single(plan.Couples);
            Assert.Equal(2, plan.Groups.Count);
        }
    }

    [Fact]
    public void ChangedPlayersRetryOnceBeforeSending()
    {
        int attempts = 0, sent = 0, discarded = 0;
        Assert.True(AssignmentTransaction.Run(() => ++attempts == 1 ? null : () => sent++,
            _ => discarded++, () => throw new Exception()));
        Assert.Equal((2, 1, 1), (attempts, sent, discarded));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void PreparationFailureFallsBackOnce(bool throws, int expectedAttempts)
    {
        int attempts = 0, fallback = 0;
        Assert.False(AssignmentTransaction.Run(() =>
        {
            attempts++;
            if (throws) throw new InvalidOperationException();
            return null;
        }, _ => { }, () => fallback++));
        Assert.Equal((expectedAttempts, 1), (attempts, fallback));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublishingFailureDoesNotRetryOrFallBack(bool failDuringFallback)
    {
        int sent = 0;
        var failure = new InvalidOperationException();
        void Send() { sent++; throw failure; }
        var thrown = Assert.Throws<InvalidOperationException>(() => AssignmentTransaction.Run(
            () => failDuringFallback ? null : Send, _ => { },
            () => { Assert.True(failDuringFallback); Send(); }));
        Assert.Same(failure, thrown);
        Assert.Equal(1, sent);
    }

    private static AssignmentTicket Single(RoleId id, Team team, int chance = 100, int count = 1) =>
        new(id, team, count, chance, [new(id, team)],
            id == RoleId.LoversBreaker ? plan => plan.HasLoverSource : null);

    private static AssignmentPlan Draw(List<AssignmentTicket> tickets, int crew = 4, int neutral = 2,
        int pairs = 0, int maxCrew = 1, List<ModifierDraw>? modifiers = null, int seed = 0) =>
        new AssignmentPlanner(new Random(seed), 1, crew, 0, 0, 1, neutral, maxCrew, tickets,
            [], modifiers ?? [], new(ModifierRoleId.Lovers, pairs,
                s => s.Role is not (RoleId.LoversBreaker or RoleId.Truelover or RoleId.Cupid))).Build();

    [Fact]
    public void InvalidBreakersReleaseEverySlotAndDoNotConsumeTheLastWeightedTicket()
    {
        var plan = Draw([Single(RoleId.LoversBreaker, Team.Neutral, 100, 2),
            Single(RoleId.Moira, Team.Neutral, 10), Single(RoleId.Sheriff, Team.Crewmate)]);
        Assert.False(plan.Has(RoleId.LoversBreaker));
        Assert.True(plan.Has(RoleId.Moira));
        Assert.True(plan.Has(RoleId.Sheriff));
        Assert.Equal(2, plan.Slots.Count(s => s.Role == RoleId.Crewmate));
    }

    [Theory]
    [InlineData(RoleId.Cupid)]
    [InlineData(RoleId.Truelover)]
    public void GuaranteedBreakerReturnsWhenRedrawProvidesSource(RoleId source)
    {
        var plan = Draw([Single(RoleId.LoversBreaker, Team.Neutral),
            Single(RoleId.Moira, Team.Neutral, 90), Single(source, Team.Neutral, 10)],
            crew: 3, neutral: 2, seed: 0);
        Assert.True(plan.Has(source));
        Assert.True(plan.Has(RoleId.LoversBreaker));
        Assert.False(plan.Has(RoleId.Moira));
        Assert.DoesNotContain(RoleId.LoversBreaker, plan.Cancelled);
    }

    [Fact]
    public void RestoringBreakerCannotBreakExclusivity()
    {
        var plan = new AssignmentPlanner(new Random(0), 1, 3, 0, 0, 1, 2, 1,
            [Single(RoleId.LoversBreaker, Team.Neutral), Single(RoleId.Moira, Team.Neutral, 90),
             Single(RoleId.Cupid, Team.Neutral, 10)], [new(1, [RoleId.LoversBreaker, RoleId.Cupid])],
            [], new(ModifierRoleId.Lovers, 0, _ => false)).Build();
        Assert.True(plan.Has(RoleId.Cupid));
        Assert.False(plan.Has(RoleId.LoversBreaker));
    }

    [Theory]
    [InlineData(RoleId.Cupid)]
    [InlineData(RoleId.Truelover)]
    public void ActualSourceKeepsBreaker(RoleId source)
    {
        var plan = Draw([Single(RoleId.LoversBreaker, Team.Neutral), Single(source, Team.Neutral)]);
        Assert.True(plan.Has(RoleId.LoversBreaker));
        Assert.True(plan.Has(source));
    }

    [Fact]
    public void OnePairSupportsOnlyAsManyBreakersAsRemainingSlots()
    {
        var ticket = Single(RoleId.LoversBreaker, Team.Neutral, 100, 2);
        var valid = Draw([ticket], pairs: 1);
        Assert.Equal(2, valid.Slots.Count(s => s.Role == RoleId.LoversBreaker));
        Assert.Single(valid.Couples);
        var limited = Draw([ticket], crew: 2, pairs: 1);
        Assert.Single(limited.Couples);
        Assert.Single(limited.Slots.Where(s => s.Role == RoleId.LoversBreaker));
        Assert.False(Draw([ticket], crew: 1, pairs: 1).Has(RoleId.LoversBreaker));
    }

    [Fact]
    public void SetReservesBothFactionsOrNeither()
    {
        var set = new AssignmentTicket(RoleId.Samurai, Team.Impostor, 1, 100,
            [new(RoleId.Samurai, Team.Impostor), new(RoleId.Sheriff, Team.Crewmate)]);
        var plan = Draw([set, Single(RoleId.Moira, Team.Neutral)], crew: 1);
        Assert.True(plan.Has(RoleId.Samurai) && plan.Has(RoleId.Sheriff));
        Assert.False(plan.Has(RoleId.Moira));
        Assert.False(Draw([set], maxCrew: 0).Has(RoleId.Samurai));
    }

    [Fact]
    public void ConvertedCrewCanReceiveUnusedRollsWithoutExceedingLimits()
    {
        var draw = new ModifierDraw(ModifierRoleId.JumboModifier, 1, s => s.Role == RoleId.Crewmate);
        var plan = Draw([], modifiers: [draw]);
        var modifier = Assert.Single(plan.Modifiers);
        Assert.Equal(RoleId.Crewmate, plan.Slots[modifier.Index].Role);
    }

    [Fact]
    public void RandomizedGamesRespectLimitsAndDependencies()
    {
        var tickets = new List<AssignmentTicket>
        {
            Single(RoleId.Samurai, Team.Impostor), Single(RoleId.WaveCannon, Team.Impostor),
            Single(RoleId.Cupid, Team.Neutral, 30), Single(RoleId.LoversBreaker, Team.Neutral, 100, 2),
            Single(RoleId.Sheriff, Team.Crewmate, 90, 3), Single(RoleId.Bait, Team.Crewmate),
            new(RoleId.TheThreeLittlePigs, Team.Neutral, 1, 100,
                [new(RoleId.TheFirstLittlePig, Team.Neutral), new(RoleId.TheSecondLittlePig, Team.Neutral),
                 new(RoleId.TheThirdLittlePig, Team.Neutral)])
        };
        var random = new Random(1746);
        for (int i = 0; i < 100_000; i++)
        {
            int crew = random.Next(1, 13), imp = random.Next(1, 4);
            int neutrals = random.Next(7), maxCrew = random.Next(5), maxImp = random.Next(4);
            var plan = new AssignmentPlanner(random, imp, crew, 1, 1, maxImp, neutrals, maxCrew,
                tickets, [new(1, [RoleId.Samurai, RoleId.WaveCannon])], [],
                new(ModifierRoleId.Lovers, random.Next(3), s => s.Team == Team.Crewmate)).Build();
            Assert.Equal(crew + imp + 2, plan.Slots.Count);
            Assert.Equal(imp + 1, plan.Slots.Count(s => s.Team == Team.Impostor));
            Assert.True(plan.Slots.Count(s => s.Team == Team.Neutral) <= neutrals);
            Assert.True(plan.Slots.Count(s => s.Team == Team.Crewmate && s.Role != RoleId.Crewmate) <= maxCrew);
            Assert.True(plan.Slots.Count(s => s.Team == Team.Impostor && s.Role != RoleId.Impostor) <= maxImp);
            Assert.False(plan.Has(RoleId.Samurai) && plan.Has(RoleId.WaveCannon));
            Assert.False(plan.Has(RoleId.LoversBreaker) && !plan.HasLoverSource);
            Assert.Equal(plan.Has(RoleId.TheFirstLittlePig), plan.Has(RoleId.TheSecondLittlePig));
            Assert.Equal(plan.Has(RoleId.TheFirstLittlePig), plan.Has(RoleId.TheThirdLittlePig));
        }
    }
}
