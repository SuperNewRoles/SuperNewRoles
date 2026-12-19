using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FluentAssertions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using Xunit;

namespace SuperNewRoles.Tests;

// オプション保存/読込・プリセット名の永続化・チェックサム検証など、
// ファイルベースのストレージ挙動を確認するテスト。
public class OptionStorageTests
{
    [Fact]
    public void ExternalSelectionRequiresConfirmationAndKeepsNewEntries()
    {
        var dir = Directory.CreateTempSubdirectory();
        var editor = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var other = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var originalNames = CustomOptionSaver.presetNames;
        int originalId = CustomOptionSaver.CurrentPreset;
        try
        {
            editor.SavePresetSnapshot(0, new PresetSnapshot());
            editor.SaveOptionData(1, 0, new Dictionary<int, string> { [0] = "A" });
            CustomOptionSaver.SaverLoad(editor);
            other.SavePresetSnapshot(1, new PresetSnapshot());
            other.SaveOptionData(1, 1, new Dictionary<int, string> { [0] = "A", [1] = "B" });
            CustomOptionSaver.TrySwitchPreset(0, editor, out _, out bool conflict).Should().BeFalse();
            conflict.Should().BeTrue();
            other.ReadPresetNamesForUpdate(1, 1).Should().ContainKey(1);
            CustomOptionSaver.PresetNames.Should().ContainKey(1);
            CustomOptionSaver.SelectPreset(0, editor, out _, discardEdits: true).Should().BeTrue();
            CustomOptionSaver.Save(editor).Should().BeTrue();
            other.ReadPresetNamesForUpdate(1, 0).Should().ContainKey(1);
            other.SaveOptionData(1, 0, new Dictionary<int, string> { [0] = "A", [1] = "Replacement" });
            CustomOptionSaver.RemovePreset(1, editor, "B").Should().Contain("updated name");
            other.PresetDataExists(1).Should().BeTrue();
            other.SavePresetSnapshot(0, new PresetSnapshot { Options = new() { ["external"] = 1 } });
            CustomOptionSaver.RemovePreset(0, editor).Should().Contain("changed on disk");
            editor.LoadPresetSnapshot(0).snapshot.Options.Should().ContainKey("external");
            other.ReadPresetNamesForUpdate(1, 0).Should().HaveCount(2);
        }
        finally
        {
            CustomOptionSaver.presetNames = originalNames;
            CustomOptionSaver.CurrentPreset = originalId;
            dir.Delete(true);
        }
    }

    [Fact]
    public void TwoFreshEditorsRequireExplicitReloadAfterFirstSave()
    {
        var dir = Directory.CreateTempSubdirectory();
        var first = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var second = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        int previous = CustomOptionSaver.CurrentPreset;
        var names = CustomOptionSaver.presetNames;
        try
        {
            CustomOptionSaver.presetNames = new();
            CustomOptionSaver.CurrentPreset = 0;
            CustomOptionSaver.SaverLoad(first);
            CustomOptionSaver.SaverLoad(second);
            CustomOptionSaver.Save(first).Should().BeTrue();
            byte[] original = first.LoadPresetRawData(0).data;
            CustomOptionSaver.TrySwitchPreset(0, second, out _, out bool conflict).Should().BeFalse();
            conflict.Should().BeTrue();
            second.LoadPresetRawData(0).data.Should().Equal(original);
            CustomOptionSaver.SelectPreset(0, second, out _, discardEdits: true).Should().BeTrue();
            CustomOptionSaver.Save(second).Should().BeTrue();
        }
        finally
        {
            CustomOptionSaver.presetNames = names;
            CustomOptionSaver.CurrentPreset = previous;
            dir.Delete(true);
        }
    }

    [Fact]
    public void ChangedBodyRejectsStaleEdit()
    {
        var dir = Directory.CreateTempSubdirectory();
        var editor = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var other = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        editor.SavePresetSnapshot(0, new PresetSnapshot());
        editor.RememberLoadedSettings(0, Array.Empty<byte>(), editor.LoadPresetSnapshot(0).snapshot.SourceFile);
        other.SavePresetSnapshot(0, new PresetSnapshot { Options = new() { ["updated"] = 1 } });
        Action save = () => editor.SavePresetData(0, Array.Empty<CustomOption>());
        save.Should().Throw<IOException>().WithMessage("*changed on disk*");
        other.LoadPresetSnapshot(0).snapshot.Options.Should().ContainKey("updated");
    }

    [Fact]
    public void StartupWaitsForFirstWriterAndMissingMetadataBlocksNextSave()
    {
        var dir = Directory.CreateTempSubdirectory();
        var writer = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var reader = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        try
        {
            using var held = writer.AcquirePresetLock();
            writer.SavePresetSnapshot(1, new PresetSnapshot());
            var finish = System.Threading.Tasks.Task.Run(() =>
            {
                System.Threading.Thread.Sleep(150);
                writer.SaveOptionData(1, 1, new Dictionary<int, string> { [1] = "First" });
                held.Dispose();
            });
            CustomOptionSaver.SaverLoad(reader);
            finish.GetAwaiter().GetResult();
            CustomOptionSaver.PresetNames[1].Should().Be("First");
            CustomOptionSaver.Save(reader).Should().BeTrue();
            File.Delete(Path.Combine(dir.FullName, "Options.data"));
            CustomOptionSaver.Save(reader).Should().BeFalse();
            File.Exists(Path.Combine(dir.FullName, "Options.data")).Should().BeFalse();
        }
        finally
        {
            CustomOptionSaver.CurrentPreset = oldId;
            CustomOptionSaver.presetNames = oldNames;
            dir.Delete(true);
        }
    }

