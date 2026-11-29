using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.Acer;

internal sealed class AcerAesConfig
{
    public const string AgentServiceRegistryPath = AgentServiceAesMetadata.DefaultRegistryPath;
    public const string XSenseRegistryPath = @"Software\Acer\XSense";
    public const string SupportAesValueName = "SupportAES";
    public const string AesKeyValueName = "AESkey";

    private readonly byte[]? _aesKey;

    private AcerAesConfig(
        byte[]? aesKey,
        bool useAes,
        string source,
        AgentServiceAesMetadata agentServiceMetadata,
        RegistryValueMetadata xSenseMetadata)
    {
        _aesKey = aesKey is null ? null : (byte[])aesKey.Clone();
        UseAes = useAes && _aesKey is not null;
        Source = source;
        AgentServiceMetadata = agentServiceMetadata;
        XSenseMetadata = xSenseMetadata;
    }

    public bool UseAes { get; }

    public string Source { get; }

    public AgentServiceAesMetadata AgentServiceMetadata { get; }

    public RegistryValueMetadata XSenseMetadata { get; }

    public static AcerAesConfig Plaintext { get; } = new(
        aesKey: null,
        useAes: false,
        source: "Plaintext",
        agentServiceMetadata: AgentServiceAesMetadata.Absent,
        xSenseMetadata: RegistryValueMetadata.Absent);

    public byte[]? GetAesKeyCopy() => _aesKey is null ? null : (byte[])_aesKey.Clone();

    public static AcerAesConfig CreateForKey(byte[]? aesKey, string source = "Configured")
    {
        if (aesKey is null)
        {
            return Plaintext;
        }

        if (aesKey.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("AES key must be 16, 24, or 32 bytes.", nameof(aesKey));
        }

        return new AcerAesConfig(
            aesKey,
            useAes: true,
            source,
            AgentServiceAesMetadata.Absent,
            RegistryValueMetadata.Absent);
    }

    public static AcerAesConfig ReadCurrent()
    {
        AgentServiceKeySnapshot agentSnapshot = ReadAgentServiceKeySnapshot();
        XSenseKeySnapshot xSenseSnapshot = ReadXSenseKeySnapshot();
        return Resolve(
            agentSnapshot.SupportAes,
            agentSnapshot.AesKey,
            xSenseSnapshot.AesKey,
            agentSnapshot.Metadata,
            xSenseSnapshot.Metadata);
    }

    public static AgentServiceAesMetadata ReadAgentServiceAesMetadata() =>
        ReadAgentServiceKeySnapshot().Metadata;

    public static RegistryValueMetadata ReadXSenseAesKeyMetadata() =>
        ReadXSenseKeySnapshot().Metadata;

    public static AcerAesConfig Resolve(
        int? agentServiceSupportAes,
        string? agentServiceAesKey,
        string? xSenseAesKey,
        string? agentServiceRegistryView = null,
        bool agentServiceKeyExists = false)
    {
        bool exists = agentServiceKeyExists ||
            agentServiceSupportAes.HasValue ||
            agentServiceAesKey is not null ||
            agentServiceRegistryView is not null;
        AgentServiceAesMetadata agentMetadata = exists
            ? new AgentServiceAesMetadata(
                AgentServiceRegistryPath,
                Exists: true,
                RegistryView: agentServiceRegistryView,
                SupportAes: agentServiceSupportAes,
                AesKeyExists: agentServiceAesKey is not null,
                AesKeyLength: agentServiceAesKey?.Length)
            : AgentServiceAesMetadata.Absent;
        RegistryValueMetadata xSenseMetadata = xSenseAesKey is not null
            ? new RegistryValueMetadata(Exists: true, Kind: nameof(RegistryValueKind.String), CharacterLength: xSenseAesKey.Length)
            : RegistryValueMetadata.Absent;

        return Resolve(
            agentServiceSupportAes,
            agentServiceAesKey,
            xSenseAesKey,
            agentMetadata,
            xSenseMetadata);
    }

    internal static bool TryParseSupportAes(object? rawValue, out int supportAes)
    {
        supportAes = 0;
        switch (rawValue)
        {
            case int intValue:
                supportAes = intValue;
                return true;
            case uint uintValue when uintValue <= int.MaxValue:
                supportAes = (int)uintValue;
                return true;
            case long longValue when longValue is >= int.MinValue and <= int.MaxValue:
                supportAes = (int)longValue;
                return true;
            case string stringValue:
                return int.TryParse(
                    stringValue.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out supportAes);
            case byte[] bytes when bytes.Length == 4:
                supportAes = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                return true;
            default:
                return false;
        }
    }

    internal static byte[]? TryParseAesKey(string? rawKey)
    {
        if (rawKey is null ||
            rawKey.Length is not (16 or 24 or 32) ||
            Encoding.UTF8.GetByteCount(rawKey) != rawKey.Length)
        {
            return null;
        }

        return Encoding.ASCII.GetBytes(rawKey);
    }

    public override string ToString() =>
        $"UseAes={UseAes}, Source={Source}, SupportAes={AgentServiceMetadata.SupportAes?.ToString(CultureInfo.InvariantCulture) ?? "null"}";

