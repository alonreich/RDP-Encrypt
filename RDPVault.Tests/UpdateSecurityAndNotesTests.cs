using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace RDPVault.Tests;

public class ManifestSignatureTests
{
    private static readonly byte[] Sums = Encoding.UTF8.GetBytes(new string('a', 64) + "  RDPVault.exe\n" + new string('b', 64) + "  RDPVault.apk\n");

    private static (byte[] PublicKey, string Signature) Sign(AppVersion version, byte[] sums)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] sig = key.SignData(UpdateChecker.ManifestSignedBytes(version, sums), HashAlgorithmName.SHA256,
                                  DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return (key.ExportSubjectPublicKeyInfo(), Convert.ToBase64String(sig));
    }

    [Fact]
    public void ValidSignatureFromTrustedKeyVerifies()
    {
        var v = new AppVersion(2, 2, 0);
        var (pub, sig) = Sign(v, Sums);
        Assert.True(UpdateChecker.VerifyManifestSignature(v, Sums, sig + "\n", new[] { pub }));
    }

    [Fact]
    public void SignatureIsBoundToTheVersion()
    {
        var (pub, sig) = Sign(new AppVersion(2, 1, 0), Sums);
        Assert.False(UpdateChecker.VerifyManifestSignature(new AppVersion(9, 9, 9), Sums, sig, new[] { pub }));
    }

    [Fact]
    public void TamperedChecksumsAreRejected()
    {
        var v = new AppVersion(2, 2, 0);
        var (pub, sig) = Sign(v, Sums);
        byte[] tampered = (byte[])Sums.Clone();
        tampered[0] = (byte)'c';
        Assert.False(UpdateChecker.VerifyManifestSignature(v, tampered, sig, new[] { pub }));
    }

    [Fact]
    public void SignatureFromAnUntrustedKeyIsRejected()
    {
        var v = new AppVersion(2, 2, 0);
        var (_, sig) = Sign(v, Sums);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(UpdateChecker.VerifyManifestSignature(v, Sums, sig, new[] { other.ExportSubjectPublicKeyInfo() }));
        Assert.False(UpdateChecker.VerifyManifestSignature(v, Sums, sig, Array.Empty<byte[]>()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public void MalformedSignaturesAreRejected(string sig)
    {
        var (pub, _) = Sign(new AppVersion(2, 2, 0), Sums);
        Assert.False(UpdateChecker.VerifyManifestSignature(new AppVersion(2, 2, 0), Sums, sig, new[] { pub }));
    }

    [Fact]
    public void BuildEmbedsAtLeastOneValidP256PublisherKey()
    {
        var keys = UpdateChecker.TrustedSigningKeys;
        Assert.NotEmpty(keys);
        foreach (var k in keys)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(k, out _);
            Assert.Equal(256, ecdsa.KeySize);
        }
    }

    [Fact]
    public void ReleaseScriptSignsTheSameBytesTheAppVerifies()
    {
        string ps = File.ReadAllText(Path.Combine(AppVersionTests.FindRepoRoot(), "developer_tools", "ReleaseCommon.ps1"));
        string expected = "\"" + UpdateChecker.ManifestSignaturePrefix.Replace("\n", "`n") + "\"";
        Assert.Contains("$script:ManifestPrefix = " + expected, ps);
    }

    [Fact]
    public void SigningKeyFileParsingSkipsCommentsAndBlankLines()
    {
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string b64 = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
        var keys = UpdateChecker.ParseSigningKeys($"# comment\r\n\r\n{b64}\r\n# another\n");
        Assert.Single(keys);
    }
}

public class WrappedAndCumulativeNotesTests
{
    private const string Log = """
        # Changelog

        ## [Unreleased]

        ### What's new

        ### Technical

        ## [2.3.0] - 2027-01-10

        ### What's new

        - Unlocking is faster. It also uses less battery
          on older phones, so the app feels snappier.
        - Second item.

        ### Technical

        - Refactored `Unlock`
          across two lines.

        ## [2.2.0] - 2026-12-01

        ### What's new

        - Backup reminder.

        ## [2.1.0] - 2026-11-08

        ### What's new

        - First release with updates.
        """;

    [Fact]
    public void WrappedBulletsAreJoinedNotTruncated()
    {
        var items = ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(Log, "2.3.0"));
        Assert.Equal(new[]
        {
            "Unlocking is faster. It also uses less battery on older phones, so the app feels snappier.",
            "Second item."
        }, items);
    }

    [Fact]
    public void RepositoryChangelogBulletsAreNeverCutMidSentence()
    {
        string log = File.ReadAllText(Path.Combine(AppVersionTests.FindRepoRoot(), "docs", "CHANGELOG.md"));
        var items = ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(log, "Unreleased"));
        foreach (string item in items)
            Assert.True(item.EndsWith('.') || item.EndsWith(')') || item.EndsWith('!'), $"Truncated item: \"{item}\"");
    }

    [Fact]
    public void SkippedVersionsAreAllShownNewestFirst()
    {
        string text = ReleaseNotes.SinceVersion(Log, "2.1.0", new AppVersion(2, 3, 0));
        int v23 = text.IndexOf("Version 2.3.0", StringComparison.Ordinal);
        int v22 = text.IndexOf("Version 2.2.0", StringComparison.Ordinal);
        Assert.True(v23 >= 0 && v22 > v23);
        Assert.Contains("Backup reminder.", text);
        Assert.DoesNotContain("First release with updates.", text);
        Assert.DoesNotContain("Refactored", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("9.9.9")]
    [InlineData("2.3.0")]
    public void WithoutAUsableLastSeenVersionOnlyTheCurrentVersionIsShown(string lastSeen)
    {
        string text = ReleaseNotes.SinceVersion(Log, lastSeen, new AppVersion(2, 3, 0));
        Assert.StartsWith("• Unlocking is faster.", text);
        Assert.DoesNotContain("Backup reminder.", text);
    }

    [Fact]
    public void UnknownCurrentVersionFallsBack()
    {
        Assert.Contains("No release notes", ReleaseNotes.SinceVersion(Log, null, new AppVersion(5, 0, 0)));
        Assert.Contains("No release notes", ReleaseNotes.SinceVersion(null, "2.1.0", new AppVersion(2, 3, 0)));
    }
}

public class SharedNotesHeadingTests
{
    private const string Log = """
        ## [Unreleased]

        ### What's new for you
        - New heading item.

        ### Technical
        - Not for users.

        ## [26.12.16] - 2026-12-16

        ### What's new
        - Old heading item.
        """;

    [Fact]
    public void TheSharedHeadingIsReadAndReleasedSectionsWithTheOldHeadingStillAre()
    {
        Assert.Equal("What's new for you", ReleaseNotes.UserSectionHeading);
        Assert.Equal(["New heading item."], ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(Log, "Unreleased")));
        Assert.Equal(["Old heading item."], ReleaseNotes.UserFacingItems(ReleaseNotes.VersionSection(Log, "26.12.16")));
    }
}