    [Fact]
    public void ImportAndNormalPresetOperationsShareLockAndKeepImportedEntry()
    {
        var dir = Directory.CreateTempSubdirectory();
        var editor = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var importer = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        try
        {
            var names = new Dictionary<int, string> { [0] = "Original" };
            editor.SaveOptionData(1, 0, names);
            editor.SavePresetSnapshot(0, new PresetSnapshot());
            CustomOptionSaver.SaverLoad(editor);
            var archive = CreatePresetArchive(editor.BuildOptionDataBytes(1, 0, names),
                new Dictionary<int, byte[]> { [0] = CreatePresetRawData(new() { ["imported"] = 1 }) });
            using (importer.AcquirePresetLock())
            {
                CustomOptionSaver.TryCreatePreset(1, "Copy", editor, out _).Should().BeFalse();
                CustomOptionSaver.Save(editor).Should().BeFalse();
                editor.PresetDataExists(1).Should().BeFalse();
            }
            int imported = PresetImportExportService.ImportPresetsArchive(archive, importer, names, 0, 1).ImportedPresetIds.Single();
            CustomOptionSaver.Save(editor).Should().BeTrue();
            editor.ReadPresetNamesForUpdate(1, 0).Should().ContainKey(imported);
            CustomOptionSaver.TryCreatePreset(imported, "Copy", editor, out _).Should().BeTrue();
            CustomOptionSaver.CurrentPreset.Should().NotBe(imported);
            editor.LoadPresetSnapshot(imported).snapshot.Options.Should().ContainKey("imported");
            editor.ReadPresetNamesForUpdate(1, CustomOptionSaver.CurrentPreset).Should().HaveCount(3);
        }
        finally
        {
            CustomOptionSaver.presetNames = oldNames;
            CustomOptionSaver.CurrentPreset = oldId;
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void FailedFirstMetadataWriteRemovesNewBodies(bool create, int requested)
    {
        var inner = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        var storage = new SaveOptionFailingStorage(inner) { FailCurrentSave = true };
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        try
        {
            CustomOptionSaver.presetNames = new();
            CustomOptionSaver.CurrentPreset = 0;
            CustomOptionSaver.SaverLoad(inner);
            bool saved = create ? CustomOptionSaver.TryCreatePreset(requested, "First", storage, out _)
                : CustomOptionSaver.Save(storage);
            saved.Should().BeFalse();
            inner.GetExistingPresetDataIds().Should().BeEmpty();
            inner.LoadOptionData().success.Should().BeFalse();
            CustomOptionSaver.Save(inner).Should().BeTrue();
        }
        finally
        {
            CustomOptionSaver.presetNames = oldNames;
            CustomOptionSaver.CurrentPreset = oldId;
        }
    }

    [Fact]
    public void ImportRejectsConcurrentWriterAndPreservesItsNamesOnRetry()
    {
        var dir = Directory.CreateTempSubdirectory();
        var first = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var second = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var names = new Dictionary<int, string> { [0] = "First" };
        var stale = new Dictionary<int, string>(names);
        first.SaveOptionData(1, 0, names);
        var archive = CreatePresetArchive(first.BuildOptionDataBytes(1, 0, names),
            new Dictionary<int, byte[]> { [0] = CreatePresetRawData(new() { ["setting"] = 1 }) });
        Action retry = () => PresetImportExportService.ImportPresetsArchive(archive, second, stale, 0, 1);
        using (first.AcquirePresetLock())
            retry.Should().Throw<PresetImportExportException>();
        var imported = PresetImportExportService.ImportPresetsArchive(archive, first, names, 0, 1);
        retry();
        stale.Should().ContainKey(imported.ImportedPresetIds.Single());
        second.ReadPresetNamesForUpdate(1, 0).Should().BeEquivalentTo(stale);
        stale.Should().HaveCount(3);
    }

    [Fact]
    public void MissingDirectoryFileProtectsExistingPresetUntilReload()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        storage.LoadOptionData().success.Should().BeFalse();
        storage.SaveOptionData(1, 0);
        var metadata = Path.Combine(dir.FullName, "Options.data");
        var original = File.ReadAllBytes(metadata);
        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new() { ["original"] = 1 } });
        File.Delete(metadata);
        Action load = () => storage.LoadOptionData();
        load.Should().Throw<IOException>();
        Action save = () => storage.SavePresetData(0, Array.Empty<CustomOption>());
        save.Should().Throw<IOException>();
        storage.LoadPresetSnapshot(0).snapshot.Options.Should().ContainKey("original");
        File.WriteAllBytes(metadata, original);
        storage.LoadOptionData().success.Should().BeTrue();
        save.Should().NotThrow();
    }

    [Fact]
    public void ExcessExclusivitySettingsLeaveReadablePresetIntact()
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        var snapshot = new PresetSnapshot { HasExclusivitySettingsSection = true };
        for (int i = 0; i < PresetRawDataLimits.MaxExclusivitySettings; i++)
            snapshot.ExclusivitySettings.Add(new ExclusivitySettingSnapshot());
        storage.SavePresetSnapshot(0, snapshot);
        snapshot.ExclusivitySettings.Add(new ExclusivitySettingSnapshot());
        Action save = () => storage.SavePresetSnapshot(0, snapshot);
        save.Should().Throw<InvalidDataException>();
        storage.LoadPresetSnapshot(0).snapshot.ExclusivitySettings.Should().HaveCount(PresetRawDataLimits.MaxExclusivitySettings);
    }

    [Fact]
    public void RecoveryRequiresEveryFailedOptionalSectionEvenIfItsSavedListIsEmpty()
    {
        var sections = new[] { nameof(PresetSnapshot.ExclusivitySettings), nameof(PresetSnapshot.CategoryAssignFilters) };
        var snapshot = new PresetSnapshot();
        Action recover = () => CustomOptionSaver.RequireRecoverySections(snapshot, sections);
        recover.Should().Throw<InvalidDataException>().WithMessage("*ExclusivitySettings*");
        snapshot.HasExclusivitySettingsSection = true;
        recover.Should().Throw<InvalidDataException>().WithMessage("*CategoryAssignFilters*");
        snapshot.HasCategoryAssignFilterSection = true;
        recover.Should().NotThrow();
    }

    [Fact]
    public void RestoreContinuesAfterInvalidExclusivityRow()
    {
        var original = RoleOptionManager.LocalExclusivitySettings.ToList();
        try
        {
            var snapshot = new PresetSnapshot
            {
                HasExclusivitySettingsSection = true,
                ExclusivitySettings = new() { null!, new() { MaxAssign = 2, Roles = new() { "Crewmate" } } }
            };
            var failures = new List<string>();
            PresetSnapshotRuntimeApplier.Apply(snapshot, (section, message) => failures.Add(message));
            failures.Should().ContainSingle().Which.Should().Contain("ExclusivitySettings [1]");
            RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle().Which.MaxAssign.Should().Be(2);
        }
        finally
        {
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.LocalExclusivitySettings.AddRange(original);
        }
    }

    [Fact]
    public void FailedRestoreContinuesWithLaterOptionsAndBlocksSavingUntilReload()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        var field = typeof(OptionStorageTests).GetField("_dummyInt",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var first = new CustomOptionIntAttribute("RestoreFailure", 0, 1, 1, 0);
        var last = new CustomOptionIntAttribute("RestoreLater", 0, 1, 1, 0);
        var firstOption = new CustomOption(first, field);
        var lastOption = new CustomOption(last, field);
        CustomOptionManager.CustomOptions.Add(firstOption);
        CustomOptionManager.CustomOptions.Add(lastOption);
        try
        {
            storage.SaveOptionData(1, 1, new Dictionary<int, string> { [1] = "A", [2] = "B" });
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            storage.SavePresetSnapshot(2, new PresetSnapshot { Options = new() { [firstOption.Id] = 1 } });
            CustomOptionSaver.SaverLoad(storage);
            bool fail = true;
            int laterCalls = 0;
            first.ValueChanged += value =>
            {
                if (fail) throw new InvalidOperationException(value == 1 ? "target failure" : "original failure");
            };
            last.ValueChanged += _ => laterCalls++;
            var bytes = storage.LoadPresetRawData(1).data;
            CustomOptionSaver.TrySwitchPreset(2, storage, out string error).Should().BeFalse();
            error.Should().Contain("target failure").And.Contain("original failure");
            laterCalls.Should().Be(1);
            CustomOptionSaver.Save(storage).Should().BeFalse();
            storage.LoadPresetRawData(1).data.Should().Equal(bytes);
            fail = false;
            CustomOptionSaver.TrySwitchPreset(1, storage).Should().BeTrue();
            CustomOptionSaver.Save(storage).Should().BeTrue();
        }
        finally
        {
            CustomOptionManager.CustomOptions.Remove(firstOption);
            CustomOptionManager.CustomOptions.Remove(lastOption);
            CustomOptionSaver.CurrentPreset = oldId;
            CustomOptionSaver.presetNames = oldNames;
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("checksum")]
    [InlineData("apply")]
    [InlineData("directory")]
    public void SwitchFailureKeepsOriginalSelectionAndReportsTarget(string failure)
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        var groups = RoleOptionManager.LocalExclusivitySettings.ToList();
        try
        {
            storage.SaveOptionData(1, 1, new Dictionary<int, string> { [1] = "A", [2] = "Target B" });
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            CustomOptionSaver.SaverLoad(storage);
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.AddLocalExclusivitySetting(7, new[] { "Crewmate" });
            IOptionStorage target = storage;
            if (failure == "checksum")
                storage.SavePresetRawData(2, new byte[] { 1, 0 });
            if (failure == "apply" || failure == "directory")
            {
                var snapshot = new PresetSnapshot { HasExclusivitySettingsSection = true };
                if (failure == "apply") snapshot.ExclusivitySettings.Add(null!);
                target = new SaveOptionFailingStorage(storage) { Replacement = snapshot };
            }
            CustomOptionSaver.TrySwitchPreset(2, target, out string error).Should().BeFalse();
            error.Should().Contain("Target B");
            if (failure == "missing" || failure == "checksum") error.Should().Contain(failure);
            if (failure == "directory") error.Should().Contain("Options.data save failed");
            CustomOptionSaver.CurrentPreset.Should().Be(1);
            RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle().Which.MaxAssign.Should().Be(7);
            storage.LoadOptionData().preset.Should().Be(1);
        }
        finally
        {
            CustomOptionSaver.CurrentPreset = oldId;
            CustomOptionSaver.presetNames = oldNames;
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.LocalExclusivitySettings.AddRange(groups);
            dir.Delete(true);
        }
    }

    [Fact]
    public void ReplacementApplyFailurePreservesActiveBodyDirectoryAndUnsavedSettings()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        var groups = RoleOptionManager.LocalExclusivitySettings.ToList();
        try
        {
            var names = new Dictionary<int, string> { [1] = "A", [2] = "B" };
            storage.SaveOptionData(1, 1, names);
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            storage.SavePresetSnapshot(2, new PresetSnapshot());
            CustomOptionSaver.SaverLoad(storage);
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.AddLocalExclusivitySetting(7, new[] { "Crewmate" });
            var original = storage.LoadPresetRawData(1).data;
            var broken = new SaveOptionFailingStorage(storage)
            {
                Replacement = new PresetSnapshot { HasExclusivitySettingsSection = true, ExclusivitySettings = new() { null! } }
            };
            CustomOptionSaver.RemovePreset(1, broken).Should().NotBeNull();
            broken.DeletedPresetIds.Should().BeEmpty();
            CustomOptionSaver.CurrentPreset.Should().Be(1);
            CustomOptionSaver.presetNames.Should().BeEquivalentTo(names);
            RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle().Which.MaxAssign.Should().Be(7);
            storage.LoadPresetRawData(1).data.Should().Equal(original);
            storage.LoadOptionData().preset.Should().Be(1);
            CustomOptionSaver.presetNames.Should().BeEquivalentTo(names);
        }
        finally
        {
            CustomOptionSaver.CurrentPreset = oldId;
            CustomOptionSaver.presetNames = oldNames;
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.LocalExclusivitySettings.AddRange(groups);
            dir.Delete(true);
        }
    }

    [Fact]
    public void SwitchingAwayFromReadOnlyPresetPreservesEditsOnFailure()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var path = Path.Combine(dir.FullName, "PresetOptions_1.data");
        var previousNames = CustomOptionSaver.presetNames;
        int previousId = CustomOptionSaver.CurrentPreset;
        var originalGroups = RoleOptionManager.LocalExclusivitySettings.ToList();
        try
        {
            RoleOptionManager.ClearLocalExclusivitySettings();
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            storage.SavePresetSnapshot(2, new PresetSnapshot());
            File.SetAttributes(path, FileAttributes.ReadOnly);
            storage.SaveOptionData(1, 2, new Dictionary<int, string> { [1] = "A", [2] = "B" });
            CustomOptionSaver.SaverLoad(storage);
            var originalBytes = File.ReadAllBytes(path);
            CustomOptionSaver.RemovePreset(1, storage).Should().NotBeNull();
            storage.LoadOptionData().preset.Should().Be(2);
            CustomOptionSaver.presetNames.Should().ContainKey(1);
            CustomOptionSaver.TrySwitchPreset(1, storage).Should().BeTrue();
            CustomOptionSaver.RemovePreset(1, storage).Should().NotBeNull();
            storage.LoadOptionData().preset.Should().Be(1);
            CustomOptionSaver.presetNames.Should().ContainKey(1);
            CustomOptionSaver.TryCreatePreset(3, "Copy", new SaveOptionFailingStorage(storage), out var error).Should().BeFalse();
            error.Should().NotBeNullOrEmpty();
            storage.PresetDataExists(3).Should().BeFalse();
            CustomOptionSaver.TrySwitchPreset(2, storage).Should().BeTrue();
            CustomOptionSaver.TrySwitchPreset(1, storage).Should().BeTrue();
            RoleOptionManager.AddLocalExclusivitySetting(1, new[] { "Crewmate" });
            CustomOptionSaver.TrySwitchPreset(2, storage, out _, out bool confirmDiscard).Should().BeFalse();
            confirmDiscard.Should().BeTrue();
            CustomOptionSaver.CurrentPreset.Should().Be(1);
            RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle();
            CustomOptionSaver.SelectPreset(2, storage, out _, discardEdits: true).Should().BeTrue();
            CustomOptionSaver.CurrentPreset.Should().Be(2);
            File.ReadAllBytes(path).Should().Equal(originalBytes);
            CustomOptionSaver.TrySwitchPreset(1, storage).Should().BeTrue();
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.AddLocalExclusivitySetting(1, new[] { "Crewmate" });
            CustomOptionSaver.presetNames.Remove(1);
            string defaultName = CustomOptionSaver.GetPresetName(1);
            CustomOptionSaver.TryCreatePreset(3, "Copy", storage, out error).Should().BeTrue();
            storage.LoadPresetSnapshot(3).snapshot.ExclusivitySettings.Should().ContainSingle();
            File.ReadAllBytes(path).Should().Equal(originalBytes);
            storage.LoadOptionData().preset.Should().Be(3);
            CustomOptionSaver.presetNames[1].Should().Be(defaultName);
            CustomOptionSaver.TrySwitchPreset(1, storage).Should().BeTrue();
        }
        finally
        {
            CustomOptionSaver.CurrentPreset = previousId;
            CustomOptionSaver.presetNames = previousNames;
            RoleOptionManager.ClearLocalExclusivitySettings();
            RoleOptionManager.LocalExclusivitySettings.AddRange(originalGroups);
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            dir.Delete(true);
        }
    }

    [Fact]
    public void OversizedSnapshotPreservesPreviousFile()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            var original = storage.LoadPresetRawData(1).data;
            var snapshot = new PresetSnapshot();
            snapshot.Options.Add(new string('x', PresetImportExportService.MaxPresetEntryBytes), 1);
            Action save = () => storage.SavePresetSnapshot(1, snapshot);
            save.Should().Throw<PresetImportExportException>();
            storage.LoadPresetRawData(1).data.Should().Equal(original);
            dir.GetFiles("*.tmp").Should().BeEmpty();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void ReadOnlyPresetLoadsThroughNormalReader()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "PresetOptions_7.data");
        try
        {
            var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
            storage.SavePresetSnapshot(7, new PresetSnapshot { Options = new() { ["example"] = 1 } });
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            storage.LoadPresetSnapshot(7).snapshot.Options["example"].Should().Be(1);
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("2147483647")]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    public void InvalidBodyIdInFirstImportLeavesStorageEmpty(string id)
    {
        var dir = Directory.CreateTempSubdirectory();
        var previousNames = CustomOptionSaver.presetNames;
        try
        {
            int current = CustomOptionSaver.CurrentPreset;
            CustomOptionSaver.presetNames = new() { [current] = "Original" };
            var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
            var archive = CreateArchiveWithEntries(new Dictionary<string, byte[]>
            {
                [PresetImportExportService.OptionsArchivePath] = storage.BuildOptionDataBytes(1, 0, new Dictionary<int, string>()),
                [$"SuperNewRolesNext/SaveData/PresetOptions_{id}.data"] = CreatePresetRawData(new())
            });
            Action import = () => CustomOptionSaver.ImportPresetsArchive(archive, storage);
            import.Should().Throw<PresetImportExportException>().WithMessage("*Invalid preset ID*");
            dir.GetFiles().Should().BeEmpty();
            CustomOptionSaver.presetNames.Should().ContainSingle().Which.Value.Should().Be("Original");
        }
        finally
        {
            CustomOptionSaver.presetNames = previousNames;
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("0000000002000000000000000141000000000142", "Duplicate preset ID")]
    [InlineData("FFFFFFFF00000000", "Invalid preset ID")]
    [InlineData("0000000001000000FFFFFF7F0141", "Invalid preset ID")]
    [InlineData("00000000010000000000000001FF", "invalid UTF-8")]
    [InlineData("0000000001000000000000008080808010", "length is invalid")]
    public void CorruptDirectoryIsRejectedBeforeImport(string directoryHex, string reason)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
            var names = new Dictionary<int, string> { [0] = "Original" };
            var options = Convert.FromHexString("010101" + directoryHex);
            var archive = CreatePresetArchive(options, new Dictionary<int, byte[]> { [0] = CreatePresetRawData(new()) });
            Action import = () => PresetImportExportService.ImportPresetsArchive(archive, storage, names, 0, 1);
            import.Should().Throw<PresetImportExportException>().WithMessage($"*{reason}*");
            names.Should().ContainSingle().Which.Value.Should().Be("Original");
            dir.GetFiles().Should().BeEmpty();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RawPresetReadAcceptsSizeLimitAndRejectsOneByteMore()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
            var path = Path.Combine(dir.FullName, "PresetOptions_7.data");
            int limit = PresetImportExportService.MaxPresetEntryBytes;
            using (var file = File.Create(path))
            {
                file.SetLength(limit);
                file.WriteByte(1);
                file.WriteByte(0); // Invalid checksum allows checking that the reader reached parsing.
            }
            storage.LoadPresetSnapshot(7).success.Should().BeFalse();
            storage.LoadPresetRawData(7).data.Length.Should().Be(limit);
            using (var file = File.OpenWrite(path))
                file.SetLength(limit + 1);
            Action read = () => storage.LoadPresetRawData(7);
            read.Should().Throw<PresetImportExportException>();
            Action load = () => storage.LoadPresetSnapshot(7);
            load.Should().Throw<PresetImportExportException>();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void WindowsDialogReportsFailureOnceAfterYield()
    {
        System.Collections.IEnumerator FailAfterSelection(Action<PresetFilePickerResult> finish)
        {
            yield return null;
            throw new InvalidOperationException("Could not update export UI");
        }
        var results = new List<PresetFilePickerResult>();
        var dialog = WindowsPresetFilePicker.WatchDialog(FailAfterSelection, results.Add);
        dialog.MoveNext().Should().BeTrue();
        dialog.MoveNext().Should().BeFalse();
        dialog.MoveNext().Should().BeFalse();
        results.Should().ContainSingle();
        results[0].Status.Should().Be(PresetFilePickerStatus.Error);
        results[0].ErrorMessage.Should().Be("Could not update export UI");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PendingPickerBlocksBothOperationsBeforeCreatingArchive(bool importFirst)
    {
        var picker = new FakePresetFilePicker { DeferCompletion = true };
        int archives = 0;
        void Export() => PresetFilePickerWorkflow.Export(picker, "backup", () =>
        {
            archives++;
            return Array.Empty<byte>();
        }, () => { }, _ => { }, ex => throw ex);
        void Import() => PresetFilePickerWorkflow.Import(picker, _ => throw new InvalidOperationException(),
            _ => { }, _ => { }, ex => throw ex);

        if (importFirst) Import(); else Export();
        try
        {
            Export();
            Import();
            archives.Should().Be(importFirst ? 0 : 1);
            (picker.ImportCalls + picker.ExportCalls).Should().Be(1);
        }
        finally
        {
            picker.CompletePending(PresetFilePickerResult.Cancelled());
        }
        Export();
        picker.CompletePending(PresetFilePickerResult.Success());
        archives.Should().Be(importFirst ? 1 : 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportNeverCombinesDifferentSaveDataFolders(bool secondList)
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        var names = new Dictionary<int, string>();
        var options = storage.BuildOptionDataBytes(1, 0, new Dictionary<int, string> { [0] = "A" });
        var entries = new Dictionary<string, byte[]>
        {
            ["A/SaveData/Options.data"] = options,
            ["B/SaveData/PresetOptions_0.data"] = CreatePresetRawData(new() { ["wrong"] = 1 })
        };
        if (secondList)
        {
            entries["B/SaveData/Options.data"] = options;
            entries["A/SaveData/PresetOptions_0.data"] = CreatePresetRawData(new());
        }
        Action import = () => PresetImportExportService.ImportPresetsArchive(CreateArchiveWithEntries(entries), storage, names, 0, 1);
        import.Should().Throw<PresetImportExportException>().WithMessage(secondList ? "*Multiple*" : "*missing*");
        names.Should().BeEmpty();
        storage.GetExistingPresetDataIds().Should().BeEmpty();
    }

    [Fact]
    public void InterruptedBackupWriteKeepsExistingArchive()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "backup.snrpresets");
            File.WriteAllBytes(path, new byte[] { 1, 2 });
            Action export = () => FileOptionStorage.WriteAtomically(path, stream =>
            {
                stream.WriteByte(3);
                throw new IOException("Write interrupted");
            });
            export.Should().Throw<IOException>();
            File.ReadAllBytes(path).Should().Equal(1, 2);
            dir.GetFiles("*.tmp").Should().BeEmpty();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void InvalidCurrentIdKeepsMetadataWriteProtected(int invalidId)
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        storage.SaveOptionData(1, invalidId, new Dictionary<int, string>());
        Action load = () => storage.LoadOptionData();
        load.Should().Throw<InvalidDataException>();
        Action save = () => storage.SaveOptionData(1, 0);
        save.Should().Throw<IOException>();
    }

    [Fact]
    public void FirstImportKeepsOriginalSelectableAndFitsDuplicateNameWithinLimit()
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new() { ["original"] = 1 } });
        var original = new string('a', 128);
        storage.SaveOptionData(1, 0, new Dictionary<int, string>());
        var archive = CreatePresetArchive(storage.BuildOptionDataBytes(1, 0, new Dictionary<int, string> { [0] = original }),
            new Dictionary<int, byte[]> { [0] = CreatePresetRawData(new() { ["new"] = 2 }) });
        var names = new Dictionary<int, string>();
        PresetImportExportService.ImportPresetsArchive(archive, storage, names, 0, 1, original);
        names[0].Should().Be(original);
        names[1].Should().Be(original[..124] + " (2)");
        storage.LoadPresetSnapshot(0).snapshot.Options.Should().ContainKey("original");
    }

    [Fact]
    public void ImportRejectsUnsupportedArchiveVersionBeforeWriting()
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        var names = new Dictionary<int, string>();
        var archive = CreatePresetArchive(storage.BuildOptionDataBytes(2, 0, names),
            new Dictionary<int, byte[]> { [0] = CreatePresetRawData(new()) });
        Action import = () => PresetImportExportService.ImportPresetsArchive(archive, storage, names, 0, 1);
        import.Should().Throw<PresetImportExportException>().WithMessage("*version*");
        storage.GetExistingPresetDataIds().Should().BeEmpty();
    }

    [Fact]
    public void MissingActivePresetDoesNotOverwriteAnotherBeforeRecovery()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var previousNames = CustomOptionSaver.presetNames;
        int previousId = CustomOptionSaver.CurrentPreset;
        try
        {
            storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new() { ["original"] = 1 } });
            storage.SaveOptionData(1, 3, new Dictionary<int, string> { [0] = "Good", [3] = "Missing" });
            CustomOptionSaver.SaverLoad(storage);
            CustomOptionSaver.CurrentPreset.Should().Be(3);
            CustomOptionSaver.Save(storage).Should().BeFalse();
            var backup = CustomOptionSaver.ExportSelectedPresetsArchive(new[] { 0 }, storage);
            ReadArchiveEntries(backup).Should().ContainKey("SuperNewRolesNext/SaveData/PresetOptions_0.data");
            CustomOptionSaver.TrySwitchPreset(3, storage).Should().BeFalse();
            CustomOptionSaver.TrySwitchPreset(0, storage).Should().BeTrue();
            storage.LoadPresetSnapshot(0).snapshot.Options.Should().ContainKey("original");
            storage.PresetDataExists(3).Should().BeFalse();
            storage.LoadOptionData().preset.Should().Be(0);
        }
        finally
        {
            CustomOptionSaver.presetNames = previousNames;
            CustomOptionSaver.CurrentPreset = previousId;
            dir.Delete(true);
        }
    }

    [Fact]
    public void UnsupportedVersionDoesNotPublishNamesOrAllowSaving()
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        var previous = new Dictionary<int, string>(CustomOptionSaver.presetNames);
        storage.SaveOptionData(2, 3, new Dictionary<int, string> { [3] = "Future" });
        storage.LoadOptionData().success.Should().BeFalse();
        CustomOptionSaver.presetNames.Should().BeEquivalentTo(previous);
        Action save = () => storage.SaveOptionData(1, 0);
        save.Should().Throw<IOException>();
    }

    [Fact]
    public void ExportReportsNameOfCorruptPreset()
    {
        var storage = new FileOptionStorage(Directory.CreateTempSubdirectory(), "Options.data", "PresetOptions_");
        storage.SavePresetRawData(2, new byte[] { 1, 2 });
        Action export = () => PresetImportExportService.ExportPresetArchive(storage, new[] { 2 }, _ => "Broken", 2, 1);
        export.Should().Throw<PresetImportExportException>().WithMessage("*Broken*2*");
    }

    [Fact]
    public void RemovePresetDeletesBodyOnlyAfterListCommit()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        int active = CustomOptionSaver.CurrentPreset;
        int removed = active == 1 ? 2 : 1;
        var previousNames = CustomOptionSaver.presetNames;
        try
        {
            CustomOptionSaver.presetNames = new() { [active] = "Active", [removed] = "Removed" };
            storage.SavePresetSnapshot(removed, new PresetSnapshot());
            storage.SaveOptionData(1, active);
            CustomOptionSaver.RemovePreset(removed, new SaveOptionFailingStorage(storage));
            CustomOptionSaver.PresetNames.Should().ContainKey(removed);
            storage.PresetDataExists(removed).Should().BeTrue();
            CustomOptionSaver.RemovePreset(removed, storage);
            CustomOptionSaver.PresetNames.Should().NotContainKey(removed);
            storage.PresetDataExists(removed).Should().BeFalse();
        }
        finally
        {
            CustomOptionSaver.presetNames = previousNames;
            dir.Delete(true);
        }
    }

    [Fact]
    public void FailedPresetWritePreservesPreviousFile()
    {
        var dir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        storage.SavePresetSnapshot(1, new PresetSnapshot { Options = new() { ["previous"] = 1 } });
        var path = Path.Combine(dir.FullName, "PresetOptions_1.data");
        var previous = File.ReadAllBytes(path);

        IEnumerable<CustomOption> BrokenOptions()
        {
            yield return null!;
        }
        Action save = () => storage.SavePresetData(1, BrokenOptions());
        save.Should().Throw<NullReferenceException>();
        File.ReadAllBytes(path).Should().Equal(previous);
        dir.GetFiles("*.tmp").Should().BeEmpty();
    }

    [Fact]
    public void RoleOptionManager_ExclusivitySettings_SeparatesLocalAndHostStorage()
    {
        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();

        RoleOptionManager.AddLocalExclusivitySetting(1, new[] { RoleId.Crewmate.ToString() });
        RoleOptionManager.AddHostExclusivitySetting(2, new[] { RoleId.Impostor.ToString() });

        RoleOptionManager.LocalExclusivitySettings.Should().HaveCount(1);
        RoleOptionManager.LocalExclusivitySettings[0].MaxAssign.Should().Be(1);
        RoleOptionManager.LocalExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Crewmate);

        RoleOptionManager.HostExclusivitySettings.Should().HaveCount(1);
        RoleOptionManager.HostExclusivitySettings[0].MaxAssign.Should().Be(2);
        RoleOptionManager.HostExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Impostor);

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();
    }

    // 目的: SaveOptionData/LoadOptionData とプリセット名の保存/復元を一括で検証
    [Fact]
    public void FileOptionStorage_SaveAndLoad_OptionDataAndPresetNames()
    {
        // 準備: 一時ディレクトリにストレージを作成
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        // プリセット名を事前に設定（保存対象）
        CustomOptionSaver.presetNames.Clear();
        CustomOptionSaver.presetNames[0] = "Default";
        CustomOptionSaver.presetNames[3] = "Tournament";

        // 実行: 保存してから再読込
        storage.SaveOptionData(version: 1, preset: 3);
        var (success, version, preset) = storage.LoadOptionData();
        var (namesOk, names) = storage.LoadPresetNames();

        // 検証: バージョン/現在プリセット/プリセット名が正しく復元されること
        // 目的: オプションデータの読み込みが成功すること
        success.Should().BeTrue();
        // 目的: プリセット名の読み込みが成功すること
        namesOk.Should().BeTrue();
        // 目的: バージョンが保存値と一致すること
        version.Should().Be(1);
        // 目的: 現在プリセットが保存値と一致すること
        preset.Should().Be(3);
        // 目的: プリセット名(0)が復元されること
        names.Should().ContainKey(0).WhoseValue.Should().Be("Default");
        // 目的: プリセット名(3)が復元されること
        names.Should().ContainKey(3).WhoseValue.Should().Be("Tournament");
    }

    [Fact]
    public void FileOptionStorage_BuildOptionDataBytes_RejectsPresetNamesThatCannotBeReloaded()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        Action tooManyPresetNames = () => storage.BuildOptionDataBytes(
            1,
            0,
            Enumerable.Range(0, PresetRawDataLimits.MaxPresetNames + 1).ToDictionary(id => id, id => "Preset" + id));
        Action tooLongPresetName = () => storage.BuildOptionDataBytes(
            1,
            0,
            new Dictionary<int, string> { [0] = new string('A', PresetRawDataLimits.MaxPresetNameLength + 1) });

        tooManyPresetNames.Should().Throw<InvalidDataException>();
        tooLongPresetName.Should().Throw<InvalidDataException>();
    }

    // 目的: オプションファイルが存在しない場合に false を返し、プリセット名がクリアされることを検証
    [Fact]
    public void FileOptionStorage_LoadOptionData_MissingFile_ClearsPresetNames()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        // 準備: 事前にプリセット名を設定しておく（ファイルが無い想定）
        CustomOptionSaver.presetNames.Clear();
        CustomOptionSaver.presetNames[1] = "X";
        File.Exists(Path.Combine(tempDir.FullName, "Options.data")).Should().BeFalse();

        // 実行: 存在しないファイルを読み込む
        var (ok, _, _) = storage.LoadOptionData();
        // 目的: ファイル不在時は読み込みが失敗すること
        ok.Should().BeFalse(); // 失敗であること
        // 目的: 読込失敗時にプリセット名がクリアされること
        CustomOptionSaver.presetNames.Should().BeEmpty(); // 内部のプリセット名もクリアされること
    }

    // 目的: プリセット保存時、既定値の項目は省かれ変更された値のみが保存されることを検証
    [Fact]
    public void FileOptionStorage_SaveAndLoadPresetData_PersistsOnlyNonDefault()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        // 準備: 2つのオプションを用意。Aは既定値のまま、Bは既定値から変更
        var attrA = new CustomOptionBoolAttribute("A", true, translationName: "A");
        var optA = new CustomOption(attrA, typeof(OptionStorageTests).GetField("_dummyBool", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!);

        var attrB = new CustomOptionIntAttribute("B", 0, 10, 2, 0, translationName: "B");
        var optB = new CustomOption(attrB, typeof(OptionStorageTests).GetField("_dummyInt", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!);
        optB.UpdateSelection(3); // 値6(非既定)に変更

        storage.SavePresetData(7, new[] { optA, optB });
        var (ok, dict) = storage.LoadPresetData(7);
        // 目的: プリセットデータ読み込みが成功すること
        ok.Should().BeTrue();

        // 検証: 既定値のAは保存されず、変更したBのみ保存されていること
        // 目的: 既定値のオプションは保存されないこと
        dict.Should().NotContainKey(optA.Id);
        // 目的: 変更されたオプションのみ保存されること
        dict.Should().ContainKey(optB.Id).WhoseValue.Should().Be((byte)optB.Selection);
    }

    [Fact]
    public void FileOptionStorage_LoadPresetData_RestoresOnlyLocalExclusivitySettings()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();
        RoleOptionManager.AddLocalExclusivitySetting(1, new[] { RoleId.Crewmate.ToString() });
        RoleOptionManager.AddHostExclusivitySetting(2, new[] { RoleId.Impostor.ToString() });

        storage.SavePresetData(5, Array.Empty<CustomOption>());

        RoleOptionManager.ClearLocalExclusivitySettings();

        var (ok, _) = storage.LoadPresetData(5);

        ok.Should().BeTrue();
        RoleOptionManager.LocalExclusivitySettings.Should().HaveCount(1);
        RoleOptionManager.LocalExclusivitySettings[0].MaxAssign.Should().Be(1);
        RoleOptionManager.LocalExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Crewmate);
        RoleOptionManager.HostExclusivitySettings.Should().HaveCount(1);
        RoleOptionManager.HostExclusivitySettings[0].MaxAssign.Should().Be(2);
        RoleOptionManager.HostExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Impostor);

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();
    }

    [Fact]
    public void FileOptionStorage_LoadPresetSnapshot_DoesNotApplyRuntimeSettings()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();
        RoleOptionManager.AddLocalExclusivitySetting(9, new[] { RoleId.Crewmate.ToString() });

        storage.SavePresetSnapshot(4, new PresetSnapshot
        {
            Options = new Dictionary<string, byte> { ["option-a"] = 1 },
            HasExclusivitySettingsSection = true,
            ExclusivitySettings = new List<ExclusivitySettingSnapshot>
            {
                new()
                {
                    MaxAssign = 2,
                    Roles = new List<string> { RoleId.Impostor.ToString() }
                }
            }
        });

        var (ok, snapshot) = storage.LoadPresetSnapshot(4);

        ok.Should().BeTrue();
        snapshot.Options.Should().ContainKey("option-a").WhoseValue.Should().Be(1);
        RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle();
        RoleOptionManager.LocalExclusivitySettings[0].MaxAssign.Should().Be(9);
        RoleOptionManager.LocalExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Crewmate);

        var (loadOk, _) = storage.LoadPresetData(4);

        loadOk.Should().BeTrue();
        RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle();
        RoleOptionManager.LocalExclusivitySettings[0].MaxAssign.Should().Be(2);
        RoleOptionManager.LocalExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Impostor);

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.ClearHostExclusivitySettings();
    }

    [Fact]
    public void FileOptionStorage_SavePresetSnapshot_CreatesStorageDirectory()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");

        storage.SavePresetSnapshot(1, new PresetSnapshot { Options = new Dictionary<string, byte> { ["option-a"] = 1 } });

        tempDir.Exists.Should().BeTrue();
        storage.PresetDataExists(1).Should().BeTrue();
    }

    [Fact]
    public void FileOptionStorage_SavePresetSnapshot_PreservesMissingExclusivitySection()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");

        storage.SavePresetSnapshot(1, new PresetSnapshot { Options = new Dictionary<string, byte> { ["option-a"] = 1 } });

        var (ok, snapshot) = storage.LoadPresetSnapshot(1);

        ok.Should().BeTrue();
        snapshot.HasExclusivitySettingsSection.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FileOptionStorage_SavePresetSnapshot_PreservesEmptyOrMissingCategorySection(bool present)
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.SavePresetSnapshot(1, new PresetSnapshot
        {
            HasExclusivitySettingsSection = true,
            HasCategoryAssignFilterSection = present
        });

        var (ok, snapshot) = storage.LoadPresetSnapshot(1);
        ok.Should().BeTrue();
        snapshot.HasCategoryAssignFilterSection.Should().Be(present);
        snapshot.CategoryAssignFilters.Should().BeEmpty();
    }

    [Fact]
    public void FileOptionStorage_LoadPresetData_LegacyPresetWithoutExclusivitySection_PreservesRuntimeExclusivity()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        RoleOptionManager.ClearLocalExclusivitySettings();
        RoleOptionManager.AddLocalExclusivitySetting(7, new[] { RoleId.Crewmate.ToString() });
        storage.SavePresetRawData(2, CreateLegacyPresetRawDataWithoutOptionalSections());

        var (ok, _) = storage.LoadPresetData(2);

        ok.Should().BeTrue();
        RoleOptionManager.LocalExclusivitySettings.Should().ContainSingle();
        RoleOptionManager.LocalExclusivitySettings[0].MaxAssign.Should().Be(7);
        RoleOptionManager.LocalExclusivitySettings[0].Roles.Should().ContainSingle().Which.Should().Be(RoleId.Crewmate);

        RoleOptionManager.ClearLocalExclusivitySettings();
    }

    [Fact]
    public void PresetImportExportService_ExportCurrentPresetArchive_WritesLauncherCompatibleEntries()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [3] = "Tournament" };

        storage.SavePresetSnapshot(3, new PresetSnapshot
        {
            Options = new Dictionary<string, byte> { ["abc"] = 2 },
            RoleOptions = new List<RoleOptionSnapshot>
            {
                new()
                {
                    RoleId = RoleId.Crewmate.ToString(),
                    NumberOfCrews = 1,
                    Percentage = 50
                }
            }
        });

        byte[] archiveBytes = PresetImportExportService.ExportPresetArchive(
            storage,
            new[] { 3 },
            id => names[id],
            currentPreset: 3,
            currentVersion: 1);
        var entries = ReadArchiveEntries(archiveBytes);
        var optionsData = ReadOptionsDataForTest(entries[PresetImportExportService.OptionsArchivePath]);

        entries.Should().ContainKey(PresetImportExportService.OptionsArchivePath);
        entries.Should().ContainKey("SuperNewRolesNext/SaveData/PresetOptions_3.data");
        optionsData.CurrentPreset.Should().Be(3);
        optionsData.Names.Should().ContainSingle().Which.Should().Be(new KeyValuePair<int, string>(3, "Tournament"));
        entries["SuperNewRolesNext/SaveData/PresetOptions_3.data"].Should().Equal(storage.LoadPresetRawData(3).data);
    }

    [Fact]
    public void PresetImportExportService_ExportAllPresetArchive_WritesMultiplePresets()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [0] = "Default", [2] = "Tournament" };

        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new Dictionary<string, byte> { ["a"] = 1 } });
        storage.SavePresetSnapshot(2, new PresetSnapshot { Options = new Dictionary<string, byte> { ["b"] = 3 } });

        byte[] archiveBytes = PresetImportExportService.ExportPresetArchive(
            storage,
            names.Keys,
            id => names[id],
            currentPreset: 2,
            currentVersion: 1);
        var entries = ReadArchiveEntries(archiveBytes);
        var optionsData = ReadOptionsDataForTest(entries[PresetImportExportService.OptionsArchivePath]);

        entries.Keys.Should().Contain(new[]
        {
            "SuperNewRolesNext/SaveData/PresetOptions_0.data",
            "SuperNewRolesNext/SaveData/PresetOptions_2.data"
        });
        optionsData.CurrentPreset.Should().Be(2);
        optionsData.Names.Should().BeEquivalentTo(names);
    }

    [Fact]
    public void PresetImportExportService_ExportPresetArchive_ReportsMissingSelection()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [0] = "Default", [5] = "Missing" };

        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new Dictionary<string, byte> { ["a"] = 1 } });

        Action export = () => PresetImportExportService.ExportPresetArchive(
            storage,
            new[] { 0, 5 },
            id => names[id],
            currentPreset: 5,
            currentVersion: 1);
        export.Should().Throw<PresetImportExportException>().WithMessage("*Missing*5*");
    }

    [Fact]
    public void PresetImportExportService_ImportPresetArchive_AddsNewIdsWithoutOverwritingExistingFiles()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [0] = "Existing", [9] = "High" };

        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new Dictionary<string, byte> { ["existing"] = 1 } });
        storage.SavePresetSnapshot(9, new PresetSnapshot { Options = new Dictionary<string, byte> { ["high"] = 1 } });
        storage.SaveOptionData(1, 0, names);
        byte[] existingRaw = storage.LoadPresetRawData(0).data;
        byte[] importedRaw = CreatePresetRawData(new Dictionary<string, byte> { ["imported"] = 2 });
        byte[] archiveBytes = CreatePresetArchive(
            storage.BuildOptionDataBytes(1, 2, new Dictionary<int, string> { [2] = "Imported" }),
            new Dictionary<int, byte[]> { [2] = importedRaw });

        var result = PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        result.ImportedPresetIds.Should().ContainSingle().Which.Should().Be(10);
        names.Should().ContainKey(0).WhoseValue.Should().Be("Existing");
        names.Should().ContainKey(9).WhoseValue.Should().Be("High");
        names.Should().ContainKey(10).WhoseValue.Should().Be("Imported");
        storage.LoadPresetRawData(0).data.Should().Equal(existingRaw);
        storage.LoadPresetSnapshot(10).snapshot.Options.Should().ContainKey("imported").WhoseValue.Should().Be(2);
    }

    [Fact]
    public void PresetImportExportService_ImportSaveOptionFailure_RollsBackPresetRawDataAndNames()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var innerStorage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        innerStorage.EnsureStorageExists();
        innerStorage.SavePresetSnapshot(0, new PresetSnapshot { Options = new Dictionary<string, byte> { ["existing"] = 1 } });
        var storage = new SaveOptionFailingStorage(innerStorage);
        var names = new Dictionary<int, string> { [0] = "Existing" };
        byte[] archiveBytes = CreatePresetArchive(
            innerStorage.BuildOptionDataBytes(1, 4, new Dictionary<int, string> { [4] = "Imported" }),
            new Dictionary<int, byte[]> { [4] = CreatePresetRawData(new Dictionary<string, byte> { ["imported"] = 2 }) });

        Action import = () => PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        import.Should().Throw<PresetImportExportException>();
        names.Should().ContainSingle().Which.Should().Be(new KeyValuePair<int, string>(0, "Existing"));
        storage.PresetDataExists(1).Should().BeFalse();
        storage.DeletedPresetIds.Should().Contain(1);
    }

    [Fact]
    public void PresetImportExportService_ImportPresetArchive_AvoidsDuplicateNames()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [0] = "Imported" };
        storage.SaveOptionData(1, 0, names);
        storage.SavePresetSnapshot(0, new PresetSnapshot { Options = new Dictionary<string, byte> { ["existing"] = 1 } });
        byte[] archiveBytes = CreatePresetArchive(
            storage.BuildOptionDataBytes(1, 4, new Dictionary<int, string> { [4] = "Imported" }),
            new Dictionary<int, byte[]> { [4] = CreatePresetRawData(new Dictionary<string, byte> { ["new"] = 2 }) });

        var result = PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        int importedId = result.ImportedPresetIds.Single();
        importedId.Should().Be(1);
        names.Should().ContainKey(importedId).WhoseValue.Should().Be("Imported (2)");
    }

    [Fact]
    public void PresetImportExportService_ImportPresetArchive_DoesNotUseInvalidMaxPresetId()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string> { [CustomOptionSaver.MaxPresetCount - 1] = "Last" };
        storage.SaveOptionData(1, 0, names);
        storage.SavePresetSnapshot(CustomOptionSaver.MaxPresetCount - 1, new PresetSnapshot { Options = new Dictionary<string, byte> { ["last"] = 1 } });
        byte[] archiveBytes = CreatePresetArchive(
            storage.BuildOptionDataBytes(1, 3, new Dictionary<int, string> { [3] = "Imported" }),
            new Dictionary<int, byte[]> { [3] = CreatePresetRawData(new Dictionary<string, byte> { ["new"] = 2 }) });

        var result = PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        int importedId = result.ImportedPresetIds.Single();
        importedId.Should().Be(1);
        importedId.Should().BeLessThan(CustomOptionSaver.MaxPresetCount);
        names.Should().NotContainKey(CustomOptionSaver.MaxPresetCount);
        names.Should().ContainKey(importedId).WhoseValue.Should().Be("Imported");
    }

    [Fact]
    public void PresetImportExportService_ImportPresetArchive_ImportsPresetDataWithoutNameEntry()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string>();
        byte[] archiveBytes = CreatePresetArchive(
            storage.BuildOptionDataBytes(1, 0, new Dictionary<int, string>()),
            new Dictionary<int, byte[]>
            {
                [0] = CreatePresetRawData(new Dictionary<string, byte> { ["unnamed"] = 4 })
            });

        var result = PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        int importedId = result.ImportedPresetIds.Single();
        importedId.Should().Be(1);
        storage.SavePresetSnapshot(0, new PresetSnapshot());
        names.Should().ContainKey(importedId).WhoseValue.Should().Be("Preset 1");
        storage.LoadPresetSnapshot(importedId).snapshot.Options.Should().ContainKey("unnamed").WhoseValue.Should().Be(4);
    }

    [Fact]
    public void PresetImportExportService_ImportPresetArchive_KeepsModifierAssignFilterPayloadWhenRuntimeFlagDiffers()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string>();
        byte[] archiveBytes = CreatePresetArchive(
            storage.BuildOptionDataBytes(1, 6, new Dictionary<int, string> { [6] = "Modifier" }),
            new Dictionary<int, byte[]> { [6] = CreatePresetRawDataWithUnknownModifierAssignFilter() });

        var result = PresetImportExportService.ImportPresetsArchive(archiveBytes, storage, names, currentPreset: 0, currentVersion: 1);

        int importedId = result.ImportedPresetIds.Single();
        var snapshot = storage.LoadPresetSnapshot(importedId).snapshot;
        snapshot.ModifierRoleOptions.Should().ContainSingle();
        snapshot.ModifierRoleOptions[0].ModifierRoleId.Should().Be("UnknownModifier");
        snapshot.ModifierRoleOptions[0].AssignFilterRoles.Should().ContainSingle().Which.Should().Be(RoleId.Crewmate.ToString());
    }

    [Fact]
    public void PresetFilePickerWorkflow_Import_HandlesSuccessCancelAndError()
    {
        byte[] importBytes = { 1, 2, 3 };
        var successPicker = new FakePresetFilePicker { ImportResult = PresetFilePickerResult.Success(importBytes) };
        byte[] importedContent = Array.Empty<byte>();
        PresetImportResult? importResult = null;
        string warning = string.Empty;
        Exception? failure = null;

        PresetFilePickerWorkflow.Import(
            successPicker,
            content =>
            {
                importedContent = content;
                return new PresetImportResult(new List<int> { 3 });
            },
            result => importResult = result,
            message => warning = message,
            ex => failure = ex);

        successPicker.ImportCalls.Should().Be(1);
        importedContent.Should().Equal(importBytes);
        importResult!.ImportedPresetIds.Should().ContainSingle().Which.Should().Be(3);
        warning.Should().BeEmpty();
        failure.Should().BeNull();

        var cancelPicker = new FakePresetFilePicker { ImportResult = PresetFilePickerResult.Cancelled() };
        bool cancelImported = false;
        PresetFilePickerWorkflow.Import(
            cancelPicker,
            _ =>
            {
                cancelImported = true;
                return new PresetImportResult(new List<int>());
            },
            _ => cancelImported = true,
            message => warning = message,
            ex => failure = ex);

        cancelPicker.ImportCalls.Should().Be(1);
        cancelImported.Should().BeFalse();

        var errorPicker = new FakePresetFilePicker { ImportResult = PresetFilePickerResult.Error("open failed") };
        warning = string.Empty;
        PresetFilePickerWorkflow.Import(
            errorPicker,
            _ => new PresetImportResult(new List<int> { 1 }),
            _ => { },
            message => warning = message,
            ex => failure = ex);

        errorPicker.ImportCalls.Should().Be(1);
        warning.Should().Be("open failed");
    }

    [Fact]
    public void PresetFilePickerWorkflow_Export_HandlesSuccessCancelAndError()
    {
        var successPicker = new FakePresetFilePicker { ExportResult = PresetFilePickerResult.Success() };
        byte[] exportBytes = { 4, 5, 6 };
        bool exported = false;
        string warning = string.Empty;
        Exception? failure = null;

        PresetFilePickerWorkflow.Export(
            successPicker,
            "Preset.snrpresets",
            () => exportBytes,
            () => exported = true,
            message => warning = message,
            ex => failure = ex);

        successPicker.ExportCalls.Should().Be(1);
        successPicker.ExportDefaultFileName.Should().Be("Preset.snrpresets");
        successPicker.ExportContents.Should().Equal(exportBytes);
        exported.Should().BeTrue();
        warning.Should().BeEmpty();
        failure.Should().BeNull();

        var cancelPicker = new FakePresetFilePicker { ExportResult = PresetFilePickerResult.Cancelled() };
        exported = false;
        PresetFilePickerWorkflow.Export(
            cancelPicker,
            "Preset.snrpresets",
            () => exportBytes,
            () => exported = true,
            message => warning = message,
            ex => failure = ex);

        cancelPicker.ExportCalls.Should().Be(1);
        exported.Should().BeFalse();

        var errorPicker = new FakePresetFilePicker { ExportResult = PresetFilePickerResult.Error("save failed") };
        warning = string.Empty;
        PresetFilePickerWorkflow.Export(
            errorPicker,
            "Preset.snrpresets",
            () => exportBytes,
            () => exported = true,
            message => warning = message,
            ex => failure = ex);

        errorPicker.ExportCalls.Should().Be(1);
        warning.Should().Be("save failed");
    }

    [Fact]
    public void AndroidSafSuspensionGuard_BeginEnd_RestoresOriginalValues()
    {
        int suspendedSeconds = 30;
        bool runInBackground = false;
        var guard = new AndroidSafSuspensionGuard(
            () => suspendedSeconds,
            value => suspendedSeconds = value,
            () => runInBackground,
            value => runInBackground = value);

        var scope = guard.Begin();

        guard.ActiveCount.Should().Be(1);
        suspendedSeconds.Should().Be(AndroidSafSuspensionGuard.MinimumSuspendedSeconds);
        runInBackground.Should().BeTrue();

        scope.Dispose();

        guard.ActiveCount.Should().Be(0);
        suspendedSeconds.Should().Be(30);
        runInBackground.Should().BeFalse();
    }

    [Fact]
    public void AndroidSafSuspensionGuard_NestedScopes_RestoreOnlyAfterLastDispose()
    {
        int suspendedSeconds = 45;
        bool runInBackground = false;
        var guard = new AndroidSafSuspensionGuard(
            () => suspendedSeconds,
            value => suspendedSeconds = value,
            () => runInBackground,
            value => runInBackground = value);

        var first = guard.Begin();
        var second = guard.Begin();

        guard.ActiveCount.Should().Be(2);
        suspendedSeconds.Should().Be(AndroidSafSuspensionGuard.MinimumSuspendedSeconds);
        runInBackground.Should().BeTrue();

        first.Dispose();

        guard.ActiveCount.Should().Be(1);
        suspendedSeconds.Should().Be(AndroidSafSuspensionGuard.MinimumSuspendedSeconds);
        runInBackground.Should().BeTrue();

        second.Dispose();

        guard.ActiveCount.Should().Be(0);
        suspendedSeconds.Should().Be(45);
        runInBackground.Should().BeFalse();
    }

    [Fact]
    public void AndroidSafSuspensionGuard_DisposeIsIdempotent()
    {
        int suspendedSeconds = 60;
        bool runInBackground = false;
        var guard = new AndroidSafSuspensionGuard(
            () => suspendedSeconds,
            value => suspendedSeconds = value,
            () => runInBackground,
            value => runInBackground = value);
        var scope = guard.Begin();

        scope.Dispose();
        scope.Dispose();

        guard.ActiveCount.Should().Be(0);
        suspendedSeconds.Should().Be(60);
        runInBackground.Should().BeFalse();
    }

    [Fact]
    public void PresetImportExportService_ReadArchiveFileBytes_ShouldRejectOversizedFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N") + ".snrpresets");
        try
        {
            using (var fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                fileStream.SetLength((long)PresetImportExportService.MaxArchiveFileBytes + 1);

            Action read = () => PresetImportExportService.ReadArchiveFileBytes(path);

            read.Should().Throw<PresetImportExportException>();
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void PresetImportExportService_InvalidArchive_ShouldFail()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        var names = new Dictionary<int, string>();

        Action corruptZip = () => PresetImportExportService.ImportPresetsArchive(new byte[] { 1, 2, 3 }, storage, names, currentPreset: 0, currentVersion: 1);
        Action missingOptions = () => PresetImportExportService.ImportPresetsArchive(
            CreateArchiveWithEntries(new Dictionary<string, byte[]>
            {
                ["SuperNewRolesNext/SaveData/PresetOptions_1.data"] = CreatePresetRawData(new Dictionary<string, byte> { ["x"] = 1 })
            }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action missingPresetData = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 7, new Dictionary<int, string> { [7] = "Missing" }),
                new Dictionary<int, byte[]>()),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action corruptPresetData = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 8, new Dictionary<int, string> { [8] = "Corrupt" }),
                new Dictionary<int, byte[]> { [8] = new byte[] { 1, 2, 3, 4, 5, 6 } }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action oversizedOptionsData = () => PresetImportExportService.ImportPresetsArchive(
            CreateArchiveWithEntries(new Dictionary<string, byte[]>
            {
                [PresetImportExportService.OptionsArchivePath] = new byte[(1024 * 1024) + 1]
            }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action oversizedPresetData = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 9, new Dictionary<int, string> { [9] = "Oversized" }),
                new Dictionary<int, byte[]> { [9] = new byte[(4 * 1024 * 1024) + 1] }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action tooManyPresetNames = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                BuildUncheckedOptionDataBytes(
                    1,
                    12,
                    Enumerable.Range(0, PresetRawDataLimits.MaxPresetNames + 1).ToDictionary(id => id, id => "Preset" + id)),
                new Dictionary<int, byte[]>()),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action tooLongPresetName = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                BuildUncheckedOptionDataBytes(
                    1,
                    13,
                    new Dictionary<int, string> { [13] = new string('A', PresetRawDataLimits.MaxPresetNameLength + 1) }),
                new Dictionary<int, byte[]>()),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action tooManyModifiers = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 10, new Dictionary<int, string> { [10] = "TooManyModifiers" }),
                new Dictionary<int, byte[]> { [10] = CreatePresetRawDataWithTooManyModifiers() }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action tooManyRoleOptions = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 11, new Dictionary<int, string> { [11] = "TooManyRoleOptions" }),
                new Dictionary<int, byte[]> { [11] = CreatePresetRawDataWithTooManyRoleOptions() }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);
        Action tooLongOptionId = () => PresetImportExportService.ImportPresetsArchive(
            CreatePresetArchive(
                storage.BuildOptionDataBytes(1, 14, new Dictionary<int, string> { [14] = "TooLongOptionId" }),
                new Dictionary<int, byte[]> { [14] = CreatePresetRawDataWithTooLongOptionId() }),
            storage,
            names,
            currentPreset: 0,
            currentVersion: 1);

        corruptZip.Should().Throw<PresetImportExportException>();
        missingOptions.Should().Throw<PresetImportExportException>();
        missingPresetData.Should().Throw<PresetImportExportException>();
        corruptPresetData.Should().Throw<PresetImportExportException>();
        oversizedOptionsData.Should().Throw<PresetImportExportException>();
        oversizedPresetData.Should().Throw<PresetImportExportException>();
        tooManyPresetNames.Should().Throw<PresetImportExportException>();
        tooLongPresetName.Should().Throw<PresetImportExportException>();
        tooManyModifiers.Should().Throw<PresetImportExportException>();
        tooManyRoleOptions.Should().Throw<PresetImportExportException>();
        tooLongOptionId.Should().Throw<PresetImportExportException>();
    }

    // 目的: チェックサム不一致時に読み込みが失敗し、プリセット名がクリアされることを検証
    [Theory]
    [InlineData(1, 5, 6)]
    [InlineData(2, 2, 4)]
    [InlineData(1, 2, 4)]
    public void RecoverDirectoryBacksUpMetadataAndRestoresSavingAndSwitching(int version, int a, int b)
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        string path = Path.Combine(dir.FullName, "Options.data");
        byte[] damaged = { (byte)version, (byte)a, (byte)b };
        var oldNames = CustomOptionSaver.presetNames;
        int oldId = CustomOptionSaver.CurrentPreset;
        try
        {
            storage.SavePresetSnapshot(1, new PresetSnapshot());
            storage.SavePresetSnapshot(4, new PresetSnapshot());
            storage.SavePresetRawData(2, new byte[] { 5, 6 });
            var original = storage.LoadPresetRawData(1).data;
            File.WriteAllBytes(path, damaged);
            CustomOptionSaver.SaverLoad(storage);
            CustomOptionSaver.Save(storage).Should().BeFalse();
            CustomOptionSaver.TryRecoverDirectory(2, storage, out _).Should().BeFalse();
            File.ReadAllBytes(path).Should().Equal(damaged);
            storage.NeedsDirectoryRecovery.Should().BeTrue();
            // A different instance repaired the directory before confirmation.
            var repaired = storage.BuildOptionDataBytes(1, 4, new Dictionary<int, string> { [4] = "Other" });
            File.WriteAllBytes(path, repaired);
            CustomOptionSaver.TryRecoverDirectory(1, storage, out _).Should().BeFalse();
            File.ReadAllBytes(path).Should().Equal(repaired);
            dir.GetFiles("Options.data.*.bak").Should().BeEmpty();
            File.WriteAllBytes(path, damaged);
            CustomOptionSaver.TryRecoverDirectory(1, storage, out var error).Should().BeTrue(error);
            File.ReadAllBytes(dir.GetFiles("Options.data.*.bak").Single().FullName).Should().Equal(damaged);
            storage.LoadPresetRawData(1).data.Should().Equal(original);
            CustomOptionSaver.PresetNames.Keys.Should().BeEquivalentTo(new[] { 1, 4 });
            CustomOptionSaver.Save(storage).Should().BeTrue();
            CustomOptionSaver.TrySwitchPreset(4, storage).Should().BeTrue();
            storage.LoadOptionData().preset.Should().Be(4);
        }
        finally
        {
            CustomOptionSaver.presetNames = oldNames;
            CustomOptionSaver.CurrentPreset = oldId;
            dir.Delete(true);
        }
    }

    [Fact]
    public void FileOptionStorage_InvalidChecksum_ShouldFail()
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();

        var optionPath = Path.Combine(tempDir.FullName, "Options.data");
        using (var fs = new FileStream(optionPath, FileMode.Create))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((byte)1); // バージョン
            bw.Write((byte)5); // チェックサム(乱数)
            bw.Write((byte)6); // チェックサム不一致(random^2 と異なる) => 失敗になる
        }

        var previousNames = new Dictionary<int, string>(CustomOptionSaver.presetNames);
        var (ok, _, _) = storage.LoadOptionData();
        ok.Should().BeFalse(); // チェックサム不一致で失敗
        CustomOptionSaver.presetNames.Should().BeEquivalentTo(previousNames);
        Action save = () => storage.SaveOptionData(1, 0);
        save.Should().Throw<IOException>();
    }

    [Fact]
    public void TruncatedPresetListPreservesNamesAndBlocksWritesUntilReload()
    {
        var dir = Directory.CreateTempSubdirectory();
        var storage = new FileOptionStorage(dir, "Options.data", "PresetOptions_");
        var names = new Dictionary<int, string> { [0] = "First", [1] = "Second" };
        var complete = storage.BuildOptionDataBytes(1, 0, names);
        var path = Path.Combine(dir.FullName, "Options.data");
        var truncated = complete[..^1];
        File.WriteAllBytes(path, truncated);
        var previousNames = new Dictionary<int, string>(CustomOptionSaver.presetNames);
        Action load = () => storage.LoadOptionData();
        load.Should().Throw<IOException>();
        CustomOptionSaver.presetNames.Should().BeEquivalentTo(previousNames);
        Action save = () => storage.SaveOptionData(1, 0);
        save.Should().Throw<IOException>();
        File.ReadAllBytes(path).Should().Equal(truncated);
        File.WriteAllBytes(path, complete);
        storage.LoadOptionData().success.Should().BeTrue();
        save.Should().NotThrow();
    }

    private static byte[] CreatePresetRawData(Dictionary<string, byte> options)
    {
        var tempDir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "snr-tests-" + Guid.NewGuid().ToString("N")));
        var storage = new FileOptionStorage(tempDir, "Options.data", "PresetOptions_");
        storage.EnsureStorageExists();
        storage.SavePresetSnapshot(1, new PresetSnapshot { Options = options });
        var (ok, data) = storage.LoadPresetRawData(1);
        ok.Should().BeTrue();
        return data;
    }

    private static byte[] CreatePresetRawDataWithUnknownModifierAssignFilter()
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(1);
            writer.Write("UnknownModifier");
            writer.Write((byte)1);
            writer.Write(100);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(1);
            writer.Write(RoleId.Crewmate.ToString());
            writer.Write(0);
            writer.Write(0);
        }

        return memoryStream.ToArray();
    }

    private static byte[] CreatePresetRawDataWithTooManyModifiers()
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(257);
        }

        return memoryStream.ToArray();
    }

    private static byte[] CreatePresetRawDataWithTooManyRoleOptions()
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(0);
            writer.Write(257);
        }

        return memoryStream.ToArray();
    }

    private static byte[] CreatePresetRawDataWithTooLongOptionId()
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(1);
            writer.Write(new string('A', PresetRawDataLimits.MaxOptionIdLength + 1));
            writer.Write((byte)1);
        }

        return memoryStream.ToArray();
    }

    private static byte[] CreateLegacyPresetRawDataWithoutOptionalSections()
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write((byte)2);
            writer.Write((byte)4);
            writer.Write(0);
        }

        return memoryStream.ToArray();
    }

    private static byte[] CreatePresetArchive(byte[] optionsData, IReadOnlyDictionary<int, byte[]> presetDataById)
    {
        var entries = new Dictionary<string, byte[]>
        {
            [PresetImportExportService.OptionsArchivePath] = optionsData
        };
        foreach (var pair in presetDataById)
            entries[$"SuperNewRolesNext/SaveData/PresetOptions_{pair.Key}.data"] = pair.Value;
        return CreateArchiveWithEntries(entries);
    }

    private static byte[] CreateArchiveWithEntries(IReadOnlyDictionary<string, byte[]> entries)
    {
        using var memoryStream = new MemoryStream();
        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var pair in entries)
            {
                var entry = archive.CreateEntry(pair.Key);
                using var stream = entry.Open();
                byte[] bytes = pair.Value;
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        return memoryStream.ToArray();
    }

    private static Dictionary<string, byte[]> ReadArchiveEntries(byte[] archiveBytes)
    {
        using var memoryStream = new MemoryStream(archiveBytes, writable: false);
        using var archive = new ZipArchive(memoryStream, ZipArchiveMode.Read);
        return archive.Entries
            .Where(entry => !string.IsNullOrEmpty(entry.Name))
            .ToDictionary(entry => entry.FullName, ReadEntryBytes);
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }

    private static OptionsDataForTest ReadOptionsDataForTest(byte[] optionsData)
    {
        using var memoryStream = new MemoryStream(optionsData, writable: false);
        using var reader = new BinaryReader(memoryStream);
        _ = reader.ReadByte();
        int checksumSeed = reader.ReadByte();
        int checksum = reader.ReadByte();
        (checksumSeed * checksumSeed).Should().Be(checksum);
        int currentPreset = reader.ReadInt32();
        int nameCount = reader.ReadInt32();
        var names = new Dictionary<int, string>();
        for (int i = 0; i < nameCount; i++)
            names[reader.ReadInt32()] = reader.ReadString();
        return new OptionsDataForTest(currentPreset, names);
    }

    private static byte[] BuildUncheckedOptionDataBytes(byte version, int preset, IReadOnlyDictionary<int, string> presetNames)
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new BinaryWriter(memoryStream))
        {
            writer.Write(version);
            writer.Write((byte)5);
            writer.Write((byte)25);
            writer.Write(preset);
            writer.Write(presetNames.Count);
            foreach (var pair in presetNames)
            {
                writer.Write(pair.Key);
                writer.Write(pair.Value ?? string.Empty);
            }
        }

        return memoryStream.ToArray();
    }

    private sealed class OptionsDataForTest
    {
        public int CurrentPreset { get; }
        public Dictionary<int, string> Names { get; }

        public OptionsDataForTest(int currentPreset, Dictionary<int, string> names)
        {
            CurrentPreset = currentPreset;
            Names = names;
        }
    }

    private sealed class FakePresetFilePicker : IPresetFilePicker
    {
        public bool DeferCompletion { get; init; }
        public Action<PresetFilePickerResult> CompletePending { get; private set; } = null!;
        public PresetFilePickerResult ExportResult { get; init; } = PresetFilePickerResult.Success();
        public PresetFilePickerResult ImportResult { get; init; } = PresetFilePickerResult.Success();
        public int ExportCalls { get; private set; }
        public int ImportCalls { get; private set; }
        public string ExportDefaultFileName { get; private set; } = string.Empty;
        public byte[] ExportContents { get; private set; } = Array.Empty<byte>();

        public void Export(string defaultFileName, byte[] contents, Action<PresetFilePickerResult> onComplete, Action onBeforeWrite = null)
        {
            ExportCalls++;
            ExportDefaultFileName = defaultFileName;
            ExportContents = contents ?? Array.Empty<byte>();
            onBeforeWrite?.Invoke();
            if (DeferCompletion) CompletePending = onComplete;
            else onComplete(ExportResult);
        }

        public void Import(Action<PresetFilePickerResult> onComplete)
        {
            ImportCalls++;
            if (DeferCompletion) CompletePending = onComplete;
            else onComplete(ImportResult);
        }
    }

    private sealed class SaveOptionFailingStorage : IOptionStorage
    {
        private readonly FileOptionStorage _inner;
        public PresetSnapshot? Replacement { get; init; }
        public bool FailCurrentSave { get; init; }
        public List<int> DeletedPresetIds { get; } = new();

        public SaveOptionFailingStorage(FileOptionStorage inner)
        {
            _inner = inner;
        }

        public void EnsureStorageExists() => _inner.EnsureStorageExists();
        public (bool success, byte version, int preset) LoadOptionData() => _inner.LoadOptionData();
        public (bool success, Dictionary<string, byte> options) LoadPresetData(int preset) => _inner.LoadPresetData(preset);
        public (bool success, PresetSnapshot snapshot) LoadPresetSnapshot(int preset)
            => Replacement == null ? _inner.LoadPresetSnapshot(preset) : (true, Replacement);
        public (bool success, byte[] data) LoadPresetRawData(int preset) => _inner.LoadPresetRawData(preset);
        public (bool success, Dictionary<int, string> names) LoadPresetNames() => _inner.LoadPresetNames();
        public byte[] BuildOptionDataBytes(byte version, int preset, IReadOnlyDictionary<int, string> presetNames)
            => _inner.BuildOptionDataBytes(version, preset, presetNames);
        public void SaveOptionData(byte version, int preset)
        {
            if (FailCurrentSave) throw new IOException("Options.data save failed.");
            _inner.SaveOptionData(version, preset);
        }
        public void SaveOptionData(byte version, int preset, IReadOnlyDictionary<int, string> presetNames)
            => throw new IOException("Options.data save failed.");
        public void SavePresetData(int preset, IEnumerable<CustomOption> options) => _inner.SavePresetData(preset, options);
        public void SavePresetSnapshot(int preset, PresetSnapshot snapshot) => _inner.SavePresetSnapshot(preset, snapshot);
        public void SavePresetRawData(int preset, byte[] data) => _inner.SavePresetRawData(preset, data);

        public void DeletePresetRawData(int preset)
        {
            DeletedPresetIds.Add(preset);
            _inner.DeletePresetRawData(preset);
        }

        public bool IsPresetReadOnly(int preset) => _inner.IsPresetReadOnly(preset);
        public bool PresetDataExists(int preset) => _inner.PresetDataExists(preset);
        public IReadOnlyCollection<int> GetExistingPresetDataIds() => _inner.GetExistingPresetDataIds();
    }

    private static bool _dummyBool;
    private static int _dummyInt;
}
