using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SuperNewRoles.Roles;

namespace SuperNewRoles.Modules;

internal sealed class PresetConflictException : IOException
{
    internal Dictionary<int, string> LatestNames { get; }

    internal PresetConflictException(string message, Dictionary<int, string> latestNames = null) : base(message)
    {
        LatestNames = latestNames;
    }
}

public sealed class PresetSnapshot
{
    internal byte[] SourceFile { get; set; }
    public int? SourcePresetId { get; set; }
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, byte> Options { get; set; } = new();
    public List<RoleOptionSnapshot> RoleOptions { get; set; } = new();
    public bool HasExclusivitySettingsSection { get; set; }
    public List<ExclusivitySettingSnapshot> ExclusivitySettings { get; set; } = new();
    public List<ModifierRoleOptionSnapshot> ModifierRoleOptions { get; set; } = new();
    public List<GhostRoleOptionSnapshot> GhostRoleOptions { get; set; } = new();
    public List<CategoryAssignFilterSnapshot> CategoryAssignFilters { get; set; } = new();
    public bool HasCategoryAssignFilterSection { get; set; }
}

public sealed class RoleOptionSnapshot
{
    public string RoleId { get; set; } = string.Empty;
    public byte NumberOfCrews { get; set; }
    public int Percentage { get; set; }
}

public sealed class ExclusivitySettingSnapshot
{
    public int MaxAssign { get; set; }
    public List<string> Roles { get; set; } = new();
}

public sealed class ModifierRoleOptionSnapshot
{
    public string ModifierRoleId { get; set; } = string.Empty;
    public byte NumberOfCrews { get; set; }
    public int Percentage { get; set; }
    public int MaxImpostors { get; set; }
    public int ImpostorChance { get; set; }
    public int MaxNeutrals { get; set; }
    public int NeutralChance { get; set; }
    public int MaxCrewmates { get; set; }
    public int CrewmateChance { get; set; }
    public List<string> AssignFilterRoles { get; set; } = new();
}

public sealed class GhostRoleOptionSnapshot
{
    public string GhostRoleId { get; set; } = string.Empty;
    public byte NumberOfCrews { get; set; }
    public int Percentage { get; set; }
}

public sealed class CategoryAssignFilterSnapshot
{
    public string CategoryName { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new();
}

public sealed class PresetImportResult
{
    public IReadOnlyList<int> ImportedPresetIds { get; }
    public int ImportedCount => ImportedPresetIds.Count;

    public PresetImportResult(IReadOnlyList<int> importedPresetIds)
    {
        ImportedPresetIds = importedPresetIds;
    }
}

public sealed class PresetImportExportException : Exception
{
    public PresetImportExportException(string message) : base(message)
    {
    }

    public PresetImportExportException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public static class PresetImportExportService
{
    public const string ArchiveExtension = "snrpresets";
    public const string OptionsArchivePath = "SuperNewRolesNext/SaveData/Options.data";
    public const string PresetArchivePathPrefix = "SuperNewRolesNext/SaveData/PresetOptions_";
    public const string PresetArchivePathSuffix = ".data";
    public const int MaxArchiveFileBytes = 32 * 1024 * 1024;
    private const int MaxOptionsEntryBytes = 1024 * 1024;
    internal const int MaxPresetEntryBytes = 4 * 1024 * 1024;

    public static byte[] ReadArchiveFileBytes(string path)
    {
        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("Preset archive file was not found.", path);
        if (fileInfo.Length > MaxArchiveFileBytes)
            throw new PresetImportExportException("Preset archive file is too large.");

        return File.ReadAllBytes(path);
    }

    public static byte[] ExportPresetArchive(
        IOptionStorage storage,
        IEnumerable<int> presetIds,
        Func<int, string> getPresetName,
        int currentPreset,
        byte currentVersion)
    {
        storage.EnsureStorageExists();
        var presetDataById = new SortedDictionary<int, byte[]>();
        long expandedBytes = 0;
        foreach (int presetId in presetIds.Distinct().OrderBy(id => id))
        {
            try
            {
                var (success, data) = storage.LoadPresetRawData(presetId);
                if (!success)
                    throw new FileNotFoundException();
                expandedBytes += data.Length;
                if (data.Length > MaxPresetEntryBytes || expandedBytes > MaxArchiveFileBytes)
                    throw new PresetImportExportException("Preset archive is too large.");
                ValidatePresetRawData(presetId, data);
                presetDataById[presetId] = data;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetImportExportException)
            {
                throw new PresetImportExportException($"Could not read preset '{getPresetName(presetId)}' (ID {presetId}).", ex);
            }
        }

        if (presetDataById.Count == 0)
            throw new PresetImportExportException("No preset data could be exported.");

        var archiveNames = presetDataById.Keys.ToDictionary(
            presetId => presetId,
            presetId => GetExportPresetName(getPresetName(presetId), presetId));
        int archiveCurrentPreset = presetDataById.ContainsKey(currentPreset)
            ? currentPreset
            : presetDataById.Keys.First();
        byte[] optionsData = storage.BuildOptionDataBytes(currentVersion, archiveCurrentPreset, archiveNames);
        if (expandedBytes + optionsData.Length > MaxArchiveFileBytes)
            throw new PresetImportExportException("Preset archive is too large.");

        using var memoryStream = new MemoryStream();
        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteArchiveEntry(archive, OptionsArchivePath, optionsData);
            foreach (var pair in presetDataById)
                WriteArchiveEntry(archive, BuildPresetArchivePath(pair.Key), pair.Value);
        }

        if (memoryStream.Length > MaxArchiveFileBytes)
            throw new PresetImportExportException("Preset archive is too large.");
        return memoryStream.ToArray();
    }

