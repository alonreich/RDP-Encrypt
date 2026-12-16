using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RDPVault;

public enum UpdateCheckOutcome
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

public sealed record ReleaseInfo(AppVersion Version, string Tag, string PageUrl, string Body,
                                 DateTimeOffset? PublishedAt, IReadOnlyList<ReleaseAsset> Assets)
{
    public ReleaseAsset? FindAsset(string name)
    {
        foreach (var a in Assets)
        {
            if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
        }
        return null;
    }

    public string UserNotes => ReleaseNotes.FormatItems(ReleaseNotes.UserFacingItems(Body),
        "The release page lists the changes in this version.");
}

public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, ReleaseInfo? Release, string Message);

public sealed record DownloadProgress(long Received, long Total, bool Verifying);

public sealed record VerifiedDownload(string Path, string Sha256);

public static class UpdateChecker
{
    public static readonly string Repository = ResolveRepository();
    public static bool IsConfigured => Repository.Length > 0;
    public static string ReleasesPage => "https://github.com/" + Repository + "/releases";
    public static string LatestReleaseApi => "https://api.github.com/repos/" + Repository + "/releases/latest";

    private static string ResolveRepository()
    {
        foreach (var attr in typeof(UpdateChecker).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
        {
            if (attr is System.Reflection.AssemblyMetadataAttribute meta && meta.Key == "RdpVaultRepository" &&
                meta.Value is { } value && System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$"))
            {
                return value;
            }
        }
        return "";
    }
    public const string ChecksumAssetName = "SHA256SUMS.txt";
    public const string SignatureAssetName = "SHA256SUMS.txt.sig";
    public const string WindowsAssetName = "RDPVault.exe";
    public const string AndroidAssetName = "RDPVault.apk";
    public const string SigningKeysResourceName = "RDPVault.UpdateSigningKeys.txt";
    public const string ManifestSignaturePrefix = "RDPVault release manifest v1\nversion: ";

    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private const int DownloadAttempts = 4;

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RDPVault-UpdateCheck", AppVersion.Current.ToString()));
        return client;
    });

    public static bool IsDue(DateTime lastCheckUtc, DateTime nowUtc)
        => lastCheckUtc == DateTime.MinValue || nowUtc - lastCheckUtc >= AutomaticInterval || lastCheckUtc > nowUtc;