    private static AcerAesConfig Resolve(
        int? agentServiceSupportAes,
        string? agentServiceAesKey,
        string? xSenseAesKey,
        AgentServiceAesMetadata agentMetadata,
        RegistryValueMetadata xSenseMetadata)
    {
        // Rule 1: HKLM SupportAES == 0 explicitly forces plaintext (ignore stale HKCU key).
        if (agentServiceSupportAes == 0)
        {
            return new AcerAesConfig(
                aesKey: null,
                useAes: false,
                source: "AcerAgentService:Plaintext",
                agentMetadata,
                xSenseMetadata);
        }

        // Rule 2: HKLM SupportAES non-zero -> use HKLM AESkey, falling back to HKCU XSense AESkey.
        if (agentServiceSupportAes is not null)
        {
            byte[]? agentKey = TryParseAesKey(agentServiceAesKey);
            if (agentKey is not null)
            {
                try
                {
                    return new AcerAesConfig(
                        agentKey,
                        useAes: true,
                        source: "AcerAgentService:Aes",
                        agentMetadata,
                        xSenseMetadata);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(agentKey);
                }
            }

            byte[]? fallbackKey = TryParseAesKey(xSenseAesKey);
            if (fallbackKey is not null)
            {
                try
                {
                    return new AcerAesConfig(
                        fallbackKey,
                        useAes: true,
                        source: "XSense:AesFallback",
                        agentMetadata,
                        xSenseMetadata);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(fallbackKey);
                }
            }

            return new AcerAesConfig(
                aesKey: null,
                useAes: false,
                source: "Plaintext:MissingAesKey",
                agentMetadata,
                xSenseMetadata);
        }

        // Rule 3: HKLM SupportAES absent -> preserve legacy HKCU XSense AESkey check.
        byte[]? legacyKey = TryParseAesKey(xSenseAesKey);
        if (legacyKey is not null)
        {
            try
            {
                return new AcerAesConfig(
                    legacyKey,
                    useAes: true,
                    source: "XSense:Aes",
                    agentMetadata,
                    xSenseMetadata);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(legacyKey);
            }
        }

        return new AcerAesConfig(
            aesKey: null,
            useAes: false,
            source: "Plaintext",
            agentMetadata,
            xSenseMetadata);
    }

    private static AgentServiceKeySnapshot ReadAgentServiceKeySnapshot()
    {
        AgentServiceKeySnapshot? view64 = TryReadAgentServiceView(RegistryView.Registry64);
        if (view64 is { HasAesConfigurationValues: true })
        {
            return view64;
        }

        AgentServiceKeySnapshot? view32 = TryReadAgentServiceView(RegistryView.Registry32);
        if (view32 is { HasAesConfigurationValues: true })
        {
            return view32;
        }

        return view64 ?? view32 ?? AgentServiceKeySnapshot.Absent;
    }

    private static AgentServiceKeySnapshot? TryReadAgentServiceView(RegistryView view)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? subKey = baseKey.OpenSubKey(AgentServiceRegistryPath);
            if (subKey is null)
            {
                return null;
            }

            object? rawSupport = subKey.GetValue(SupportAesValueName);
            int? supportAes = TryParseSupportAes(rawSupport, out int parsedSupport)
                ? parsedSupport
                : null;
            object? rawKey = subKey.GetValue(AesKeyValueName);
            bool keyExists = rawKey is not null;
            string? keyString = rawKey as string;
            int? keyLength = keyString?.Length ?? (rawKey as byte[])?.Length;

            AgentServiceAesMetadata metadata = new(
                AgentServiceRegistryPath,
                Exists: true,
                RegistryView: view.ToString(),
                SupportAes: supportAes,
                AesKeyExists: keyExists,
                AesKeyLength: keyLength);
            bool hasValues = rawSupport is not null || keyExists;
            return new AgentServiceKeySnapshot(supportAes, keyString, hasValues, metadata);
        }
        catch
        {
            return null;
        }
    }

    private static XSenseKeySnapshot ReadXSenseKeySnapshot()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(XSenseRegistryPath);
            if (key is null)
            {
                return XSenseKeySnapshot.Absent;
            }

            object? rawValue = key.GetValue(AesKeyValueName);
            if (rawValue is null)
            {
                return XSenseKeySnapshot.Absent;
            }

            string kind = key.GetValueKind(AesKeyValueName).ToString();
            string? keyString = rawValue as string;
            int? length = keyString?.Length ?? (rawValue as byte[])?.Length;
            RegistryValueMetadata metadata = new(Exists: true, Kind: kind, CharacterLength: length);
            return new XSenseKeySnapshot(keyString, metadata);
        }
        catch
        {
            return XSenseKeySnapshot.Absent;
        }
    }

    private sealed record AgentServiceKeySnapshot(
        int? SupportAes,
        string? AesKey,
        bool HasAesConfigurationValues,
        AgentServiceAesMetadata Metadata)
    {
        public static AgentServiceKeySnapshot Absent { get; } = new(
            SupportAes: null,
            AesKey: null,
            HasAesConfigurationValues: false,
            Metadata: AgentServiceAesMetadata.Absent);
    }

    private sealed record XSenseKeySnapshot(
        string? AesKey,
        RegistryValueMetadata Metadata)
    {
        public static XSenseKeySnapshot Absent { get; } = new(
            AesKey: null,
            Metadata: RegistryValueMetadata.Absent);
    }
}