    public static PresetImportResult ImportPresetsArchive(
        byte[] archiveBytes,
        IOptionStorage storage,
        IDictionary<int, string> presetNames,
        int currentPreset,
        byte currentVersion,
        string currentPresetName = null)
    {
        if (archiveBytes == null || archiveBytes.Length == 0)
            throw new PresetImportExportException("Preset archive is empty.");
        if (archiveBytes.Length > MaxArchiveFileBytes)
            throw new PresetImportExportException("Preset archive is too large.");

        try
        {
            using var memoryStream = new MemoryStream(archiveBytes, writable: false);
            using var archive = new ZipArchive(memoryStream, ZipArchiveMode.Read);
            var optionsEntry = FindOptionsEntry(archive)
                ?? throw new PresetImportExportException("Preset archive does not contain Options.data.");
            var optionsBytes = ReadEntryBytes(optionsEntry, MaxOptionsEntryBytes, "Options.data");
            var optionsData = ReadOptionsData(optionsBytes, currentVersion);
            string optionsPath = NormalizeArchivePath(optionsEntry.FullName);
            string presetPrefix = optionsPath[..^"options.data".Length] + "presetoptions_";
            var presetDataBySourceId = ReadPresetEntries(archive, presetPrefix, PresetRawDataLimits.MaxPresetNames, MaxArchiveFileBytes - optionsBytes.Length);
            var requestedPresets = GetRequestedPresets(optionsData, presetDataBySourceId);
            ValidateRequestedPresetData(requestedPresets, presetDataBySourceId);

            var files = storage as FileOptionStorage;
            using var presetLock = files?.AcquirePresetLock();
            var existingNames = files?.ReadPresetNamesForUpdate(currentVersion, currentPreset, presetNames)
                ?? new Dictionary<int, string>(presetNames);
            if (currentPresetName != null)
                existingNames.TryAdd(currentPreset, currentPresetName);
            int freeSlots = PresetRawDataLimits.MaxPresetNames - existingNames.Count;
            if (optionsData.PresetNames.Count > freeSlots || presetDataBySourceId.Count > freeSlots)
                throw new PresetImportExportException("Not enough free preset slots.");
            storage.EnsureStorageExists();
            var importPlans = BuildImportPlans(
                requestedPresets,
                presetDataBySourceId,
                existingNames,
                storage.GetExistingPresetDataIds().Append(currentPreset));
            var updatedPresetNames = BuildUpdatedPresetNames(existingNames, importPlans);

            CommitImportPlans(storage, currentVersion, currentPreset, updatedPresetNames, importPlans, currentPresetName != null);
            ReplacePresetNames(presetNames, updatedPresetNames);

            return new PresetImportResult(importPlans.Select(plan => plan.TargetPresetId).ToList());
        }
        catch (PresetImportExportException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new PresetImportExportException($"Invalid preset archive: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new PresetImportExportException("Failed to import preset archive.", ex);
        }
    }

    private static void WriteArchiveEntry(ZipArchive archive, string path, byte[] data)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static string BuildPresetArchivePath(int presetId)
        => $"{PresetArchivePathPrefix}{presetId}{PresetArchivePathSuffix}";

    private static string GetExportPresetName(string name, int presetId)
        => string.IsNullOrWhiteSpace(name) ? $"Preset {presetId + 1}" : name.Trim();

    private static ZipArchiveEntry FindOptionsEntry(ZipArchive archive)
    {
        var entries = archive.Entries.Where(entry => IsOptionsArchivePath(entry.FullName)).Take(2).ToArray();
        if (entries.Length > 1)
            throw new PresetImportExportException("Multiple SaveData/Options.data entries found. Choose an archive containing one preset list.");
        return entries.FirstOrDefault();
    }

    private static bool IsOptionsArchivePath(string path)
    {
        string normalized = NormalizeArchivePath(path);
        return normalized == "savedata/options.data"
            || normalized.EndsWith("/savedata/options.data", StringComparison.Ordinal);
    }

    private static Dictionary<int, byte[]> ReadPresetEntries(ZipArchive archive, string presetPrefix, int freeSlots, int remainingBytes)
    {
        var presetDataBySourceId = new Dictionary<int, byte[]>();
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            if (!TryReadPresetId(entry.FullName, presetPrefix, out int presetId))
                continue;
            if (presetDataBySourceId.ContainsKey(presetId))
                throw new PresetImportExportException($"Duplicate preset ID {presetId} in SaveData.");
            if (presetDataBySourceId.Count >= freeSlots)
                throw new PresetImportExportException("Not enough free preset slots.");
            var data = ReadEntryBytes(entry, Math.Min(MaxPresetEntryBytes, remainingBytes), $"PresetOptions_{presetId}.data");
            remainingBytes -= data.Length;
            presetDataBySourceId.Add(presetId, data);
        }

        return presetDataBySourceId;
    }

    private static bool TryReadPresetId(string path, string presetPrefix, out int presetId)
    {
        presetId = 0;
        string normalized = NormalizeArchivePath(path);
        if (!normalized.StartsWith(presetPrefix, StringComparison.Ordinal))
            return false;

        string idAndSuffix = normalized[presetPrefix.Length..];
        if (!idAndSuffix.EndsWith(".data", StringComparison.Ordinal))
            return false;

        string idText = idAndSuffix[..^".data".Length];
        if (!int.TryParse(idText, out presetId))
        {
            string digits = idText.StartsWith("-", StringComparison.Ordinal) ? idText[1..] : idText;
            if (digits.Length > 0 && digits.All(c => c >= '0' && c <= '9'))
                throw new PresetImportExportException($"Invalid preset ID in file name: {idText}");
            return false;
        }
        if (presetId < 0 || presetId >= CustomOptionSaver.MaxPresetCount)
            throw new PresetImportExportException($"Invalid preset ID in file name: {idText}");
        return true;
    }

