using System.IO;
using System.Linq;
using FluentAssertions;
using SuperNewRoles.CustomCosmetics;
using UnityEngine;
using Xunit;

namespace SuperNewRoles.Tests;

public class CustomCosmeticsLoaderPrefetchTests
{
    [Theory]
    [InlineData("assetbundles")]
    [InlineData("hats")]
    [InlineData("visors")]
    [InlineData("Visors")]
    [InlineData("nameplates")]
    public void HasCosmeticsSection_AcceptsSingleCategory(string key)
    {
        var json = CustomCosmeticsJsonNode.Parse($"{{\"{key}\":[]}}");
        CustomCosmeticsLoader.HasCosmeticsSection(json).Should().BeTrue();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"hats":null}""")]
    [InlineData("""{"Visors":"invalid"}""")]
    public void HasCosmeticsSection_RejectsMissingLists(string json)
    {
        CustomCosmeticsLoader.HasCosmeticsSection(CustomCosmeticsJsonNode.Parse(json)).Should().BeFalse();
    }

    [Theory]
    [InlineData("hinakkyu/TheOtherHats/refs/heads/master/CustomHats.json", "hats", "toliki_climb", "toliki_climb.png")]
    [InlineData("Ujet222/TOPVisors/refs/heads/main/CustomVisors.json", "Visors", "SmileSmile.png", "SmlieSmlie.png")]
    [InlineData("Ujet222/TOPVisors/refs/heads/main/CustomVisors.json", "Visors", "nakit-t.png", "nankit-t.png")]
    public void SpriteFallback_OnlyRetriesKnownMissingFiles(string manifest, string section, string listed, string actual)
    {
        string source = "https://raw.githubusercontent.com/" + manifest;
        string json = section == "hats"
            ? $$"""{"hats":[{"name":"item","resource":"front.png","climbresource":"{{listed}}"}]}"""
            : $$"""{"Visors":[{"name":"item","resource":"{{listed}}"}]}""";
        string fileName = section == "hats" ? "item_climb.png" : "item_idle.png";
        string url = CustomCosmeticsLoader.CollectDownloadJobs(source, json, false)
            .Single(job => Path.GetFileName(job.TargetPath) == fileName).Url;
        url.Should().EndWith("/" + section + "/" + listed);
        string fallback = CustomCosmeticsLoader.GetSpriteFallbackUrl(url, 404);
        fallback.Should().Be(url[..^listed.Length] + actual);
        CustomCosmeticsLoader.GetSpriteFallbackUrl(fallback, 404).Should().BeNull();
        CustomCosmeticsLoader.GetSpriteFallbackUrl(url, 200).Should().BeNull();
        CustomCosmeticsLoader.GetSpriteFallbackUrl(url, 503).Should().BeNull();
        CustomCosmeticsLoader.GetSpriteFallbackUrl("https://cdn.example/" + listed, 404).Should().BeNull();
    }

    [Fact]
    public void CollectDownloadJobs_UsesValidVisorsArrayWhenLowercaseKeyIsMalformed()
    {
        var json = CustomCosmeticsJsonNode.Parse("""
            {"visors":false,"Visors":[{"name":"visor","resource":"idle.png"}]}
            """);
        CustomCosmeticsLoader.HasCosmeticsSection(json).Should().BeTrue();
        var jobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/list.json", json, false);
        jobs.Single().Url.Should().Be("https://cdn.example/Visors/idle.png");
    }

    [Fact]
    public void CollectDownloadJobs_SkipsInvalidResourcesWithoutDroppingOtherItems()
    {
        const string json = """
            {
              "hats":[null, {"name":"hat","resource":"front.png","climbresource":"  "},{"name":"cape","backresource":"back.png"}],
              "visors":[{"name":"empty","flipresource":"orphan.png"},{"name":"valid","resource":"idle.png","flipresource":false}],
              "nameplates":[{"name":"plate","resource":""}]
            }
            """;
        var jobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/list.json", json, false);
        jobs.Select(job => job.Url).Should().BeEquivalentTo(
            "https://cdn.example/hats/front.png", "https://cdn.example/hats/back.png", "https://cdn.example/visors/idle.png");
    }

    [Fact]
    public void ShouldStartHttpPrefetch_Skips_WhenCosmeticsDisabled()
    {
        CustomCosmeticsLoader.ShouldStartHttpPrefetch(
                cosmeticsNotLoaded: true,
                NetworkReachability.ReachableViaLocalAreaNetwork,
                canUseDataConnection: true)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldStartHttpPrefetch_Skips_WhenCarrierDataDisallowed()
    {
        CustomCosmeticsLoader.ShouldStartHttpPrefetch(
                cosmeticsNotLoaded: false,
                NetworkReachability.ReachableViaCarrierDataNetwork,
                canUseDataConnection: false)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldStartHttpPrefetch_Allows_LanAndNotReachable()
    {
        CustomCosmeticsLoader.ShouldStartHttpPrefetch(
                cosmeticsNotLoaded: false,
                NetworkReachability.ReachableViaLocalAreaNetwork,
                canUseDataConnection: false)
            .Should().BeTrue();
        CustomCosmeticsLoader.ShouldStartHttpPrefetch(
                cosmeticsNotLoaded: false,
                NetworkReachability.NotReachable,
                canUseDataConnection: false)
            .Should().BeTrue();
    }

    [Fact]
    public void CollectDownloadJobs_ExtractsBundleAndSpriteUrls()
    {
        const string json = """
            {
              "assetbundles": [
                { "url": "https://cdn.example/hats.bundle", "hash": "abc123" }
              ],
              "hats": [
                { "name": "TestHat", "package": "Pack", "resource": "hat.png", "author": "A" }
              ]
            }
            """;

        var jobs = CustomCosmeticsLoader.CollectDownloadJobs(
            "https://cdn.example/cosmetics.json",
            json,
            isAndroid: false);

        jobs.Should().Contain(job => job.IsAssetBundle && job.Url == "https://cdn.example/hats.bundle" && job.ExpectedHash == "abc123");
        jobs.Should().Contain(job => !job.IsAssetBundle && job.Url == "https://cdn.example/hats/hat.png");
        jobs.Should().Contain(job => job.IsAssetBundle && job.TargetPath.Replace("\\", "/").EndsWith("hats.bundle/abc123.bundle"));
        jobs.Should().Contain(job => !job.IsAssetBundle && job.TargetPath.Replace("\\", "/").EndsWith("Pack/TestHat_front.png"));
        jobs.Should().OnlyContain(job => !string.IsNullOrEmpty(job.TargetPath));
    }

    [Fact]
    public void CollectDownloadJobs_UsesAndroidBundleUrl()
    {
        const string json = """
            {
              "assetbundles": [
                {
                  "url": "https://cdn.example/pc.bundle",
                  "hash": "pc",
                  "url_android": "https://cdn.example/android.bundle",
                  "hash_android": "and"
                }
              ]
            }
            """;

        var androidJobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/cosmetics.json", json, isAndroid: true);
        androidJobs.Should().ContainSingle();
        androidJobs[0].Url.Should().Be("https://cdn.example/android.bundle");
        androidJobs[0].ExpectedHash.Should().Be("and");
        androidJobs[0].TargetPath.Replace("\\", "/").Should().EndWith("android.bundle/and.bundle");

        var pcJobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/cosmetics.json", json, isAndroid: false);
        pcJobs.Should().ContainSingle();
        pcJobs[0].Url.Should().Be("https://cdn.example/pc.bundle");
        pcJobs[0].ExpectedHash.Should().Be("pc");
    }

    [Fact]
    public void CollectDownloadJobs_UsesVisorsFolder_WhenCapitalizedKey()
    {
        const string json = """
            {
              "Visors": [
                { "name": "TestVisor", "package": "Pack", "resource": "idle.png", "flipresource": "flip.png", "climbresource": "climb.png", "author": "A" }
              ]
            }
            """;

        var jobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/cosmetics.json", json, isAndroid: false);
        jobs.Select(job => job.Url).Should().BeEquivalentTo(
            "https://cdn.example/Visors/idle.png",
            "https://cdn.example/Visors/flip.png",
            "https://cdn.example/Visors/climb.png");
        jobs.Should().Contain(job => job.TargetPath.Replace("\\", "/").EndsWith("Pack/TestVisor_idle.png"));
    }

    [Fact]
    public void CollectDownloadJobs_UsesLowercaseVisorsFolder()
    {
        const string json = """
            {
              "visors": [
                { "name": "TestVisor", "package": "Pack", "resource": "idle.png", "author": "A" }
              ]
            }
            """;

        var jobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/cosmetics.json", json, isAndroid: false);
        jobs.Should().ContainSingle();
        jobs[0].Url.Should().Be("https://cdn.example/visors/idle.png");
    }

    [Fact]
    public void CollectDownloadJobs_CollectsHatResourceSuffixes()
    {
        const string json = """
            {
              "hats": [
                {
                  "name": "TestHat",
                  "package": "Pack",
                  "author": "A",
                  "resource": "front.png",
                  "resourceleft": "front_left.png",
                  "backresource": "back.png",
                  "backresourceleft": "back_left.png",
                  "backflipresource": "backflip.png",
                  "flipresource": "flip.png",
                  "climbresource": "climb.png"
                }
              ],
              "nameplates": [
                { "name": "Plate", "package": "Pack", "resource": "plate.png", "author": "A" }
              ]
            }
            """;

        var jobs = CustomCosmeticsLoader.CollectDownloadJobs("https://cdn.example/cosmetics.json", json, isAndroid: false);
        jobs.Where(job => !job.IsAssetBundle).Select(job => job.Url).Should().BeEquivalentTo(
            "https://cdn.example/hats/front.png",
            "https://cdn.example/hats/front_left.png",
            "https://cdn.example/hats/back.png",
            "https://cdn.example/hats/back_left.png",
            "https://cdn.example/hats/backflip.png",
            "https://cdn.example/hats/flip.png",
            "https://cdn.example/hats/climb.png",
            "https://cdn.example/nameplates/plate.png");
        jobs.Select(job => System.IO.Path.GetFileName(job.TargetPath)).Should().BeEquivalentTo(
            "TestHat_front.png",
            "TestHat_front_left.png",
            "TestHat_back.png",
            "TestHat_back_left.png",
            "TestHat_backflip.png",
            "TestHat_flip.png",
            "TestHat_climb.png",
            "Plate_nameplate.png");
    }

    [Fact]
    public void CollectDownloadJobs_ConstrainsUntrustedPathComponentsToCache()
    {
        const string json = """
            {
              "assetbundles": [
                { "url": "https://cdn.example/bundle.bundle", "hash": "../../outside" }
              ],
              "hats": [
                { "name": "../../Hat", "package": "../../Pack", "resource": "hat.png", "author": "A" }
              ]
            }
            """;

        var jobs = CustomCosmeticsLoader.CollectDownloadJobs(
            "https://cdn.example/cosmetics.json",
            json,
            isAndroid: false);

        jobs.Should().NotBeEmpty();
        jobs.Should().OnlyContain(job => CustomCosmeticsLoader.IsCachePath(job.TargetPath));
    }

    [Fact]
    public void IsLocalCosmeticsPath_DetectsRootedRelativeAndExistingFiles()
    {
        CustomCosmeticsLoader.IsLocalCosmeticsPath("./debug_assets.json").Should().BeTrue();
        CustomCosmeticsLoader.IsLocalCosmeticsPath("../debug_assets.json").Should().BeTrue();
        CustomCosmeticsLoader.IsLocalCosmeticsPath(Path.GetTempPath()).Should().BeTrue();
        CustomCosmeticsLoader.IsLocalCosmeticsPath("https://cdn.example/cosmetics.json").Should().BeFalse();
        CustomCosmeticsLoader.IsLocalCosmeticsPath("").Should().BeFalse();

        string tempFile = Path.GetTempFileName();
        try
        {
            CustomCosmeticsLoader.IsLocalCosmeticsPath(tempFile).Should().BeTrue();
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void TryStartHttpPrefetch_DoesNothing_WhenConfigNotInitialized()
    {
        CustomCosmeticsLoader.TryStartHttpPrefetch();
        CustomCosmeticsLoader.HttpPrefetchTask.Should().BeNull();
    }
}
