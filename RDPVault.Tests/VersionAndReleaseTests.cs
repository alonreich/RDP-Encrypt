using Xunit;

namespace RDPVault.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("v2.1.0", 2, 1, 0)]
    [InlineData("2.10.3", 2, 10, 3)]
    [InlineData(" V0.0.1 ", 0, 0, 1)]
    public void ParsesSemanticTags(string tag, int major, int minor, int patch)
    {
        Assert.True(AppVersion.TryParse(tag, out var v));
        Assert.Equal(new AppVersion(major, minor, patch), v);
    }

    [Theory]
    [InlineData("v2026.10.31")]
    [InlineData("v2026.11.08")]
    [InlineData("2.1")]
    [InlineData("2.1.0-beta")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsLegacyDateTagsAndMalformedInput(string? tag)
    {
        Assert.False(AppVersion.TryParse(tag, out _));
    }

    [Fact]
    public void OrdersNumericallyNotLexically()
    {
        Assert.True(new AppVersion(2, 10, 0) > new AppVersion(2, 9, 9));
        Assert.True(new AppVersion(3, 0, 0) > new AppVersion(2, 99, 99));
        Assert.True(new AppVersion(2, 1, 0) == new AppVersion(2, 1, 0));
    }

    [Fact]
    public void ASecondReleaseOnTheSameDateRanksAboveTheFirstAndBelowTheNextDay()
    {
        Assert.True(AppVersion.TryParse("v26.12.20.1", out var second));
        Assert.True(AppVersion.TryParse("v26.12.20", out var first));
        Assert.True(AppVersion.TryParse("v26.12.21", out var nextDay));
        Assert.True(second > first);
        Assert.True(nextDay > second);
        Assert.True(second.AndroidVersionCode > first.AndroidVersionCode);
        Assert.True(nextDay.AndroidVersionCode > new AppVersion(26, 12, 20, 99).AndroidVersionCode);
        Assert.True(first.AndroidVersionCode > 30000000 + 999 * 10000 + 99 * 100 + 99);
        Assert.Equal("26.12.20.1", second.ToString());
        Assert.Equal("26.12.20", first.ToString());
    }

    [Fact]
    public void AndroidVersionCodeIsMonotonicAndAboveEveryLegacyCode()
    {
        Assert.True(new AppVersion(0, 0, 0).AndroidVersionCode > 26123123);
        Assert.True(new AppVersion(2, 1, 1).AndroidVersionCode > new AppVersion(2, 1, 0).AndroidVersionCode);
        Assert.True(new AppVersion(2, 2, 0).AndroidVersionCode > new AppVersion(2, 1, 99).AndroidVersionCode);
        Assert.True(new AppVersion(999, 99, 99).AndroidVersionCode < 2_100_000_000);
    }

    [Fact]
    public void CurrentVersionMatchesVersionFile()
    {
        string root = FindRepoRoot();
        string text = File.ReadAllText(Path.Combine(root, "version.txt")).Trim();
        Assert.True(AppVersion.TryParse(text, out var expected), "version.txt must be MAJOR.MINOR.PATCH");
        Assert.Equal(expected, AppVersion.Current);
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "version.txt"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

public class ReleaseNotesTests
{
    private const string Sample = """
        # Changelog

        ## [Unreleased]

        ### What's new

        - Pending thing.

        ## [2.2.0] - 2026-12-01

        ### What's new

        - Faster **unlock** on old phones.
        - See [the guide](https://example.com) for details.

        ### Technical

        - Swapped `Foo` for `Bar`.

        ## [2.1.0] - 2026-11-08

        ### What's new

        - First release with updates.
        """;

    [Fact]
    public void ExtractsOnlyTheRequestedVersion()
    {
        string? section = ReleaseNotes.VersionSection(Sample, "2.2.0");
        Assert.NotNull(section);
        Assert.Contains("Faster", section);
        Assert.DoesNotContain("First release", section);
        Assert.DoesNotContain("Pending", section);
    }

    [Fact]
    public void UserFacingItemsExcludeTechnicalAndStripMarkdown()
    {
        var items = ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(Sample, "v2.2.0"));
        Assert.Equal(new[] { "Faster unlock on old phones.", "See the guide for details." }, items);
    }

    [Fact]
    public void MissingVersionReturnsNull()
    {
        Assert.Null(ReleaseNotes.VersionSection(Sample, "9.9.9"));
    }

    [Fact]
    public void BundledChangelogIsEmbeddedAndHasUnreleasedSection()
    {
        Assert.NotNull(ReleaseNotes.Bundled);
        Assert.NotNull(ReleaseNotes.VersionSection(ReleaseNotes.Bundled!, "Unreleased"));
    }

    [Fact]
    public void RepositoryChangelogHasUserFacingNotesForEveryReleasedVersion()
    {
        string log = File.ReadAllText(Path.Combine(AppVersionTests.FindRepoRoot(), "docs", "CHANGELOG.md"));
        foreach (var line in log.Split('\n'))
        {
            if (!line.StartsWith("## [", StringComparison.Ordinal)) continue;
            string v = line[4..line.IndexOf(']')];
            if (!AppVersion.TryParse(v, out _)) continue;
            Assert.NotEmpty(ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(log, v)));
        }
    }
}