    private static string NormalizeArchivePath(string path)
        => (path ?? string.Empty).Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry, int maxBytes, string entryName)
    {
        if (entry.Length > maxBytes)
            throw new PresetImportExportException($"{entryName} is too large.");

        using var stream = entry.Open();
        using var memoryStream = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memoryStream.Length + read > maxBytes)
                throw new PresetImportExportException($"{entryName} is too large.");
            memoryStream.Write(buffer, 0, read);
        }

        return memoryStream.ToArray();
    }

    private static ArchiveOptionData ReadOptionsData(byte[] data, byte expectedVersion)
    {
        if (data.Length < 11)
            throw new PresetImportExportException("Options.data is too short.");

        using var memoryStream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(memoryStream);
        if (reader.ReadByte() != expectedVersion)
            throw new PresetImportExportException("Unsupported Options.data version.");
        if (!ValidateChecksum(reader))
            throw new PresetImportExportException("Options.data checksum is invalid.");

        var (currentPreset, presetNames) = PresetRawDataLimits.ReadPresetDirectory(reader);
        return new ArchiveOptionData(currentPreset, presetNames);
    }

    private static void ValidatePresetRawData(int sourcePresetId, byte[] data)
    {
        if (data == null || data.Length < 6)
            throw new PresetImportExportException($"PresetOptions_{sourcePresetId}.data is too short.");

        try
        {
            using var memoryStream = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(memoryStream);
            if (!ValidateChecksum(reader))
                throw new PresetImportExportException($"PresetOptions_{sourcePresetId}.data checksum is invalid.");

            ReadOptionsForValidation(reader);
            if (memoryStream.Position < memoryStream.Length)
                ReadRoleOptionsForValidation(reader);
            if (memoryStream.Position < memoryStream.Length)
                ReadExclusivitySettingsForValidation(reader);
            if (memoryStream.Position < memoryStream.Length)
                PresetRawDataTailReader.Read(reader, memoryStream.Length, out _, out _, out _);
        }
        catch (PresetImportExportException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PresetImportExportException($"PresetOptions_{sourcePresetId}.data is invalid.", ex);
        }
    }

    private static List<ArchivePresetReference> GetRequestedPresets(
        ArchiveOptionData optionsData,
        IReadOnlyDictionary<int, byte[]> presetDataBySourceId)
    {
        var requestedPresets = optionsData.PresetNames.Keys
            .Concat(presetDataBySourceId.Keys)
            .Where(presetId => presetId >= 0)
            .Distinct()
            .OrderBy(presetId => presetId)
            .Select(presetId => new ArchivePresetReference(
                presetId,
                optionsData.PresetNames.TryGetValue(presetId, out string name)
                    ? name
                    : GetExportPresetName(string.Empty, presetId)))
            .ToList();

        if (requestedPresets.Count == 0)
            throw new PresetImportExportException("Preset archive has no presets.");

        return requestedPresets;
    }

    private static void ValidateRequestedPresetData(
        IEnumerable<ArchivePresetReference> requestedPresets,
        IReadOnlyDictionary<int, byte[]> presetDataBySourceId)
    {
        foreach (var preset in requestedPresets)
        {
            if (!presetDataBySourceId.TryGetValue(preset.SourcePresetId, out byte[] presetData))
                throw new PresetImportExportException($"Preset archive is missing PresetOptions_{preset.SourcePresetId}.data.");
            ValidatePresetRawData(preset.SourcePresetId, presetData);
        }
    }

    private static List<ArchivePresetImportPlan> BuildImportPlans(
        IEnumerable<ArchivePresetReference> requestedPresets,
        IReadOnlyDictionary<int, byte[]> presetDataBySourceId,
        IDictionary<int, string> presetNames,
        IEnumerable<int> existingPresetDataIds)
    {
        var usedIds = new HashSet<int>(presetNames.Keys.Where(id => id >= 0));
        foreach (int presetId in existingPresetDataIds.Where(id => id >= 0))
            usedIds.Add(presetId);

        var usedNames = new HashSet<string>(
            presetNames.Values
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(NormalizePresetNameKey),
            StringComparer.OrdinalIgnoreCase);
        long nextPresetId = usedIds.Count == 0 ? 0 : (long)usedIds.Max() + 1;
        var importPlans = new List<ArchivePresetImportPlan>();

        foreach (var preset in requestedPresets)
        {
            int targetPresetId = GetNextFreePresetId(usedIds, ref nextPresetId);
            string targetName = GetUniquePresetName(preset.Name, usedNames);
            usedIds.Add(targetPresetId);
            importPlans.Add(new ArchivePresetImportPlan(
                targetPresetId,
                targetName,
                presetDataBySourceId[preset.SourcePresetId]));
        }

        return importPlans;
    }

    private static Dictionary<int, string> BuildUpdatedPresetNames(
        IDictionary<int, string> currentPresetNames,
        IEnumerable<ArchivePresetImportPlan> importPlans)
    {
        var updatedPresetNames = new Dictionary<int, string>(currentPresetNames);
        foreach (var plan in importPlans)
            updatedPresetNames[plan.TargetPresetId] = plan.Name;
        PresetRawDataLimits.ValidatePresetNamesForWrite(updatedPresetNames);
        return updatedPresetNames;
    }

    private static void CommitImportPlans(
        IOptionStorage storage,
        byte currentVersion,
        int currentPreset,
        IReadOnlyDictionary<int, string> updatedPresetNames,
        IReadOnlyCollection<ArchivePresetImportPlan> importPlans,
        bool preserveCurrentPreset)
    {
        var savedPresetIds = new List<int>();
        try
        {
            if (preserveCurrentPreset && !storage.PresetDataExists(currentPreset))
            {
                storage.SavePresetData(currentPreset, CustomOptionManager.GetCustomOptions());
                savedPresetIds.Add(currentPreset);
            }
            foreach (var plan in importPlans)
            {
                storage.SavePresetRawData(plan.TargetPresetId, plan.PresetData);
                savedPresetIds.Add(plan.TargetPresetId);
            }

            storage.SaveOptionData(currentVersion, currentPreset, updatedPresetNames);
        }
        catch
        {
            RollBackSavedPresets(storage, savedPresetIds);
            throw;
        }
    }

    private static void RollBackSavedPresets(IOptionStorage storage, IEnumerable<int> savedPresetIds)
    {
        foreach (int savedPresetId in savedPresetIds)
        {
            try
            {
                storage.DeletePresetRawData(savedPresetId);
            }
            catch (Exception rollbackEx)
            {
                Logger.Warning($"Failed to roll back imported preset {savedPresetId}: {rollbackEx.Message}");
            }
        }
    }

    private static void ReplacePresetNames(
        IDictionary<int, string> targetPresetNames,
        IReadOnlyDictionary<int, string> updatedPresetNames)
    {
        targetPresetNames.Clear();
        foreach (var pair in updatedPresetNames)
            targetPresetNames[pair.Key] = pair.Value;
    }

    private static void ReadOptionsForValidation(BinaryReader reader)
    {
        int optionCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxOptions, "option count");
        for (int i = 0; i < optionCount; i++)
        {
            _ = PresetRawDataLimits.ReadOptionId(reader);
            _ = reader.ReadByte();
        }
    }

    private static void ReadRoleOptionsForValidation(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxRoleOptions, "role option count");
        for (int i = 0; i < count; i++)
        {
            _ = PresetRawDataLimits.ReadRoleId(reader);
            _ = reader.ReadByte();
            _ = reader.ReadInt32();
        }
    }

    private static void ReadExclusivitySettingsForValidation(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxExclusivitySettings, "exclusivity setting count");
        for (int i = 0; i < count; i++)
        {
            _ = reader.ReadInt32();
            int roleCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxExclusivityRoles, "exclusivity role count");
            for (int j = 0; j < roleCount; j++)
                _ = PresetRawDataLimits.ReadRoleId(reader, "exclusivity role id");
        }
    }

    private static bool ValidateChecksum(BinaryReader reader)
    {
        int random = reader.ReadByte();
        int checksum = reader.ReadByte();
        return random * random == checksum;
    }

    internal static int GetNextFreePresetId(ISet<int> usedIds, ref long nextPresetId)
    {
        long maxPresetCount = CustomOptionSaver.MaxPresetCount;
        if (nextPresetId < 0 || nextPresetId >= maxPresetCount)
            nextPresetId = 0;

        long scanned = 0;
        while (scanned < maxPresetCount)
        {
            int candidate = (int)nextPresetId;
            nextPresetId++;
            scanned++;
            if (nextPresetId >= maxPresetCount)
                nextPresetId = 0;
            if (!usedIds.Contains(candidate))
                return candidate;
        }

        throw new PresetImportExportException("No free preset slot available.");
    }

    private static string GetUniquePresetName(string sourceName, ISet<string> usedNameKeys)
    {
        string baseName = string.IsNullOrWhiteSpace(sourceName) ? "Imported Preset" : sourceName.Trim();
        string candidate = baseName;
        int suffix = 2;
        while (!usedNameKeys.Add(NormalizePresetNameKey(candidate)))
        {
            string ending = $" ({suffix})";
            int length = Math.Min(baseName.Length, PresetRawDataLimits.MaxPresetNameLength - ending.Length);
            if (length > 0 && char.IsHighSurrogate(baseName[length - 1]))
                length--;
            candidate = baseName[..length] + ending;
            suffix++;
        }

        return candidate;
    }

    private static string NormalizePresetNameKey(string name)
        => (name ?? string.Empty).Trim();

    private sealed class ArchiveOptionData
    {
        public int CurrentPreset { get; }
        public Dictionary<int, string> PresetNames { get; }

        public ArchiveOptionData(int currentPreset, Dictionary<int, string> presetNames)
        {
            CurrentPreset = currentPreset;
            PresetNames = presetNames;
        }
    }

    private sealed class ArchivePresetReference
    {
        public int SourcePresetId { get; }
        public string Name { get; }

        public ArchivePresetReference(int sourcePresetId, string name)
        {
            SourcePresetId = sourcePresetId;
            Name = name;
        }
    }

    private sealed class ArchivePresetImportPlan
    {
        public int TargetPresetId { get; }
        public string Name { get; }
        public byte[] PresetData { get; }

        public ArchivePresetImportPlan(int targetPresetId, string name, byte[] presetData)
        {
            TargetPresetId = targetPresetId;
            Name = name;
            PresetData = presetData;
        }
    }
}

