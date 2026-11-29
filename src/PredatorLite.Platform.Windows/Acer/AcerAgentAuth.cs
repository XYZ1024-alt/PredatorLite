using System.Globalization;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Platform.Windows.Acer;

internal sealed record AcerAgentChallenge(string Nonce, int ExpireSeconds);

internal static class AcerAgentAuth
{
    public const int MaxModelLength = 256;
    public const int MaxNonceLength = 4096;

    private const string BiosRegistryPath = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string SystemProductNameValue = "SystemProductName";
    private const int DerivedKeyLength = 18;

    private static ReadOnlySpan<byte> LowerHexDigits => "0123456789abcdef"u8;

    public static string? ReadModelName()
    {
        string? registryModel = ReadRegistryModelName();
        if (IsValidModelName(registryModel))
        {
            return registryModel;
        }

        string? wmiModel = ReadWmiModelName();
        return IsValidModelName(wmiModel) ? wmiModel : null;
    }

    public static bool IsValidModelName(string? model) =>
        !string.IsNullOrWhiteSpace(model) &&
        model.Length <= MaxModelLength &&
        !ContainsControlCharacter(model);

    public static bool IsValidNonce(string? nonce) =>
        !string.IsNullOrWhiteSpace(nonce) &&
        nonce.Length <= MaxNonceLength &&
        !ContainsControlCharacter(nonce);

    public static bool TryParseChallengeResponse(AcerResponse? response, out AcerAgentChallenge? challenge)
    {
        challenge = null;
        if (response is null ||
            !response.IsSuccess ||
            !string.Equals(response.Request, AcerProtocol.RequestChallenge, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return TryParseChallengeJson(response.Raw, out challenge);
    }

    public static bool TryParseChallengeJson(string? rawJson, out AcerAgentChallenge? challenge)
    {
        challenge = null;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(rawJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("Nonce", out JsonElement nonceElement) ||
                nonceElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string? nonce = nonceElement.GetString();
            if (!IsValidNonce(nonce))
            {
                return false;
            }

            if (!root.TryGetProperty("Expire", out JsonElement expireElement) ||
                !TryReadPositiveInt32(expireElement, out int expireSeconds))
            {
                return false;
            }

            challenge = new AcerAgentChallenge(nonce!, expireSeconds);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool IsValidChallengeAck(AcerResponse? response) =>
        response is not null &&
        response.IsSuccess &&
        string.Equals(response.Request, AcerProtocol.Challenge, StringComparison.Ordinal);

    public static string CreateToken(
        string model,
        string nonce,
        int expireSeconds,
        DateTimeOffset now)
    {
        if (!IsValidModelName(model))
        {
            throw new ArgumentException(
                "System model name must be 1 to 256 non-control characters.",
                nameof(model));
        }

        if (!IsValidNonce(nonce))
        {
            throw new ArgumentException(
                "Challenge nonce must be 1 to 4096 non-control characters.",
                nameof(nonce));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expireSeconds);

        byte[] headerBytes = JsonSerializer.SerializeToUtf8Bytes(
            new AcerJwtHeader("HS256", "JWT"),
            AcerJsonContext.Relaxed.AcerJwtHeader);
        long issuedAt = now.ToUnixTimeSeconds();
        long expiresAt = issuedAt + expireSeconds;
        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(
            new AcerJwtPayload(issuedAt, expiresAt, nonce),
            AcerJsonContext.Relaxed.AcerJwtPayload);

        string headerSegment = Base64UrlEncode(headerBytes);
        string payloadSegment = Base64UrlEncode(payloadBytes);
        string signingInput = $"{headerSegment}.{payloadSegment}";
        byte[] signingInputBytes = Encoding.ASCII.GetBytes(signingInput);
        byte[] keyBytes = new byte[DerivedKeyLength];
        try
        {
            DeriveSigningKeyBytes(model, now, keyBytes);
            byte[] signatureBytes = HMACSHA256.HashData(keyBytes, signingInputBytes);
            string signatureSegment = Base64UrlEncode(signatureBytes);
            return $"{signingInput}.{signatureSegment}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    internal static string InvertAsciiCase(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return string.Create(value.Length, value, static (span, source) =>
        {
            for (int index = 0; index < source.Length; index++)
            {
                char ch = source[index];
                span[index] = ch switch
                {
                    >= 'a' and <= 'z' => (char)(ch - 32),
                    >= 'A' and <= 'Z' => (char)(ch + 32),
                    _ => ch
                };
            }
        });
    }

    internal static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static void DeriveSigningKeyBytes(string model, DateTimeOffset now, Span<byte> destination)
    {
        string inverted = InvertAsciiCase(model);
        string modelBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(inverted));
        int localFactor = (now.Hour + 21) * now.Day;
        string combined = string.Concat(
            modelBase64,
            localFactor.ToString(CultureInfo.InvariantCulture));
        string encodedInput = Convert.ToBase64String(Encoding.UTF8.GetBytes(combined));
        byte[] inputBytes = Encoding.UTF8.GetBytes(encodedInput);
        Span<byte> hash = stackalloc byte[32];
        Span<byte> digest = stackalloc byte[64];
        try
        {
            if (SHA256.HashData(inputBytes, hash) != 32)
            {
                throw new CryptographicException("Unexpected SHA-256 digest length.");
            }

            ReadOnlySpan<byte> hex = LowerHexDigits;
            for (int index = 0; index < hash.Length; index++)
            {
                digest[index * 2] = hex[hash[index] >> 4];
                digest[(index * 2) + 1] = hex[hash[index] & 0x0F];
            }

            digest.Slice(7, 15).CopyTo(destination);
            destination[15] = digest[63];
            destination[16] = digest[62];
            destination[17] = digest[61];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
            CryptographicOperations.ZeroMemory(hash);
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    private static string? ReadRegistryModelName()
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(
                RegistryHive.LocalMachine,
                RegistryView.Registry64);
            using RegistryKey? biosKey = baseKey.OpenSubKey(BiosRegistryPath);
            return biosKey?.GetValue(SystemProductNameValue) as string;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadWmiModelName()
    {
        try
        {
            using ManagementObjectSearcher searcher = new("SELECT Model FROM Win32_ComputerSystem");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementObject item in collection.Cast<ManagementObject>())
            {
                using (item)
                {
                    if (item["Model"]?.ToString() is string model && IsValidModelName(model))
                    {
                        return model;
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static bool ContainsControlCharacter(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            if (char.IsControl(value[index]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadPositiveInt32(JsonElement element, out int value)
    {
        value = 0;
        bool parsed = element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(
                element.GetString()?.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value),
            _ => false
        };
        return parsed && value > 0;
    }
}
