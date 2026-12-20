using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RDPVault;

public static class ReleaseNotes
{
    public const string ResourceName = "RDPVault.CHANGELOG.md";
    public const string UserSectionHeading = "What's new for you";
    public const string LegacyUserSectionHeading = "What's new";

    private static readonly Regex VersionHeading =
        new(@"^##\s+\[?(?<v>[^\]\s]+)\]?", RegexOptions.CultureInvariant);

    private static string? _bundled;

    public static string? Bundled
    {
        get
        {
            if (_bundled != null) return _bundled;
            try
            {
                using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(ResourceName);
                if (stream == null) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                _bundled = reader.ReadToEnd();
            }
            catch
            {
                _bundled = null;
            }
            return _bundled;
        }
    }

    public static string? VersionSection(string changelog, string version)
    {
        if (string.IsNullOrEmpty(changelog)) return null;
        var lines = changelog.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        bool inside = false;
        foreach (string line in lines)
        {
            var m = VersionHeading.Match(line);
            if (m.Success)
            {
                if (inside) break;
                string v = m.Groups["v"].Value.TrimStart('v', 'V');
                inside = string.Equals(v, version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (inside) sb.AppendLine(line);
        }
        if (!inside && sb.Length == 0) return null;
        string text = sb.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    public static IReadOnlyList<AppVersion> ReleasedVersions(string changelog)
    {
        var list = new List<AppVersion>();
        if (string.IsNullOrEmpty(changelog)) return list;
        foreach (string line in changelog.Replace("\r\n", "\n").Split('\n'))
        {
            var m = VersionHeading.Match(line);
            if (m.Success && AppVersion.TryParse(m.Groups["v"].Value, out var v)) list.Add(v);
        }
        return list;
    }

    public static IReadOnlyList<string> UserFacingItems(string? section)
    {
        var items = new List<string>();
        if (string.IsNullOrWhiteSpace(section)) return items;
        bool inside = false;
        bool sawHeading = false;
        StringBuilder? current = null;

        void Flush()
        {
            if (current == null) return;
            string item = PlainText(current.ToString());
            if (item.Length > 0) items.Add(item);
            current = null;
        }

        foreach (string raw in section.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                Flush();
                sawHeading = true;
                string heading = line[4..].Trim();
                inside = heading.Equals(UserSectionHeading, StringComparison.OrdinalIgnoreCase) || heading.Equals(LegacyUserSectionHeading, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (line.StartsWith("## ", StringComparison.Ordinal)) break;
            if (!(inside || !sawHeading))
            {
                Flush();
                continue;
            }

            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                Flush();
                current = new StringBuilder(trimmed[2..].Trim());
            }
            else if (trimmed.Length == 0)
            {
                Flush();
            }
            else if (current != null && line.Length > trimmed.Length)
            {
                current.Append(' ').Append(trimmed);
            }
            else
            {
                Flush();
            }
        }
        Flush();
        return items;
    }

    public static string FormatItems(IReadOnlyList<string> items, string fallback)
    {
        if (items.Count == 0) return fallback;
        var sb = new StringBuilder();
        foreach (string item in items)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append("• ").Append(item);
        }
        return sb.ToString();
    }

    public static string ForBundledVersion(AppVersion version)
    {
        string? log = Bundled;
        string? section = log == null ? null : VersionSection(log, version.ToString());
        return FormatItems(UserFacingItems(section),
            "No release notes are bundled with this build. The full history is on the releases page.");
    }

    public static string SinceVersion(string? changelog, string? lastSeen, AppVersion current)
    {
        const string fallback = "No release notes are bundled with this build. The full history is on the releases page.";
        if (string.IsNullOrEmpty(changelog)) return fallback;

        bool hasFrom = AppVersion.TryParse(lastSeen, out var from) && from < current;
        var versions = new List<AppVersion>();
        foreach (var v in ReleasedVersions(changelog))
        {
            bool inRange = hasFrom ? v > from && v <= current : v == current;
            if (inRange && !versions.Contains(v)) versions.Add(v);
        }
        versions.Sort((a, b) => b.CompareTo(a));
        if (versions.Count == 0) return fallback;
        if (versions.Count == 1)
            return FormatItems(UserFacingItems(VersionSection(changelog, versions[0].ToString())), fallback);

        var sb = new StringBuilder();
        foreach (var v in versions)
        {
            var items = UserFacingItems(VersionSection(changelog, v.ToString()));
            if (items.Count == 0) continue;
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("Version ").Append(v).Append('\n').Append(FormatItems(items, ""));
        }
        return sb.Length == 0 ? fallback : sb.ToString();
    }

    public static string ForBundledUpgrade(string? lastSeen, AppVersion current) => SinceVersion(Bundled, lastSeen, current);

    public static string PlainText(string markdown)
    {
        string s = markdown;
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");
        s = s.Replace("**", "").Replace("__", "").Replace("`", "");
        s = Regex.Replace(s, @"\s{2,}", " ");
        return s.Trim();
    }
}