public static partial class CustomOptionSaver
{
    public static byte[] ExportCurrentPresetArchive()
    {
        return ExportSelectedPresetsArchive(new[] { CurrentPreset });
    }

    public static byte[] ExportAllPresetsArchive()
    {
        return ExportSelectedPresetsArchive(null, Storage);
    }

    public static byte[] ExportSelectedPresetsArchive(IEnumerable<int> presetIds)
        => ExportSelectedPresetsArchive(presetIds, Storage);

    internal static byte[] ExportSelectedPresetsArchive(IEnumerable<int> presetIds, IOptionStorage storage)
    {
        using var presetLock = BeginPresetUpdate(storage);
        var selected = (presetIds ?? PresetNames.Keys.Append(CurrentPreset)).Distinct().ToArray();
        if (selected.Contains(CurrentPreset))
        {
            if (currentPresetUnreadable)
                throw new PresetImportExportException("Failed to save the current preset before export.");
            SaveUnderLock(storage);
        }
        return PresetImportExportService.ExportPresetArchive(
            storage,
            selected,
            GetPresetName,
            CurrentPreset,
            CurrentVersion);
    }

    public static PresetImportResult ImportPresetsArchive(byte[] archiveBytes)
        => ImportPresetsArchive(archiveBytes, Storage);

    internal static PresetImportResult ImportPresetsArchive(byte[] archiveBytes, IOptionStorage storage)
    {
        return PresetImportExportService.ImportPresetsArchive(
            archiveBytes,
            storage,
            presetNames,
            CurrentPreset,
            CurrentVersion,
            currentPresetUnreadable ? null : GetPresetName(CurrentPreset));
    }
}

internal static class PresetRawDataLimits
{
    public const int MaxPresetNames = 256;
    public const int MaxPresetNameBytes = 1024;
    public const int MaxPresetNameLength = 128;
    public const int MaxOptionIdBytes = 1024;
    public const int MaxOptionIdLength = 256;
    public const int MaxRoleIdBytes = 256;
    public const int MaxRoleIdLength = 128;
    public const int MaxCategoryNameBytes = 512;
    public const int MaxCategoryNameLength = 128;
    public const int MaxOptions = 4096;
    public const int MaxRoleOptions = 256;
    public const int MaxExclusivitySettings = 256;
    public const int MaxExclusivityRoles = 256;
    public const int MaxModifierRoleOptions = 256;
    public const int MaxModifierAssignFilterRoles = 256;
    public const int MaxGhostRoleOptions = 256;
    public const int MaxCategoryAssignFilters = 128;
    public const int MaxCategoryAssignFilterRoles = 256;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static (int, Dictionary<int, string>) ReadPresetDirectory(BinaryReader reader)
    {
        int current = ReadPresetId(reader);
        int count = ReadCount(reader, MaxPresetNames, "preset name count");
        var names = new Dictionary<int, string>(count);
        for (int i = 0; i < count; i++)
        {
            int id = ReadPresetId(reader);
            if (!names.TryAdd(id, ReadPresetName(reader)))
                throw new InvalidDataException($"Duplicate preset ID: {id}");
        }
        return (current, names);
    }

    private static int ReadPresetId(BinaryReader reader)
    {
        int id = reader.ReadInt32();
        if (id < 0 || id >= CustomOptionSaver.MaxPresetCount)
            throw new InvalidDataException($"Invalid preset ID: {id}");
        return id;
    }

    public static string ReadPresetName(BinaryReader reader)
        => ReadLimitedString(reader, MaxPresetNameBytes, MaxPresetNameLength, "preset name");

    public static string ReadOptionId(BinaryReader reader)
        => ReadLimitedString(reader, MaxOptionIdBytes, MaxOptionIdLength, "option id");

    public static string ReadRoleId(BinaryReader reader, string fieldName = "role id")
        => ReadLimitedString(reader, MaxRoleIdBytes, MaxRoleIdLength, fieldName);

    public static string ReadCategoryName(BinaryReader reader)
        => ReadLimitedString(reader, MaxCategoryNameBytes, MaxCategoryNameLength, "category name");

    public static void ValidatePresetNamesForWrite(IReadOnlyDictionary<int, string> presetNames)
    {
        if (presetNames == null)
            throw new InvalidDataException("Preset name list is null.");
        if (presetNames.Count > MaxPresetNames)
            throw new InvalidDataException("Preset data preset name count is invalid.");

        foreach (var pair in presetNames)
            ValidatePresetNameForWrite(pair.Value);
    }

    public static bool IsPresetNameWithinLimits(string value)
    {
        string name = value ?? string.Empty;
        return name.Length <= MaxPresetNameLength
            && Encoding.UTF8.GetByteCount(name) <= MaxPresetNameBytes;
    }

    private static void ValidatePresetNameForWrite(string value)
    {
        if (!IsPresetNameWithinLimits(value))
            throw new InvalidDataException("Preset data preset name is too long.");
    }

    public static int ReadCount(BinaryReader reader, int maxCount, string fieldName)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > maxCount)
            throw new InvalidDataException($"Preset data {fieldName} is invalid.");
        return count;
    }

    private static string ReadLimitedString(BinaryReader reader, int maxBytes, int maxLength, string fieldName)
    {
        int byteCount = Read7BitEncodedInt(reader, fieldName);
        if (byteCount < 0 || byteCount > maxBytes)
            throw new InvalidDataException($"Preset data {fieldName} is too long.");

        byte[] bytes = reader.ReadBytes(byteCount);
        if (bytes.Length != byteCount)
            throw new EndOfStreamException();

        string value;
        try
        {
            value = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"Preset data {fieldName} contains invalid UTF-8.", ex);
        }
        if (value.Length > maxLength)
            throw new InvalidDataException($"Preset data {fieldName} is too long.");
        return value;
    }

    private static int Read7BitEncodedInt(BinaryReader reader, string fieldName)
    {
        int count = 0;
        int shift = 0;
        while (shift != 35)
        {
            byte b = reader.ReadByte();
            if (shift == 28 && b > 7)
                throw new InvalidDataException($"Preset data {fieldName} length is invalid.");
            count |= (b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
                return count;
        }

        throw new InvalidDataException($"Preset data {fieldName} length is invalid.");
    }
}

internal static class PresetRawDataTailReader
{
    private const int MaxParseBranchAttempts = 4096;

