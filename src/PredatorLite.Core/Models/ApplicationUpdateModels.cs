using System.Globalization;

namespace PredatorLite.Core.Models;

public enum UpdateChannel
{
    Stable,
    Rc
}

public enum ApplicationReleaseKind
{
    Beta = 0,
    Rc = 1,
    Stable = 2
}

public readonly record struct ApplicationReleaseVersion(
    int Major,
    int Minor,
    int Patch,
    ApplicationReleaseKind Kind = ApplicationReleaseKind.Stable,
    int PrereleaseIteration = 0) : IComparable<ApplicationReleaseVersion>
{
    private const int MaxBaseComponent = 65535;
    private const int MinPrereleaseIteration = 1;
    private const int MaxPrereleaseIteration = 9999;

    public bool IsStable => Kind == ApplicationReleaseKind.Stable;

    public bool IsRc => Kind == ApplicationReleaseKind.Rc;

    public bool IsPrerelease => Kind != ApplicationReleaseKind.Stable;

    public Version BaseVersion => new(Major, Minor, Patch, 0);

    public string DisplayVersion => Kind switch
    {
        ApplicationReleaseKind.Stable => string.Create(
            CultureInfo.InvariantCulture,
            $"{Major}.{Minor}.{Patch}"),
        ApplicationReleaseKind.Rc => string.Create(
            CultureInfo.InvariantCulture,
            $"{Major}.{Minor}.{Patch}-rc.{PrereleaseIteration}"),
        ApplicationReleaseKind.Beta => string.Create(
            CultureInfo.InvariantCulture,
            $"{Major}.{Minor}.{Patch}-beta.{PrereleaseIteration}"),
        _ => throw new InvalidOperationException($"Unsupported release kind: {Kind}.")
    };

    public string TagName => $"v{DisplayVersion}";

    public UpdateChannel EffectiveChannel => Kind == ApplicationReleaseKind.Rc
        ? UpdateChannel.Rc
        : UpdateChannel.Stable;

    public static ApplicationReleaseVersion FromVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new ApplicationReleaseVersion(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0));
    }

    public static bool TryParse(
        string? value,
        out ApplicationReleaseVersion result,
        bool allowLeadingV = false,
        bool allowBuildMetadata = false)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        ReadOnlySpan<char> span = value.AsSpan().Trim();
        if (allowLeadingV && span.StartsWith("v", StringComparison.Ordinal))
        {
            span = span[1..];
        }

        int plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            if (!allowBuildMetadata)
            {
                return false;
            }

            span = span[..plusIndex];
        }

        ReadOnlySpan<char> basePart = span;
        ReadOnlySpan<char> suffixPart = ReadOnlySpan<char>.Empty;
        int dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            basePart = span[..dashIndex];
            suffixPart = span[(dashIndex + 1)..];
            if (suffixPart.IsEmpty)
            {
                return false;
            }
        }

        if (!TryParseBaseVersion(basePart, out int major, out int minor, out int patch))
        {
            return false;
        }

        if (suffixPart.IsEmpty)
        {
            result = new ApplicationReleaseVersion(major, minor, patch);
            return true;
        }

        ApplicationReleaseKind kind;
        ReadOnlySpan<char> iterationPart;
        if (suffixPart.StartsWith("rc.", StringComparison.Ordinal))
        {
            kind = ApplicationReleaseKind.Rc;
            iterationPart = suffixPart[3..];
        }
        else if (suffixPart.StartsWith("beta.", StringComparison.Ordinal))
        {
            kind = ApplicationReleaseKind.Beta;
            iterationPart = suffixPart[5..];
        }
        else
        {
            return false;
        }

        if (!TryParseCanonicalInteger(iterationPart, MinPrereleaseIteration, MaxPrereleaseIteration, out int iteration))
        {
            return false;
        }

        result = new ApplicationReleaseVersion(major, minor, patch, kind, iteration);
        return true;
    }

    public int CompareTo(ApplicationReleaseVersion other)
    {
        int compare = Major.CompareTo(other.Major);
        if (compare != 0)
        {
            return compare;
        }

        compare = Minor.CompareTo(other.Minor);
        if (compare != 0)
        {
            return compare;
        }

        compare = Patch.CompareTo(other.Patch);
        if (compare != 0)
        {
            return compare;
        }

        compare = Kind.CompareTo(other.Kind);
        if (compare != 0)
        {
            return compare;
        }

        return PrereleaseIteration.CompareTo(other.PrereleaseIteration);
    }

    public static bool operator <(ApplicationReleaseVersion left, ApplicationReleaseVersion right) =>
        left.CompareTo(right) < 0;

    public static bool operator <=(ApplicationReleaseVersion left, ApplicationReleaseVersion right) =>
        left.CompareTo(right) <= 0;

    public static bool operator >(ApplicationReleaseVersion left, ApplicationReleaseVersion right) =>
        left.CompareTo(right) > 0;

    public static bool operator >=(ApplicationReleaseVersion left, ApplicationReleaseVersion right) =>
        left.CompareTo(right) >= 0;

    public override string ToString() => DisplayVersion;

    private static bool TryParseBaseVersion(
        ReadOnlySpan<char> value,
        out int major,
        out int minor,
        out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;

        int firstDot = value.IndexOf('.');
        if (firstDot <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> remainder = value[(firstDot + 1)..];
        int secondDot = remainder.IndexOf('.');
        if (secondDot <= 0 || remainder[(secondDot + 1)..].Contains('.'))
        {
            return false;
        }

        return TryParseCanonicalInteger(value[..firstDot], 0, MaxBaseComponent, out major) &&
            TryParseCanonicalInteger(remainder[..secondDot], 0, MaxBaseComponent, out minor) &&
            TryParseCanonicalInteger(remainder[(secondDot + 1)..], 0, MaxBaseComponent, out patch);
    }

    private static bool TryParseCanonicalInteger(
        ReadOnlySpan<char> span,
        int minValue,
        int maxValue,
        out int parsed)
    {
        parsed = 0;
        if (span.IsEmpty || (span.Length > 1 && span[0] == '0'))
        {
            return false;
        }

        foreach (char character in span)
        {
            if (character < '0' || character > '9')
            {
                return false;
            }
        }

        return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) &&
            parsed >= minValue &&
            parsed <= maxValue;
    }
}

public sealed record ApplicationUpdateCheckResult(
    Version LatestVersion,
    ApplicationUpdate? Update,
    ApplicationReleaseVersion? LatestReleaseVersion = null)
{
    public bool IsUpdateAvailable => Update is not null;

    public ApplicationReleaseVersion EffectiveLatestReleaseVersion =>
        LatestReleaseVersion ?? ApplicationReleaseVersion.FromVersion(LatestVersion);
}

public sealed record ApplicationUpdate(
    Version Version,
    Uri ReleasePageUri,
    string InstallerFileName,
    Uri InstallerDownloadUri,
    Uri ChecksumDownloadUri,
    long InstallerSize,
    string? InstallerDigest,
    ApplicationReleaseVersion? ReleaseVersion = null)
{
    public ApplicationReleaseVersion EffectiveReleaseVersion =>
        ReleaseVersion ?? ApplicationReleaseVersion.FromVersion(Version);

    public string DisplayVersion => EffectiveReleaseVersion.DisplayVersion;

    public bool IsPrerelease => EffectiveReleaseVersion.IsPrerelease;
}
