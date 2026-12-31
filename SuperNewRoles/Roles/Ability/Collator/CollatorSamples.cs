using System;
using System.Collections.Generic;

namespace SuperNewRoles.Roles.Ability;

internal sealed class CollatorSample(byte id, string name, int colorId)
{
    public byte Id { get; } = id;
    public string Name { get; } = name;
    public int ColorId { get; } = colorId;
    public RoleId Team { get; set; }
}

internal sealed class CollatorSamples(int capacity, int totalChecks)
{
    private readonly List<CollatorSample> tubes = new();
    private readonly Dictionary<byte, CollatorSample> donors = new();
    public int Capacity { get; } = capacity;
    public IReadOnlyList<CollatorSample> Tubes => tubes;
    public bool InMeeting { get; private set; }
    public byte? Selected { get; private set; }
    private int meetingRemaining;
    public int Remaining => Math.Min(meetingRemaining, GameRemaining);
    public int GameRemaining { get; private set; } = totalChecks;
    private (int Meeting, byte Owner)? meetingOwner;

    public void RecordOwner(int meeting, byte owner) => meetingOwner = (meeting, owner);

    public bool SyncRemaining(int meeting, byte sender, int remaining)
    {
        if (meetingOwner != (meeting, sender) || remaining < 0 || remaining >= GameRemaining) return false;
        GameRemaining = remaining;
        return true;
    }

    public bool HasSample(byte id) => donors.ContainsKey(id);

    // 最後の1本だけは、全て同じ人のサンプルになる採取を禁止する。
    public bool CanCollect(byte id) => !InMeeting && tubes.Count < Capacity &&
        (tubes.Count < Capacity - 1 || donors.Count > 1 || !HasSample(id));

    public bool Add(CollatorSample sample)
    {
        if (!CanCollect(sample.Id)) return false;
        if (donors.TryGetValue(sample.Id, out var existing))
        {
            existing.Team = sample.Team;
            sample = existing;
        }
        else donors.Add(sample.Id, sample);
        tubes.Add(sample);
        return true;
    }

    public void UpdateTeams(Func<byte, RoleId?> resolve)
    {
        foreach (var donor in donors.Values)
            if (resolve(donor.Id) is { } team) donor.Team = team;
    }

    public void StartMeeting(int checks)
    {
        if (InMeeting) return;
        InMeeting = true;
        Selected = null;
        meetingRemaining = checks;
    }

    public void EndMeeting(bool keep)
    {
        InMeeting = false;
        Selected = null;
        meetingRemaining = 0;
        if (keep) return;
        tubes.Clear();
        donors.Clear();
    }

    public void Deselect(byte id)
    {
        if (Selected == id) Selected = null;
    }

    public bool CanCompare => InMeeting && Remaining > 0 && donors.Count >= 2;

    private void Consume(CollatorSample sample)
    {
        tubes.Remove(sample);
        if (!tubes.Contains(sample)) donors.Remove(sample.Id);
    }

    public (CollatorSample First, CollatorSample Second)? Select(byte id)
    {
        if (!CanCompare || !donors.TryGetValue(id, out var second)) return null;
        if (Selected == null || Selected == id)
        {
            Selected = Selected == id ? null : id;
            return null;
        }
        var first = donors[Selected.Value];
        Selected = null;
        Consume(first);
        Consume(second);
        meetingRemaining--;
        GameRemaining--;
        return (first, second);
    }
}