    public static void Read(
        BinaryReader reader,
        long streamLength,
        out List<ModifierRoleOptionSnapshot> modifierRoleOptions,
        out List<GhostRoleOptionSnapshot> ghostRoleOptions,
        out List<CategoryAssignFilterSnapshot> categoryAssignFilters)
    {
        long tailStart = reader.BaseStream.Position;
        if (tailStart > streamLength)
            throw new PresetImportExportException("Preset data tail position is invalid.");

        if (streamLength - tailStart > int.MaxValue)
            throw new PresetImportExportException("Preset data tail is too large.");

        byte[] tail = reader.ReadBytes((int)(streamLength - tailStart));
        if (TryRead(tail, out modifierRoleOptions, out ghostRoleOptions, out categoryAssignFilters))
            return;

        throw new PresetImportExportException("Preset data modifier/ghost/category sections are invalid.");
    }

    private static bool TryRead(
        byte[] tail,
        out List<ModifierRoleOptionSnapshot> modifierRoleOptions,
        out List<GhostRoleOptionSnapshot> ghostRoleOptions,
        out List<CategoryAssignFilterSnapshot> categoryAssignFilters)
    {
        modifierRoleOptions = new List<ModifierRoleOptionSnapshot>();
        ghostRoleOptions = new List<GhostRoleOptionSnapshot>();
        categoryAssignFilters = new List<CategoryAssignFilterSnapshot>();

        try
        {
            using var memoryStream = new MemoryStream(tail, writable: false);
            using var reader = new BinaryReader(memoryStream);
            int modifierCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxModifierRoleOptions, "modifier role option count");
            int parseBranchAttempts = 0;
            if (TryReadModifierRoleOptions(
                reader,
                modifierCount,
                new List<ModifierRoleOptionSnapshot>(modifierCount),
                ref parseBranchAttempts,
                out modifierRoleOptions,
                out ghostRoleOptions,
                out categoryAssignFilters))
            {
                return true;
            }
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
        }

        modifierRoleOptions = new List<ModifierRoleOptionSnapshot>();
        ghostRoleOptions = new List<GhostRoleOptionSnapshot>();
        categoryAssignFilters = new List<CategoryAssignFilterSnapshot>();
        return false;
    }

    private static bool TryReadModifierRoleOptions(
        BinaryReader reader,
        int remainingCount,
        List<ModifierRoleOptionSnapshot> snapshots,
        ref int parseBranchAttempts,
        out List<ModifierRoleOptionSnapshot> modifierRoleOptions,
        out List<GhostRoleOptionSnapshot> ghostRoleOptions,
        out List<CategoryAssignFilterSnapshot> categoryAssignFilters)
    {
        modifierRoleOptions = new List<ModifierRoleOptionSnapshot>();
        ghostRoleOptions = new List<GhostRoleOptionSnapshot>();
        categoryAssignFilters = new List<CategoryAssignFilterSnapshot>();

        if (remainingCount == 0)
        {
            if (!TryReadRemainingSections(reader, out ghostRoleOptions, out categoryAssignFilters))
                return false;

            modifierRoleOptions = snapshots;
            return true;
        }

        long snapshotStart = reader.BaseStream.Position;
        ModifierRoleOptionSnapshot snapshot;
        try
        {
            snapshot = ReadModifierRoleOptionWithoutAssignFilters(reader);
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }

        var branchOrder = ModifierHasAssignFilter(snapshot.ModifierRoleId)
            ? new[] { true, false }
            : new[] { false, true };

        foreach (bool readAssignFilterPayload in branchOrder)
        {
            parseBranchAttempts++;
            if (parseBranchAttempts > MaxParseBranchAttempts)
                return false;

            reader.BaseStream.Position = snapshotStart;
            int snapshotCountBeforeBranch = snapshots.Count;
            try
            {
                var candidate = ReadModifierRoleOptionWithoutAssignFilters(reader);
                if (readAssignFilterPayload)
                    ReadAssignFilterRoles(reader, candidate.AssignFilterRoles);

                snapshots.Add(candidate);
                if (TryReadModifierRoleOptions(
                    reader,
                    remainingCount - 1,
                    snapshots,
                    ref parseBranchAttempts,
                    out modifierRoleOptions,
                    out ghostRoleOptions,
                    out categoryAssignFilters))
                {
                    return true;
                }

                snapshots.RemoveAt(snapshots.Count - 1);
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                while (snapshots.Count > snapshotCountBeforeBranch)
                    snapshots.RemoveAt(snapshots.Count - 1);
            }
        }

        reader.BaseStream.Position = snapshotStart;
        return false;
    }

    private static bool TryReadRemainingSections(
        BinaryReader reader,
        out List<GhostRoleOptionSnapshot> ghostRoleOptions,
        out List<CategoryAssignFilterSnapshot> categoryAssignFilters)
    {
        ghostRoleOptions = new List<GhostRoleOptionSnapshot>();
        // null distinguishes a missing legacy section from an explicitly empty filter list.
        categoryAssignFilters = null;

        try
        {
            if (reader.BaseStream.Position == reader.BaseStream.Length)
                return true;

            ghostRoleOptions = ReadGhostRoleOptions(reader);
            if (reader.BaseStream.Position == reader.BaseStream.Length)
                return true;

            categoryAssignFilters = ReadCategoryAssignFilters(reader);
            return reader.BaseStream.Position == reader.BaseStream.Length;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            ghostRoleOptions = new List<GhostRoleOptionSnapshot>();
            categoryAssignFilters = new List<CategoryAssignFilterSnapshot>();
            return false;
        }
    }

    private static ModifierRoleOptionSnapshot ReadModifierRoleOptionWithoutAssignFilters(BinaryReader reader)
    {
        return new ModifierRoleOptionSnapshot
        {
            ModifierRoleId = PresetRawDataLimits.ReadRoleId(reader, "modifier role id"),
            NumberOfCrews = reader.ReadByte(),
            Percentage = reader.ReadInt32(),
            MaxImpostors = reader.ReadInt32(),
            ImpostorChance = reader.ReadInt32(),
            MaxNeutrals = reader.ReadInt32(),
            NeutralChance = reader.ReadInt32(),
            MaxCrewmates = reader.ReadInt32(),
            CrewmateChance = reader.ReadInt32()
        };
    }

    private static void ReadAssignFilterRoles(BinaryReader reader, List<string> roles)
    {
        int assignFilterCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxModifierAssignFilterRoles, "modifier assign filter count");
        for (int i = 0; i < assignFilterCount; i++)
            roles.Add(PresetRawDataLimits.ReadRoleId(reader, "modifier assign filter role id"));
    }

    private static List<GhostRoleOptionSnapshot> ReadGhostRoleOptions(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxGhostRoleOptions, "ghost role option count");
        var snapshots = new List<GhostRoleOptionSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            snapshots.Add(new GhostRoleOptionSnapshot
            {
                GhostRoleId = PresetRawDataLimits.ReadRoleId(reader, "ghost role id"),
                NumberOfCrews = reader.ReadByte(),
                Percentage = reader.ReadInt32()
            });
        }

        return snapshots;
    }

    private static List<CategoryAssignFilterSnapshot> ReadCategoryAssignFilters(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxCategoryAssignFilters, "category assign filter count");
        var snapshots = new List<CategoryAssignFilterSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            string categoryName = PresetRawDataLimits.ReadCategoryName(reader);
            int roleCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxCategoryAssignFilterRoles, "category assign filter role count");
            var roles = new List<string>(roleCount);
            for (int j = 0; j < roleCount; j++)
                roles.Add(PresetRawDataLimits.ReadRoleId(reader, "category assign filter role id"));

            snapshots.Add(new CategoryAssignFilterSnapshot
            {
                CategoryName = categoryName,
                Roles = roles
            });
        }

        return snapshots;
    }

    private static bool ModifierHasAssignFilter(string modifierRoleId)
    {
        if (!Enum.TryParse<ModifierRoleId>(modifierRoleId, out var parsedModifierRoleId))
            return false;
        return CustomRoleManager.AllModifiers
            .FirstOrDefault(role => role.ModifierRole == parsedModifierRoleId)
            ?.AssignFilter == true;
    }

    private static bool IsReadFailure(Exception ex)
        => ex is EndOfStreamException
            || ex is IOException
            || ex is ArgumentException
            || ex is InvalidDataException;
}

