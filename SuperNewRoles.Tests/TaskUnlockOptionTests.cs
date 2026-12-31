using System.IO;
using System.Reflection;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Impostor;
using SuperNewRoles.Roles.Neutral;
using Xunit;

namespace SuperNewRoles.Tests;

public class TaskUnlockOptionTests
{
    [Fact]
    public void RevenantPreservesTaskCountsAndRaisesLegacyZeroToOne()
    {
        var option = typeof(Necromancer).GetField(nameof(Necromancer.RevenantRequiredTasks))!
            .GetCustomAttribute<CustomOptionIntAttribute>()!;
        var values = option.GenerateSelections();
        Assert.Equal(15, values.Length);
        Assert.Equal(3, values[option.GenerateDefaultSelection()]);
        Assert.Equal(1, values[FileOptionStorage.DecodePresetSelection(option.Id, 0)]);
        for (byte count = 1; count <= 15; count++)
        {
            byte index = FileOptionStorage.DecodePresetSelection(option.Id, count);
            Assert.Equal((int)count, values[index]);
            Assert.Equal(count, FileOptionStorage.EncodePresetSelection(option.Id, index));
        }
    }

    [Theory]
    [InlineData(nameof(Safecracker.SafecrackerKillGuardTask))]
    [InlineData(nameof(Safecracker.SafecrackerExiledGuardTask))]
    [InlineData(nameof(Safecracker.SafecrackerUseVentTask))]
    [InlineData(nameof(Safecracker.SafecrackerUseSaboTask))]
    [InlineData(nameof(Safecracker.SafecrackerIsImpostorLightTask))]
    [InlineData(nameof(Safecracker.SafecrackerCheckImpostorTask))]
    public void SafecrackerPreservesLegacyRatesAndStoresImmediateSeparately(string field)
    {
        var option = typeof(Safecracker).GetField(field)!.GetCustomAttribute<CustomOptionTaskRateAttribute>()!;
        var values = option.GenerateSelections();
        Assert.Equal(22, values.Length);
        Assert.Equal(50f, values[option.GenerateDefaultSelection()]);
        Assert.Equal(CustomOptionTaskRateAttribute.Off, values[0]);
        Assert.Equal(0f, values[1]);
        Assert.True(CustomOptionTaskRateAttribute.IsOff(option, values[0]));
        Assert.False(CustomOptionTaskRateAttribute.IsOff(option, values[1]));
        for (byte stored = 0; stored <= 20; stored++)
        {
            byte index = FileOptionStorage.DecodePresetSelection(option.Id, stored);
            Assert.Equal(stored == 0 ? CustomOptionTaskRateAttribute.Off : stored * 5f, values[index]);
            Assert.Equal(stored, FileOptionStorage.EncodePresetSelection(option.Id, index));
        }
        byte immediate = FileOptionStorage.EncodePresetSelection(option.Id, 1);
        Assert.Equal((byte)1, FileOptionStorage.DecodePresetSelection(option.Id, immediate));
    }

    [Theory]
    [InlineData(0, 0, 0f, true)]
    [InlineData(0, 0, 5f, false)]
    [InlineData(9, 9, CustomOptionTaskRateAttribute.Off, false)]
    [InlineData(4, 9, 50f, false)]
    [InlineData(5, 9, 50f, true)]
    [InlineData(14, 25, 60f, false)]
    [InlineData(15, 25, 60f, true)]
    [InlineData(8, 9, 100f, false)]
    [InlineData(9, 9, 100f, true)]
    public void TaskRateUsesExactThreshold(int completed, int total, float rate, bool expected)
    {
        Assert.Equal(expected, SafecrackerAbility.MeetsTaskRate(completed, total, rate));
    }

    [Fact]
    public void LegacyPresetMigratesOffAndPreservesPositiveRatesWhenSavingImmediateUnlock()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var storage = new FileOptionStorage(directory, "Options.data", "PresetOptions_");
            string sabotage = ComputeMD5Hash.Compute("SafecrackerUseSaboTask");
            string vent = ComputeMD5Hash.Compute("SafecrackerUseVentTask");
            string revenant = ComputeMD5Hash.Compute("RevenantRequiredTasks");
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(3);
            writer.Write(sabotage);
            writer.Write((byte)0);
            writer.Write(vent);
            writer.Write((byte)10);
            writer.Write(revenant);
            writer.Write((byte)0);
            writer.Flush();
            storage.SavePresetRawData(0, bytes.ToArray());

            var (loaded, preset) = storage.LoadPresetSnapshot(0);
            Assert.True(loaded);
            Assert.Equal((byte)0, preset.Options[sabotage]);
            Assert.Equal((byte)11, preset.Options[vent]);
            Assert.Equal((byte)0, preset.Options[revenant]);
            preset.Options[sabotage] = 1;
            storage.SavePresetSnapshot(0, preset);
            var (reloaded, saved) = storage.LoadPresetSnapshot(0);
            Assert.True(reloaded);
            Assert.Equal(preset.Options, saved.Options);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void ImmediateSabotageDoesNotEnableOtherAbilities()
    {
        const float off = CustomOptionTaskRateAttribute.Off;
        var ability = new SafecrackerAbility(off, 1, off, 1, off, 0f, off, off, false,
            null, new TaskOptionData(3, 3, 3));
        Assert.True(ability.CanUseSabo());
        Assert.False(ability.CanUseVent());
        Assert.False(ability.CanKillGuard());
        Assert.False(ability.CanExiledGuard());
        Assert.False(ability.HasImpostorLight());
        Assert.False(ability.CanCheckImpostor());
    }

    [Theory]
    [InlineData(CustomOptionTaskRateAttribute.Off, false)]
    [InlineData(0f, true)]
    public void SafecrackerResolvesOffAndZeroBeforeTasksAreAssigned(float rate, bool enabled)
    {
        var ability = new SafecrackerAbility(rate, 1, rate, 1, rate, rate, rate, rate, false,
            null, new TaskOptionData(3, 3, 3));
        Assert.Equal(enabled, ability.CanKillGuard());
        Assert.Equal(enabled, ability.CanExiledGuard());
        Assert.Equal(enabled, ability.CanUseVent());
        Assert.Equal(enabled, ability.CanUseSabo());
        Assert.Equal(enabled, ability.HasImpostorLight());
        Assert.Equal(enabled, ability.CanCheckImpostor());
    }
}