    public static async Task<UpdateCheckResult> CheckAsync(string requiredAsset, CancellationToken ct)
    {
        if (!IsConfigured)
            return new(UpdateCheckOutcome.Failed, null, "Update checks are not available in this build.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(MetadataTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await Http.Value.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateCheckOutcome.Failed, null,
                    "No public release was found. The update service cannot see releases while the project's GitHub page is private.");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return new(UpdateCheckOutcome.Failed, null, "GitHub is limiting update checks right now. Try again in an hour.");
            if (!response.IsSuccessStatusCode)
                return new(UpdateCheckOutcome.Failed, null, $"The update server answered with an error ({(int)response.StatusCode}). Try again later.");

            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return Evaluate(json, AppVersion.Current, requiredAsset);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(UpdateCheckOutcome.Failed, null, "The update check timed out. Check your internet connection and try again.");
        }
        catch (HttpRequestException)
        {
            return new(UpdateCheckOutcome.Failed, null, "Could not reach GitHub. Check your internet connection and try again.");
        }
        catch (JsonException)
        {
            return new(UpdateCheckOutcome.Failed, null, "The update information could not be read. Try again later.");
        }
    }

    public static UpdateCheckResult Evaluate(string releaseJson, AppVersion current, string requiredAsset)
    {
        ReleaseInfo? release;
        try { release = ParseRelease(releaseJson); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return new(UpdateCheckOutcome.Failed, null, "The update information could not be read. Try again later.");
        }
        if (release == null)
            return new(UpdateCheckOutcome.UpToDate, null, $"You have the latest version ({current}).");
        if (release.Version <= current)
            return new(UpdateCheckOutcome.UpToDate, release, $"You have the latest version ({current}).");
        if (release.FindAsset(requiredAsset) == null)
            return new(UpdateCheckOutcome.UpToDate, release,
                $"Version {release.Version} exists but has no download for this device yet. You have {current}.");
        return new(UpdateCheckOutcome.UpdateAvailable, release, $"Version {release.Version} is available. You have {current}.");
    }

    public static ReleaseInfo? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;

        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (!AppVersion.TryParse(tag, out var version))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(tag, @"^[vV]?[1-9][0-9]{3}\.[0-9]{1,2}\.[0-9]{1,2}$")) return null;
            throw new JsonException();
        }

        string page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        if (!page.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) page = ReleasesPage;
        string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        DateTimeOffset? published = null;
        if (root.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(pa.GetString(), out var when))
            published = when;

        var assets = new List<ReleaseAsset>();
        if (!root.TryGetProperty("assets", out var arr) || arr.ValueKind != JsonValueKind.Array) throw new JsonException();
        foreach (var a in arr.EnumerateArray())
        {
            string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            string url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            long size = 0;
            if (a.TryGetProperty("size", out var s) && (!s.TryGetInt64(out size) || size < 0)) throw new JsonException();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) throw new JsonException();
            if (!IsTrustedDownloadUrl(url)) continue;
            assets.Add(new ReleaseAsset(name, url, size));
        }
        return new ReleaseInfo(version, tag, page, body, published, assets);
    }

    public static bool IsTrustedDownloadUrl(string url)
        => IsConfigured && url.StartsWith("https://github.com/" + Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);

    public static string? ExpectedHash(string sumsText, string fileName)
    {
        foreach (string raw in sumsText.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length < 66) continue;
            string hash = line[..64];
            string name = line[64..].Trim().TrimStart('*');
            if (!string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (char c in hash)
            {
                if (!Uri.IsHexDigit(c)) return null;
            }
            return hash.ToLowerInvariant();
        }
        return null;
    }


    private static IReadOnlyList<byte[]>? _trustedKeys;

    public static IReadOnlyList<byte[]> TrustedSigningKeys => _trustedKeys ??= LoadTrustedKeys();

    private static IReadOnlyList<byte[]> LoadTrustedKeys()
    {
        try
        {
            using var stream = typeof(UpdateChecker).Assembly.GetManifestResourceStream(SigningKeysResourceName);
            if (stream == null) return Array.Empty<byte[]>();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return ParseSigningKeys(reader.ReadToEnd());
        }
        catch
        {
            return Array.Empty<byte[]>();
        }
    }

    public static IReadOnlyList<byte[]> ParseSigningKeys(string text)
    {
        var keys = new List<byte[]>();
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            try { keys.Add(Convert.FromBase64String(line)); } catch (FormatException) { }
        }
        return keys;
    }

    public static byte[] ManifestSignedBytes(AppVersion version, byte[] sums)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(ManifestSignaturePrefix + version + "\n");
        var all = new byte[prefix.Length + sums.Length];
        Buffer.BlockCopy(prefix, 0, all, 0, prefix.Length);
        Buffer.BlockCopy(sums, 0, all, prefix.Length, sums.Length);
        return all;
    }

    public static bool VerifyManifestSignature(AppVersion version, byte[] sums, string signatureText,
                                               IReadOnlyList<byte[]> trustedKeys)
    {
        byte[] signature;
        try { signature = Convert.FromBase64String(signatureText.Trim()); }
        catch (FormatException) { return false; }
        if (signature.Length != 64) return false;
        byte[] data = ManifestSignedBytes(version, sums);
        foreach (byte[] key in trustedKeys)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(key, out _);
                if (ecdsa.KeySize != 256) continue;
                if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    return true;
            }
            catch (CryptographicException) { }
        }
        return false;
    }

    public static async Task<string> FetchVerifiedHashAsync(ReleaseInfo release, string assetName, CancellationToken ct)
    {
        var sums = release.FindAsset(ChecksumAssetName)
                   ?? throw new InvalidDataException("This release has no checksum file, so the download cannot be verified. Download it from the releases page instead.");
        var sig = release.FindAsset(SignatureAssetName)
                  ?? throw new InvalidDataException("This release is not signed by the RDP Vault publisher, so it is not installed automatically.");
        var keys = TrustedSigningKeys;
        if (keys.Count == 0)
            throw new InvalidDataException("This build has no publisher key to check updates with. Download the update from the releases page.");

        byte[] sumsBytes = await GetBytesAsync(sums.DownloadUrl, ct).ConfigureAwait(false);
        string sigText = Encoding.ASCII.GetString(await GetBytesAsync(sig.DownloadUrl, ct).ConfigureAwait(false));
        if (!VerifyManifestSignature(release.Version, sumsBytes, sigText, keys))
            throw new InvalidDataException("The update's publisher signature is not valid, so it was not downloaded. Please report this on the releases page.");

        return ExpectedHash(Encoding.UTF8.GetString(sumsBytes), assetName)
               ?? throw new InvalidDataException("The checksum file does not list " + assetName + ".");
    }

    public static async Task<VerifiedDownload> DownloadVerifiedAsync(ReleaseInfo release, string assetName, string destinationDir,
                                                                     IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var asset = release.FindAsset(assetName)
                    ?? throw new InvalidOperationException($"Release {release.Version} has no {assetName}.");
        string expected = await FetchVerifiedHashAsync(release, assetName, ct).ConfigureAwait(false);

        Directory.CreateDirectory(destinationDir);
        string final = Path.Combine(destinationDir, $"RDPVault-{release.Version}{Path.GetExtension(assetName)}");
        string partial = final + ".partial";

        if (File.Exists(final))
        {
            progress?.Report(new DownloadProgress(asset.Size, asset.Size, true));
            if (string.Equals(await HashFileAsync(final, ct).ConfigureAwait(false), expected, StringComparison.Ordinal))
                return new VerifiedDownload(final, expected);
            File.Delete(final);
        }

        long already = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        EnsureFreeSpace(destinationDir, asset.Size - already);

        Exception? last = null;
        for (int attempt = 1; attempt <= DownloadAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadToPartialAsync(asset, partial, progress, ct).ConfigureAwait(false);
                last = null;
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException ||
                                       (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                last = ex;
                if (attempt < DownloadAttempts)
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
            }
        }
        if (last != null)
            throw new IOException("The download kept failing. Check your connection and try again; it resumes where it stopped.", last);

        progress?.Report(new DownloadProgress(asset.Size, asset.Size, true));
        string actual = await HashFileAsync(partial, ct).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            try { File.Delete(partial); } catch { }
            throw new InvalidDataException("The downloaded file is damaged or was altered (checksum mismatch). It was deleted; try again.");
        }

        File.Move(partial, final, overwrite: true);
        return new VerifiedDownload(final, expected);
    }

    private static async Task DownloadToPartialAsync(ReleaseAsset asset, string partial,
                                                     IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        long existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (asset.Size > 0 && existing > asset.Size)
        {
            File.Delete(partial);
            existing = 0;
        }
        if (asset.Size > 0 && existing == asset.Size) return;

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
        using var response = await Http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);

        bool resumed = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            File.Delete(partial);
            throw new IOException("The partial download no longer matches the server copy; restarting.");
        }
        response.EnsureSuccessStatusCode();
        if (!resumed) existing = 0;

        long total = asset.Size > 0 ? asset.Size : (response.Content.Headers.ContentLength ?? 0) + existing;
        await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        await using var target = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write,
                                                FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long received = existing;
        long lastReport = 0;
        progress?.Report(new DownloadProgress(received, total, false));
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), stall.Token).ConfigureAwait(false);
            if (read == 0) break;
            await target.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
            received += read;
            if (received - lastReport >= 512 * 1024)
            {
                lastReport = received;
                progress?.Report(new DownloadProgress(received, total, false));
            }
        }
        await target.FlushAsync(ct).ConfigureAwait(false);
        progress?.Report(new DownloadProgress(received, total, false));
        if (asset.Size > 0 && received != asset.Size)
            throw new IOException("The download ended early.");
    }

    private static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MetadataTimeout);
        try
        {
            return await Http.Value.GetByteArrayAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Downloading the release's checksum file timed out. Check your connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new IOException("Could not download the release's checksum file. Check your connection and try again.", ex);
        }
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void EnsureFreeSpace(string dir, long needed)
    {
        if (needed <= 0) return;
        long available;
        try
        {
            string full = Path.GetFullPath(dir);
            string probe = OperatingSystem.IsWindows() ? Path.GetPathRoot(full) ?? full : full;
            var drive = new DriveInfo(probe);
            if (!drive.IsReady) return;
            available = drive.AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }
        if (available < needed + needed / 5)
            throw new IOException($"Not enough free storage for the update (needs about {needed / (1024 * 1024) + 1} MB).");
    }
}