public partial class FileOptionStorage
{
    internal FileStream AcquirePresetLock(bool waitForWriter = false)
    {
        EnsureStorageExists();
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(_optionFileName + ".import.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waitForWriter && attempt < 100)
            {
                System.Threading.Thread.Sleep(50);
            }
            catch (IOException ex)
            {
                throw new PresetImportExportException("Could not lock the preset directory. Retry after the other preset operation finishes.", ex);
            }
        }
    }

    internal Dictionary<int, string> ReadPresetNamesForUpdate(byte version, int currentPreset, IDictionary<int, string> localNames = null,
        bool discardEdits = false)
    {
        EnsureOptionsWritable();
        FileStream stream;
        try { stream = File.OpenRead(_optionFileName); }
        catch (FileNotFoundException)
        {
            if (lastDirectoryNames != null || GetExistingPresetDataIds().Count != 0)
                throw new IOException("Options.data is missing. Restore it before saving.");
            return null;
        }
        using var reader = new BinaryReader(stream);
        if (reader.ReadByte() != version || !ValidateChecksum(reader))
            throw new InvalidDataException("Invalid Options.data.");
        var (selected, names) = PresetRawDataLimits.ReadPresetDirectory(reader);
        if (discardEdits)
            return names;
        if (selected != currentPreset)
            throw new PresetConflictException("The selected preset has changed. Reload presets before saving changes.", names);
        if (localNames != null && lastDirectoryNames != null)
        {
            // Keep pending local edits only if the entry on disk still matches our last read/write.
            foreach (var (id, oldName) in lastDirectoryNames)
                if (names.TryGetValue(id, out var diskName) && diskName == oldName)
                {
                    if (localNames.TryGetValue(id, out var localName)) names[id] = localName;
                    else names.Remove(id);
                }
            foreach (var (id, name) in localNames)
                if (!lastDirectoryNames.ContainsKey(id)) names.TryAdd(id, name);
        }
        return names;
    }

    public bool IsPresetReadOnly(int preset)
    {
        string path = GetPresetFileName(preset);
        return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
    }

    public bool PresetDataExists(int preset)
    {
        lock (FileLocker)
        {
            return File.Exists(GetPresetFileName(preset));
        }
    }

    public (bool success, byte[] data) LoadPresetRawData(int preset)
    {
        lock (FileLocker)
        {
            string fileName = GetPresetFileName(preset);
            if (!File.Exists(fileName))
                return (false, Array.Empty<byte>());

            using var stream = File.OpenRead(fileName);
            int length = GetPresetLength(stream, preset);
            using var reader = new BinaryReader(stream);
            var data = reader.ReadBytes(length);
            if (data.Length != length || stream.ReadByte() != -1)
                throw new IOException($"Preset {preset} changed while being read.");
            return (true, data);
        }
    }

    private static int GetPresetLength(FileStream stream, int preset)
    {
        long length = stream.Length;
        if (length > PresetImportExportService.MaxPresetEntryBytes)
            throw new PresetImportExportException($"Preset {preset} exceeds the file size limit.");
        return (int)length;
    }

    public void SavePresetRawData(int preset, byte[] data)
    {
        lock (FileLocker)
        {
            EnsureStorageExists();
            WriteAtomically(GetPresetFileName(preset), stream => stream.Write(data ?? Array.Empty<byte>()), PresetImportExportService.MaxPresetEntryBytes);
        }
    }

    public void DeletePresetRawData(int preset)
    {
        lock (FileLocker)
        {
            string fileName = GetPresetFileName(preset);
            if (File.Exists(fileName))
                File.Delete(fileName);
            if (rememberedPreset == preset)
            {
                rememberedFile = null;
                rememberedSettings = null;
            }
        }
    }

    public IReadOnlyCollection<int> GetExistingPresetDataIds()
    {
        lock (FileLocker)
        {
            if (!_directory.Exists)
                return Array.Empty<int>();

            string presetFilePrefix = Path.GetFileName(_presetFileNameBase);
            var presetIds = new List<int>();
            foreach (var file in _directory.EnumerateFiles($"{presetFilePrefix}*.data"))
            {
                string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(file.Name);
                if (!fileNameWithoutExtension.StartsWith(presetFilePrefix, StringComparison.Ordinal))
                    continue;

                string idText = fileNameWithoutExtension[presetFilePrefix.Length..];
                if (int.TryParse(idText, out int presetId) && presetId >= 0)
                    presetIds.Add(presetId);
            }

            return presetIds;
        }
    }

    public (bool success, PresetSnapshot snapshot) LoadPresetSnapshot(int preset)
    {
        lock (FileLocker)
        {
            var (exists, bytes) = LoadPresetRawData(preset);
            if (!exists)
                return (false, new PresetSnapshot());
            using var fileStream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(fileStream);

            if (!ValidateChecksum(reader))
                return (false, new PresetSnapshot());

            var snapshot = ReadSnapshotContents(reader, preset);
            snapshot.SourceFile = bytes;
            return (true, snapshot);
        }
    }

    internal static PresetSnapshot CaptureCurrentSettings(int preset)
    {
        using var stream = new MemoryStream(SerializeSettings(CustomOptionManager.GetCustomOptions()), writable: false);
        using var reader = new BinaryReader(stream);
        return ReadSnapshotContents(reader, preset);
    }

    private static PresetSnapshot ReadSnapshotContents(BinaryReader reader, int preset)
    {
        var fileStream = reader.BaseStream;
        var snapshot = new PresetSnapshot
        {
            SourcePresetId = preset,
            Options = ReadOptions(reader)
        };

        if (fileStream.Position < fileStream.Length)
            snapshot.RoleOptions = ReadRoleOptionSnapshots(reader);
        if (fileStream.Position < fileStream.Length)
        {
            snapshot.HasExclusivitySettingsSection = true;
            snapshot.ExclusivitySettings = ReadExclusivitySettingSnapshots(reader);
        }
        if (fileStream.Position < fileStream.Length)
        {
            PresetRawDataTailReader.Read(
                reader,
                fileStream.Length,
                out var modifierRoleOptions,
                out var ghostRoleOptions,
                out var categoryAssignFilters);
            snapshot.ModifierRoleOptions = modifierRoleOptions;
            snapshot.GhostRoleOptions = ghostRoleOptions;
            snapshot.HasCategoryAssignFilterSection = categoryAssignFilters != null;
            if (categoryAssignFilters != null)
                snapshot.CategoryAssignFilters = categoryAssignFilters;
        }

        return snapshot;
    }

