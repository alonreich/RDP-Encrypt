using System;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RDPVault;

public readonly struct AppVersion : IComparable<AppVersion>, IEquatable<AppVersion>
{
    public const int LegacyDateTagMajor = 1000;

    private static readonly Regex Pattern = new(@"^[vV]?(\d{1,4})\.(\d{1,2})\.(\d{1,2})$", RegexOptions.CultureInvariant);

    public AppVersion(int major, int minor, int patch)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    public static AppVersion Current { get; } = FromAssembly(typeof(AppVersion).Assembly);

    public static string CurrentCommit { get; } = ReadCommit(typeof(AppVersion).Assembly);

    public string Tag => "v" + ToString();

    public int AndroidVersionCode => 30000000 + Major * 10000 + Minor * 100 + Patch;

    public static AppVersion FromAssembly(Assembly assembly)
    {
        var v = assembly.GetName().Version;
        return v == null ? new AppVersion(0, 0, 0) : new AppVersion(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool TryParse(string? text, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Pattern.Match(text.Trim());
        if (!m.Success) return false;
        int major = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        if (major >= LegacyDateTagMajor) return false;
        version = new AppVersion(major,
            int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        return true;
    }

    private static string ReadCommit(Assembly assembly)
    {
        string info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int plus = info.IndexOf('+');
        if (plus < 0 || plus == info.Length - 1) return "";
        string sha = info[(plus + 1)..];
        return sha.Length > 12 ? sha[..12] : sha;
    }

    public int CompareTo(AppVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public bool Equals(AppVersion other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is AppVersion v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch);
    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    public static bool operator ==(AppVersion a, AppVersion b) => a.Equals(b);
    public static bool operator !=(AppVersion a, AppVersion b) => !a.Equals(b);
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(AppVersion a, AppVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(AppVersion a, AppVersion b) => a.CompareTo(b) >= 0;
}
