using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using SuperNewRoles.Modules;
using Xunit;

namespace SuperNewRoles.Tests;

public sealed class ConfigInitializationTests : IDisposable
{
    private readonly string path = Path.GetTempFileName();
    private readonly List<string> warnings = new();

    [Fact]
    public void CreatesMissingFileOnFirstLaunch()
    {
        File.Delete(path);
        var config = new ConfigFile(path, false);
        ConfigRoles.InitializeConfig(config, c => c.Bind("Default", "First", true), warnings.Add);
        Assert.Contains("First = true", File.ReadAllText(path));
        Assert.Empty(warnings);
    }

    [Fact]
    public void RetriesWhenFirstSaveIsBlocked()
    {
        var config = new ConfigFile(path, false);
        using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int reloads = 0;
        config.ConfigReloaded += (_, _) =>
        {
            if (++reloads == 2) reader.Dispose();
        };
        ConfigRoles.InitializeConfig(config, c => c.Bind("Default", "First", true), warnings.Add);
        Assert.Equal(2, reloads);
        Assert.Contains("First = true", File.ReadAllText(path));
        Assert.Empty(warnings);
    }

    [Fact]
    public void PreservesSettingsWrittenByAnotherInstanceDuringBinding()
    {
        File.WriteAllText(path, "[Default]\nFirst = true\n");
        var config = new ConfigFile(path, false);
        ConfigEntry<bool> first = null;
        ConfigRoles.InitializeConfig(config, c =>
        {
            first = c.Bind("Default", "First", true);
            c.Bind("Default", "Second", false);
            File.WriteAllText(path, "[Default]\nFirst = false\nOther = 42\n");
        }, warnings.Add);
        Assert.False(first.Value);
        var saved = File.ReadAllText(path);
        Assert.Contains("First = false", saved);
        Assert.Contains("Other = 42", saved);
        Assert.Contains("Second = false", saved);
        Assert.Empty(warnings);
    }

    [Fact]
    public void DoesNotLoadOrOverwriteAnUnfinishedWrite()
    {
        File.WriteAllText(path, "[Default]\nFirst = false\n");
        var config = new ConfigFile(path, false);
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        writer.Write(System.Text.Encoding.UTF8.GetBytes("[Default]\nFirst = true\n"));
        writer.Flush();
        ConfigEntry<bool> first = null;
        ConfigRoles.InitializeConfig(config, c => first = c.Bind("Default", "First", true), warnings.Add);
        Assert.False(first.Value);
        Assert.Single(warnings);
        Assert.True(config.SaveOnConfigSet);
    }

    [Fact]
    public void LockedFileDoesNotInterruptBindingOrDisableLaterSaves()
    {
        const string original = "[Custom]\nAuto Copy Game Code = false\n";
        File.WriteAllText(path, original);
        var config = new ConfigFile(path, false);
        ConfigEntry<bool> entry = null;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ConfigRoles.InitializeConfig(config, c =>
            {
                entry = c.Bind("Custom", "Auto Copy Game Code", true);
                c.Bind("Default", "ProcessorAffinityMask", 3UL);
            }, warnings.Add);
            Assert.Single(warnings);
            Assert.False(entry.Value);
            Assert.Equal(original, File.ReadAllText(path));
        }
        Assert.True(config.SaveOnConfigSet);
        entry.Value = true;
        Assert.Contains("Auto Copy Game Code = true", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavesOnlyAfterBindingAndRespectsExistingPolicy(bool autoSave)
    {
        var config = new ConfigFile(path, false) { SaveOnConfigSet = autoSave };
        ConfigRoles.InitializeConfig(config, c =>
        {
            c.Bind("Default", "First", true);
            Assert.Empty(File.ReadAllText(path));
            c.Bind("Default", "Second", false);
        }, warnings.Add);
        Assert.Equal(autoSave, config.SaveOnConfigSet);
        Assert.Equal(autoSave, File.ReadAllText(path).Contains("Second = false"));
        Assert.Empty(warnings);
    }

    [Fact]
    public void BindingErrorsPropagateWithoutSavingPartialConfig()
    {
        var config = new ConfigFile(path, false);
        Assert.Throws<IOException>(() => ConfigRoles.InitializeConfig(config, c =>
        {
            c.Bind("Default", "First", true);
            throw new IOException();
        }, warnings.Add));
        Assert.True(config.SaveOnConfigSet);
        Assert.Empty(File.ReadAllText(path));
        Assert.Empty(warnings);
    }

    public void Dispose() => File.Delete(path);
}