    public void SavePresetSnapshot(int preset, PresetSnapshot snapshot)
    {
        lock (FileLocker)
        {
            EnsureStorageExists();
            string fileName = GetPresetFileName(preset);
            WriteAtomically(fileName, stream =>
            {
                using var writer = new BinaryWriter(stream);
                WriteChecksum(writer);
                WriteOptionSnapshots(writer, snapshot.Options);
                WriteRoleOptionSnapshots(writer, snapshot.RoleOptions);
                WriteOptionalPresetSections(writer, snapshot);
            }, PresetImportExportService.MaxPresetEntryBytes);
        }
    }

    private string GetPresetFileName(int preset)
        => $"{_presetFileNameBase}{preset}.data";

    private static List<RoleOptionSnapshot> ReadRoleOptionSnapshots(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxRoleOptions, "role option count");
        var snapshots = new List<RoleOptionSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            snapshots.Add(new RoleOptionSnapshot
            {
                RoleId = PresetRawDataLimits.ReadRoleId(reader),
                NumberOfCrews = reader.ReadByte(),
                Percentage = reader.ReadInt32()
            });
        }
        return snapshots;
    }

    private static List<ExclusivitySettingSnapshot> ReadExclusivitySettingSnapshots(BinaryReader reader)
    {
        int count = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxExclusivitySettings, "exclusivity setting count");
        var snapshots = new List<ExclusivitySettingSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            int maxAssign = reader.ReadInt32();
            int roleCount = PresetRawDataLimits.ReadCount(reader, PresetRawDataLimits.MaxExclusivityRoles, "exclusivity role count");
            var roles = new List<string>(roleCount);
            for (int j = 0; j < roleCount; j++)
                roles.Add(PresetRawDataLimits.ReadRoleId(reader, "exclusivity role id"));

            snapshots.Add(new ExclusivitySettingSnapshot
            {
                MaxAssign = maxAssign,
                Roles = roles
            });
        }
        return snapshots;
    }

    private static void WriteOptionalPresetSections(BinaryWriter writer, PresetSnapshot snapshot)
    {
        if (!ShouldWriteExclusivitySection(snapshot))
            return;

        WriteExclusivitySettingSnapshots(writer, snapshot.ExclusivitySettings);
        WriteModifierRoleOptionSnapshots(writer, snapshot.ModifierRoleOptions);
        WriteGhostRoleOptionSnapshots(writer, snapshot.GhostRoleOptions);
        if (snapshot.HasCategoryAssignFilterSection || snapshot.CategoryAssignFilters.Count > 0)
            WriteCategoryAssignFilterSnapshots(writer, snapshot.CategoryAssignFilters);
    }

    private static bool ShouldWriteExclusivitySection(PresetSnapshot snapshot)
    {
        // Tail sections are serialized after exclusivity, so tail data still needs the preceding block.
        return snapshot.HasExclusivitySettingsSection
            || snapshot.ExclusivitySettings.Count > 0
            || HasTailSections(snapshot);
    }

    private static bool HasTailSections(PresetSnapshot snapshot)
        => snapshot.ModifierRoleOptions.Count > 0
            || snapshot.GhostRoleOptions.Count > 0
            || snapshot.HasCategoryAssignFilterSection || snapshot.CategoryAssignFilters.Count > 0;

    private static void WriteOptionSnapshots(BinaryWriter writer, Dictionary<string, byte> options)
    {
        writer.Write(options.Count);
        foreach (var pair in options)
            WriteOption(writer, pair.Key, pair.Value);
    }

    private static void WriteRoleOptionSnapshots(BinaryWriter writer, IReadOnlyCollection<RoleOptionSnapshot> snapshots)
    {
        writer.Write(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            writer.Write(snapshot.RoleId);
            writer.Write(snapshot.NumberOfCrews);
            writer.Write(snapshot.Percentage);
        }
    }

    private static void WriteExclusivityCount(BinaryWriter writer, int count)
    {
        if (count > PresetRawDataLimits.MaxExclusivitySettings)
            throw new InvalidDataException($"Too many exclusivity settings: {count} (maximum {PresetRawDataLimits.MaxExclusivitySettings}).");
        writer.Write(count);
    }

    private static void WriteExclusivitySettingSnapshots(BinaryWriter writer, IReadOnlyCollection<ExclusivitySettingSnapshot> snapshots)
    {
        WriteExclusivityCount(writer, snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            writer.Write(snapshot.MaxAssign);
            writer.Write(snapshot.Roles.Count);
            foreach (string role in snapshot.Roles)
                writer.Write(role);
        }
    }

    private static void WriteModifierRoleOptionSnapshots(BinaryWriter writer, IReadOnlyCollection<ModifierRoleOptionSnapshot> snapshots)
    {
        writer.Write(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            writer.Write(snapshot.ModifierRoleId);
            writer.Write(snapshot.NumberOfCrews);
            writer.Write(snapshot.Percentage);
            writer.Write(snapshot.MaxImpostors);
            writer.Write(snapshot.ImpostorChance);
            writer.Write(snapshot.MaxNeutrals);
            writer.Write(snapshot.NeutralChance);
            writer.Write(snapshot.MaxCrewmates);
            writer.Write(snapshot.CrewmateChance);

            if (snapshot.AssignFilterRoles.Count > 0 || ModifierHasAssignFilter(snapshot.ModifierRoleId))
            {
                writer.Write(snapshot.AssignFilterRoles.Count);
                foreach (string role in snapshot.AssignFilterRoles)
                    writer.Write(role);
            }
        }
    }

    private static void WriteGhostRoleOptionSnapshots(BinaryWriter writer, IReadOnlyCollection<GhostRoleOptionSnapshot> snapshots)
    {
        writer.Write(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            writer.Write(snapshot.GhostRoleId);
            writer.Write(snapshot.NumberOfCrews);
            writer.Write(snapshot.Percentage);
        }
    }

    private static void WriteCategoryAssignFilterSnapshots(BinaryWriter writer, IReadOnlyCollection<CategoryAssignFilterSnapshot> snapshots)
    {
        writer.Write(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            writer.Write(snapshot.CategoryName);
            writer.Write(snapshot.Roles.Count);
            foreach (string role in snapshot.Roles)
                writer.Write(role);
        }
    }

    private static bool ModifierHasAssignFilter(string modifierRoleId)
    {
        if (!Enum.TryParse<ModifierRoleId>(modifierRoleId, out var parsedModifierRoleId))
            return false;
        return CustomRoleManager.AllModifiers
            .FirstOrDefault(role => role.ModifierRole == parsedModifierRoleId)
            ?.AssignFilter == true;
    }
}

internal sealed class PresetSnapshotRuntimeApplier
{
    private readonly Action<string, string> reportFailure;
    private string section;

