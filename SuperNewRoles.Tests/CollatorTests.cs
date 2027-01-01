using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class CollatorTests
{
    private static CollatorSample Sample(byte id) => new(id, $"Player{id}", id);

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(15)]
    public void LeavesOneTubeForAnotherPlayer(int capacity)
    {
        var samples = new CollatorSamples(capacity, 1);
        for (int i = 0; i < capacity - 1; i++) Assert.True(samples.Add(Sample(1)));
        Assert.False(samples.Add(Sample(1)));
        Assert.True(samples.Add(Sample(2)));
        Assert.False(samples.Add(Sample(3)));
    }

    [Fact]
    public void CancellingOrSelectingUnknownPlayerDoesNotSpendSamples()
    {
        var samples = new CollatorSamples(3, 1);
        samples.Add(Sample(1));
        samples.Add(Sample(1));
        samples.StartMeeting(1);
        Assert.False(samples.CanCompare);
        Assert.False(samples.Add(Sample(2)));
        samples.EndMeeting(true);
        Assert.True(samples.Add(Sample(2)));
        samples.StartMeeting(1);
        Assert.Null(samples.Select(1));
        Assert.Null(samples.Select(3));
        Assert.Null(samples.Select(1));
        Assert.Null(samples.Selected);
        Assert.Equal(3, samples.Tubes.Count);
        Assert.Equal(1, samples.Remaining);
        Assert.Equal(1, samples.GameRemaining);
    }

    [Fact]
    public void RepeatedComparisonConsumesOneOfEachAndCompactsTubes()
    {
        var samples = new CollatorSamples(5, 3);
        foreach (byte id in new byte[] { 1, 2, 3, 1, 2 }) samples.Add(Sample(id));
        samples.StartMeeting(3);
        for (int i = 0; i < 2; i++)
        {
            Assert.Null(samples.Select(2));
            Assert.NotNull(samples.Select(1));
        }
        Assert.Equal(1, samples.Remaining);
        Assert.Equal((byte)3, Assert.Single(samples.Tubes).Id);
        Assert.False(samples.CanCompare);
    }

    [Fact]
    public void MeetingLimitResetsIndependentlyOfStorage()
    {
        var samples = new CollatorSamples(4, 2);
        foreach (byte id in new byte[] { 1, 2, 1, 2 }) samples.Add(Sample(id));
        samples.StartMeeting(1);
        samples.Select(1);
        Assert.NotNull(samples.Select(2));
        Assert.False(samples.CanCompare);
        samples.StartMeeting(1);
        Assert.Equal(0, samples.Remaining);
        samples.EndMeeting(true);
        Assert.Equal(2, samples.Tubes.Count);
        samples.StartMeeting(1);
        Assert.True(samples.CanCompare);
        samples.Select(1);
        samples.EndMeeting(false);
        Assert.Null(samples.Selected);
        Assert.Empty(samples.Tubes);
        Assert.False(samples.HasSample(1));
        Assert.False(samples.HasSample(2));
    }

    [Fact]
    public void GameLimitCapsEachMeetingWithoutRestrictingCollection()
    {
        var samples = new CollatorSamples(4, 3);
        foreach (byte id in new byte[] { 1, 2, 1, 2 }) samples.Add(Sample(id));
        samples.StartMeeting(2);
        Assert.Equal(2, samples.Remaining);
        Assert.Equal(3, samples.GameRemaining);
        for (int i = 0; i < 2; i++)
        {
            samples.Select(1);
            Assert.NotNull(samples.Select(2));
        }
        samples.EndMeeting(false);
        foreach (byte id in new byte[] { 1, 2, 1, 2 }) samples.Add(Sample(id));
        samples.StartMeeting(2);
        Assert.Equal(1, samples.Remaining);
        Assert.Equal(1, samples.GameRemaining);
        samples.Select(1);
        Assert.NotNull(samples.Select(2));
        Assert.Equal(0, samples.Remaining);
        Assert.Equal(0, samples.GameRemaining);
        samples.EndMeeting(true);
        Assert.True(samples.Add(Sample(3)));
        samples.StartMeeting(10);
        Assert.False(samples.CanCompare);
        Assert.Null(samples.Select(1));
        Assert.Null(samples.Select(2));
        Assert.Equal(3, samples.Tubes.Count);
        Assert.Equal(0, samples.Remaining);
    }

    [Fact]
    public void TransferredRoleKeepsRemainingChecksAndRejectsStaleUpdates()
    {
        var samples = new CollatorSamples(4, 4);
        samples.RecordOwner(1, 7);
        samples.EndMeeting(false);
        Assert.False(samples.SyncRemaining(1, 8, 0));
        Assert.False(samples.SyncRemaining(1, 7, -1));
        Assert.True(samples.SyncRemaining(1, 7, 2));
        Assert.False(samples.SyncRemaining(1, 7, 2));
        Assert.False(samples.SyncRemaining(1, 7, 3));

        samples.RecordOwner(2, 8);
        Assert.False(samples.SyncRemaining(1, 7, 0));
        Assert.False(samples.SyncRemaining(2, 7, 0));
        foreach (byte id in new byte[] { 1, 2, 1, 2 }) samples.Add(Sample(id));
        samples.StartMeeting(10);
        Assert.Equal((2, 2), (samples.Remaining, samples.GameRemaining));
        for (int left = 1; left >= 0; left--)
        {
            samples.Select(1);
            Assert.NotNull(samples.Select(2));
            Assert.Equal((left, left), (samples.Remaining, samples.GameRemaining));
        }
        samples.EndMeeting(false);
        samples.RecordOwner(3, 7);
        samples.StartMeeting(10);
        Assert.Equal((0, 0), (samples.Remaining, samples.GameRemaining));
    }

    [Fact]
    public void DisconnectedDonorKeepsLastTeamAcrossRepeatedComparisons()
    {
        var samples = new CollatorSamples(4, 2);
        foreach (byte id in new byte[] { 1, 2, 1, 2 }) samples.Add(Sample(id));
        int lookups = 0;
        samples.UpdateTeams(id =>
        {
            lookups++;
            return id == 1 ? RoleId.Jackal : RoleId.Crewmate;
        });
        Assert.Equal(2, lookups);
        samples.StartMeeting(2);
        samples.Select(1);
        samples.Deselect(1);
        Assert.Null(samples.Selected);
        samples.UpdateTeams(id => id == 1 ? null : RoleId.Jackal);
        for (int i = 0; i < 2; i++)
        {
            samples.Select(1);
            var pair = samples.Select(2);
            Assert.NotNull(pair);
            Assert.Equal(RoleId.Jackal, pair.Value.First.Team);
            Assert.Equal(RoleId.Jackal, pair.Value.Second.Team);
        }
        Assert.Empty(samples.Tubes);
    }
}