public class UpdateCheckerTests
{
    private static readonly string RepoUrl = "https://github.com/" + UpdateChecker.Repository;

    [Fact]
    public void RepositoryIsStampedAtBuildTime()
    {
        Assert.True(UpdateChecker.IsConfigured, "Build did not stamp RdpVaultRepository (git origin / GITHUB_REPOSITORY).");
        Assert.Matches(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$", UpdateChecker.Repository);
    }

    private static string ReleaseJson(string tag, bool withApk = true, bool draft = false, string? host = null) => $$"""
        {
          "tag_name": "{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": false,
          "html_url": "{{RepoUrl}}/releases/tag/{{tag}}",
          "published_at": "2026-12-01T10:00:00Z",
          "body": "### What's new\n\n- Something users care about.\n\n### Technical\n\n- Internal.",
          "assets": [
            { "name": "RDPVault.exe", "size": 100, "browser_download_url": "{{host ?? RepoUrl}}/releases/download/{{tag}}/RDPVault.exe" },
            {{(withApk ? $$"""{ "name": "RDPVault.apk", "size": 50, "browser_download_url": "{{host ?? RepoUrl}}/releases/download/{{tag}}/RDPVault.apk" },""" : "")}}
            { "name": "SHA256SUMS.txt", "size": 10, "browser_download_url": "{{host ?? RepoUrl}}/releases/download/{{tag}}/SHA256SUMS.txt" }
          ]
        }
        """;

    [Fact]
    public void NewerReleaseIsOffered()
    {
        var r = UpdateChecker.Evaluate(ReleaseJson("v2.2.0"), new AppVersion(2, 1, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, r.Outcome);
        Assert.Equal("• Something users care about.", r.Release!.UserNotes);
    }

    [Theory]
    [InlineData("v2.1.0")]
    [InlineData("v2.0.9")]
    [InlineData("v2026.10.31")]
    public void SameOlderOrLegacyReleaseIsNeverOffered(string tag)
    {
        var r = UpdateChecker.Evaluate(ReleaseJson(tag), new AppVersion(2, 1, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.UpToDate, r.Outcome);
    }

    [Fact]
    public void ReleaseWithoutThisPlatformsAssetIsNotOffered()
    {
        var r = UpdateChecker.Evaluate(ReleaseJson("v2.2.0", withApk: false), new AppVersion(2, 1, 0), UpdateChecker.AndroidAssetName);
        Assert.Equal(UpdateCheckOutcome.UpToDate, r.Outcome);
    }

    [Fact]
    public void DraftsAreIgnored()
    {
        var r = UpdateChecker.Evaluate(ReleaseJson("v2.2.0", draft: true), new AppVersion(2, 1, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.UpToDate, r.Outcome);
    }

    [Fact]
    public void AssetsFromOtherHostsAreDropped()
    {
        var r = UpdateChecker.Evaluate(ReleaseJson("v2.2.0", host: "https://evil.example.com/x"), new AppVersion(2, 1, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.UpToDate, r.Outcome);
        Assert.Empty(r.Release!.Assets);
    }

    [Fact]
    public void ChecksumFileParsing()
    {
        string hash = new string('a', 64);
        string sums = $"{new string('b', 64)}  RDPVault.apk\n{hash.ToUpperInvariant()} *RDPVault.exe\n";
        Assert.Equal(hash, UpdateChecker.ExpectedHash(sums, "RDPVault.exe"));
        Assert.Null(UpdateChecker.ExpectedHash(sums, "Other.exe"));
        Assert.Null(UpdateChecker.ExpectedHash("zz" + new string('a', 62) + "  RDPVault.exe", "RDPVault.exe"));
    }

    [Fact]
    public void AutomaticCheckIsDueOncePerDay()
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdateChecker.IsDue(DateTime.MinValue, now));
        Assert.False(UpdateChecker.IsDue(now.AddHours(-23), now));
        Assert.True(UpdateChecker.IsDue(now.AddHours(-25), now));
        Assert.True(UpdateChecker.IsDue(now.AddDays(3), now));
    }
}