    private PresetSnapshotRuntimeApplier(Action<string, string> reportFailure)
    {
        this.reportFailure = reportFailure;
    }

    private void ApplyRows<T>(IEnumerable<T> rows, Func<T, string> getName, Action<T> apply)
    {
        int index = 0;
        foreach (var row in rows)
        {
            index++;
            string name = null;
            try
            {
                name = getName(row);
                apply(row);
            }
            catch (Exception ex) when (reportFailure != null)
            {
                reportFailure(section, $"{section} [{name ?? index.ToString()}]: {ex.Message}");
            }
        }
    }
    private Dictionary<TId, TSnapshot> IndexRoles<TId, TSnapshot>(
        IEnumerable<TSnapshot> snapshots, Func<TSnapshot, string> getId) where TId : struct, Enum
    {
        var byId = new Dictionary<TId, TSnapshot>();
        ApplyRows(snapshots, getId, snapshot =>
        {
            if (Enum.TryParse<TId>(getId(snapshot), out var id))
                byId[id] = snapshot;
        });
        return byId;
    }

    public static void Apply(PresetSnapshot snapshot, Action<string, string> reportFailure = null)
        => new PresetSnapshotRuntimeApplier(reportFailure).ApplySnapshot(snapshot);

    private void ApplySnapshot(PresetSnapshot snapshot)
    {
        ApplySection(nameof(snapshot.RoleOptions), () => ApplyRoleOptions(snapshot.RoleOptions));
        if (snapshot.HasExclusivitySettingsSection)
            ApplySection(nameof(snapshot.ExclusivitySettings), () => ApplyExclusivitySettings(snapshot.ExclusivitySettings));
        ApplySection(nameof(snapshot.ModifierRoleOptions), () => ApplyModifierRoleOptions(snapshot.ModifierRoleOptions));
        ApplySection(nameof(snapshot.GhostRoleOptions), () => ApplyGhostRoleOptions(snapshot.GhostRoleOptions));
        if (snapshot.HasCategoryAssignFilterSection || snapshot.CategoryAssignFilters.Count > 0)
            ApplySection(nameof(snapshot.CategoryAssignFilters), () => ApplyCategoryAssignFilters(snapshot.CategoryAssignFilters));

        void ApplySection(string section, Action apply)
        {
            this.section = section;
            try { apply(); }
            catch (Exception ex) when (reportFailure != null) { reportFailure(section, $"{section}: {ex.Message}"); }
        }
    }

    private void ApplyRoleOptions(IEnumerable<RoleOptionSnapshot> snapshots)
    {
        if (RoleOptionManager.RoleOptions == null)
        {
            if (snapshots.Any())
                throw new InvalidOperationException("RoleOptions is not initialized.");
            return;
        }

        var byId = IndexRoles<RoleId, RoleOptionSnapshot>(snapshots, row => row.RoleId);
        ApplyRows(RoleOptionManager.RoleOptions, r => r.RoleId.ToString(), roleOption =>
        {
            if (!byId.TryGetValue(roleOption.RoleId, out var snapshot))
                snapshot = new RoleOptionSnapshot();

            roleOption.LocalNumberOfCrews = snapshot.NumberOfCrews;
            roleOption.LocalPercentage = snapshot.Percentage;
        });
    }

    private void ApplyExclusivitySettings(IEnumerable<ExclusivitySettingSnapshot> snapshots)
    {
        RoleOptionManager.ClearLocalExclusivitySettings();
        ApplyRows(snapshots, r => null, snapshot =>
        {
            string[] validRoles = snapshot.Roles
                .Where(role => Enum.TryParse<RoleId>(role, out _))
                .ToArray();
            RoleOptionManager.AddLocalExclusivitySetting(snapshot.MaxAssign, validRoles);
        });
    }

    private void ApplyModifierRoleOptions(IEnumerable<ModifierRoleOptionSnapshot> snapshots)
    {
        if (RoleOptionManager.ModifierRoleOptions == null)
        {
            if (snapshots.Any())
                throw new InvalidOperationException("ModifierRoleOptions is not initialized.");
            return;
        }

        var byId = IndexRoles<ModifierRoleId, ModifierRoleOptionSnapshot>(snapshots, row => row.ModifierRoleId);
        ApplyRows(RoleOptionManager.ModifierRoleOptions, r => r.ModifierRoleId.ToString(), modifierRoleOption =>
        {
            if (!byId.TryGetValue(modifierRoleOption.ModifierRoleId, out var snapshot))
                snapshot = new ModifierRoleOptionSnapshot();

            modifierRoleOption.LocalNumberOfCrews = snapshot.NumberOfCrews;
            modifierRoleOption.LocalPercentage = snapshot.Percentage;
            modifierRoleOption.LocalMaxImpostors = snapshot.MaxImpostors;
            modifierRoleOption.LocalImpostorChance = snapshot.ImpostorChance;
            modifierRoleOption.LocalMaxNeutrals = snapshot.MaxNeutrals;
            modifierRoleOption.LocalNeutralChance = snapshot.NeutralChance;
            modifierRoleOption.LocalMaxCrewmates = snapshot.MaxCrewmates;
            modifierRoleOption.LocalCrewmateChance = snapshot.CrewmateChance;

            modifierRoleOption.LocalAssignFilterList = snapshot.AssignFilterRoles
                .Where(role => Enum.TryParse<RoleId>(role, out _))
                .Select(Enum.Parse<RoleId>)
                .ToList();
        });
    }

    private void ApplyGhostRoleOptions(IEnumerable<GhostRoleOptionSnapshot> snapshots)
    {
        if (RoleOptionManager.GhostRoleOptions == null)
        {
            if (snapshots.Any())
                throw new InvalidOperationException("GhostRoleOptions is not initialized.");
            return;
        }

        var byId = IndexRoles<GhostRoleId, GhostRoleOptionSnapshot>(snapshots, row => row.GhostRoleId);
        ApplyRows(RoleOptionManager.GhostRoleOptions, r => r.RoleId.ToString(), ghostRoleOption =>
        {
            if (!byId.TryGetValue(ghostRoleOption.RoleId, out var snapshot))
                snapshot = new GhostRoleOptionSnapshot();

            ghostRoleOption.LocalNumberOfCrews = snapshot.NumberOfCrews;
            ghostRoleOption.LocalPercentage = snapshot.Percentage;
        });
    }

    private void ApplyCategoryAssignFilters(IEnumerable<CategoryAssignFilterSnapshot> snapshots)
    {
        ApplyRows(CustomOptionManager.OptionCategories, c => c.Name, category =>
        {
            if (category.HasModifierAssignFilter) category.LocalModifierAssignFilter.Clear();
        });

        ApplyRows(snapshots, r => r.CategoryName, snapshot =>
        {
            var category = CustomOptionManager.OptionCategories.FirstOrDefault(
                optionCategory => optionCategory.Name == snapshot.CategoryName && optionCategory.HasModifierAssignFilter);
            if (category == null)
                return;

            category.LocalModifierAssignFilter = snapshot.Roles
                .Where(role => Enum.TryParse<RoleId>(role, out _))
                .Select(Enum.Parse<RoleId>)
                .ToList();
        });
    }
}
