using System.Globalization;
using System.Text;
using System.Text.Json;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerAgentAuthTests
{
    [Fact]
    public void CreateTokenMatchesGoldenVector1()
    {
        DateTimeOffset now = new(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3));

        string token = AcerAgentAuth.CreateToken(
            "Synthetic PHN16-TEST",
            "fixture-nonce-001",
            120,
            now);

        Assert.Equal(
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpYXQiOjE4OTQ3MDUzODIsImV4cCI6MTg5NDcwNTUwMiwibm9uY2UiOiJmaXh0dXJlLW5vbmNlLTAwMSJ9.Y7zmAo4JDT1d1ME1aP57INAKhbYWAfqsLr-V4PJtyy4",
            token);
    }

    [Fact]
    public void CreateTokenMatchesGoldenVector2PreservingWhitespaceAndLocalDate()
    {
        DateTimeOffset localNow = new(2030, 1, 1, 0, 1, 0, TimeSpan.FromHours(14));

        string token = AcerAgentAuth.CreateToken(
            " Acer Synthetic X ",
            "fixture-local-date",
            45,
            localNow);

        Assert.Equal(
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpYXQiOjE4OTM0MDU2NjAsImV4cCI6MTg5MzQwNTcwNSwibm9uY2UiOiJmaXh0dXJlLWxvY2FsLWRhdGUifQ.wn302Gru6z5uhYDQ3PhU1LN5HwBZSL5SmmXYJOLdT_c",
            token);

        // Converting to UTC shifts wall-clock date to 2029-12-31T10:01Z, which must change the signature.
        string utcToken = AcerAgentAuth.CreateToken(
            " Acer Synthetic X ",
            "fixture-local-date",
            45,
            localNow.ToUniversalTime());
        Assert.NotEqual(token, utcToken);

        // Trimming leading/trailing whitespace must also change the signature.
        string trimmedModelToken = AcerAgentAuth.CreateToken(
            "Acer Synthetic X",
            "fixture-local-date",
            45,
            localNow);
        Assert.NotEqual(token, trimmedModelToken);
    }

    [Fact]
    public void InvertAsciiCaseInvertsOnlyAsciiLetters()
    {
        string inverted = AcerAgentAuth.InvertAsciiCase(" Predator PHN16-71_v1.20! ");

        Assert.Equal(" pREDATOR phn16-71_V1.20! ", inverted);
    }

    [Fact]
    public void CreateTokenDoesNotEscapePlusOrSlashInNoncePayload()
    {
        DateTimeOffset now = new(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3));
        const string nonce = "a+b/c=d";

        string token = AcerAgentAuth.CreateToken("Synthetic PHN16-TEST", nonce, 60, now);
        string[] parts = token.Split('.');

        Assert.Equal(3, parts.Length);
        string payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        Assert.Contains("\"nonce\":\"a+b/c=d\"", payloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u002B", payloadJson, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Predator\nPHN16")]
    [InlineData("Predator\0PHN16")]
    [InlineData("Predator\tPHN16")]
    public void CreateTokenRejectsInvalidModelNames(string invalidModel)
    {
        DateTimeOffset now = new(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3));

        Assert.Throws<ArgumentException>(() =>
            AcerAgentAuth.CreateToken(invalidModel, "valid-nonce", 120, now));
    }

    [Fact]
    public void CreateTokenRejectsOverlongModelAndNonceAndNonPositiveExpire()
    {
        DateTimeOffset now = new(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3));
        string overlongModel = new('A', AcerAgentAuth.MaxModelLength + 1);
        string overlongNonce = new('N', AcerAgentAuth.MaxNonceLength + 1);

        Assert.Throws<ArgumentException>(() =>
            AcerAgentAuth.CreateToken(overlongModel, "valid-nonce", 120, now));
        Assert.Throws<ArgumentException>(() =>
            AcerAgentAuth.CreateToken("Synthetic PHN16-TEST", overlongNonce, 120, now));
        Assert.Throws<ArgumentException>(() =>
            AcerAgentAuth.CreateToken("Synthetic PHN16-TEST", "bad\rnonce", 120, now));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AcerAgentAuth.CreateToken("Synthetic PHN16-TEST", "valid-nonce", 0, now));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AcerAgentAuth.CreateToken("Synthetic PHN16-TEST", "valid-nonce", -10, now));
    }

    [Theory]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"abc-123","Expire":120}""", "abc-123", 120)]
    [InlineData("""{"request":"Request_Challenge","result":0,"Nonce":"xyz+456/=","Expire":"45"}""", "xyz+456/=", 45)]
    public void TryParseChallengeResponseAcceptsTopLevelNonceAndExpire(
        string raw,
        string expectedNonce,
        int expectedExpire)
    {
        AcerResponse response = new(0, AcerProtocol.RequestChallenge, null, raw);

        Assert.True(AcerAgentAuth.TryParseChallengeResponse(response, out AcerAgentChallenge? challenge));
        Assert.NotNull(challenge);
        Assert.Equal(expectedNonce, challenge.Nonce);
        Assert.Equal(expectedExpire, challenge.ExpireSeconds);
    }

    [Theory]
    [InlineData("""{"request":"Request_Challenge","result":"0","data":{"Nonce":"nested","Expire":120}}""")]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"","Expire":120}""")]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"bad\nnonce","Expire":120}""")]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"abc","Expire":0}""")]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"abc","Expire":-5}""")]
    [InlineData("""{"request":"Request_Challenge","result":"0","Nonce":"abc"}""")]
    [InlineData("""{"request":"Request_Challenge","result":"1","Nonce":"abc","Expire":120}""")]
    public void TryParseChallengeResponseRejectsInvalidPayloads(string raw)
    {
        using JsonDocument doc = JsonDocument.Parse(raw);
        int result = doc.RootElement.TryGetProperty("result", out JsonElement resultProp) &&
            resultProp.ValueKind == JsonValueKind.String &&
            int.TryParse(
                resultProp.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsed)
                ? parsed
                : 0;
        AcerResponse response = new(result, AcerProtocol.RequestChallenge, null, raw);

        Assert.False(AcerAgentAuth.TryParseChallengeResponse(response, out AcerAgentChallenge? challenge));
        Assert.Null(challenge);
    }

    [Fact]
    public void IsValidChallengeAckRequiresExactChallengeRequestAndSuccess()
    {
        Assert.True(AcerAgentAuth.IsValidChallengeAck(
            new AcerResponse(0, "Challenge", null, """{"request":"Challenge","result":"0"}""")));
        Assert.False(AcerAgentAuth.IsValidChallengeAck(
            new AcerResponse(0, "challenge", null, """{"request":"challenge","result":"0"}""")));
        Assert.False(AcerAgentAuth.IsValidChallengeAck(
            new AcerResponse(5, "Challenge", null, """{"request":"Challenge","result":"5"}""")));
        Assert.False(AcerAgentAuth.IsValidChallengeAck(
            new AcerResponse(0, "Request_Challenge", null, """{"request":"Request_Challenge","result":"0"}""")));
    }

    [Fact]
    public void AcerAesConfigResolveFollowsHklmAndHkcuPrecedenceRules()
    {
        const string hklmKey = "1111222233334444";
        const string hkcuKey = "AAAABBBBCCCCDDDD";

        // Rule 1: HKLM SupportAES == 0 forces plaintext even when both keys exist.
        AcerAesConfig forcedPlaintext = AcerAesConfig.Resolve(
            agentServiceSupportAes: 0,
            agentServiceAesKey: hklmKey,
            xSenseAesKey: hkcuKey,
            agentServiceRegistryView: "Registry64");
        Assert.False(forcedPlaintext.UseAes);
        Assert.Null(forcedPlaintext.GetAesKeyCopy());
        Assert.Equal(0, forcedPlaintext.AgentServiceMetadata.SupportAes);
        Assert.True(forcedPlaintext.AgentServiceMetadata.AesKeyExists);
        Assert.Equal(16, forcedPlaintext.AgentServiceMetadata.AesKeyLength);

        // Rule 2a: HKLM SupportAES != 0 prefers HKLM AESkey over HKCU.
        AcerAesConfig hklmAes = AcerAesConfig.Resolve(
            agentServiceSupportAes: 1,
            agentServiceAesKey: hklmKey,
            xSenseAesKey: hkcuKey,
            agentServiceRegistryView: "Registry64");
        Assert.True(hklmAes.UseAes);
        Assert.Equal(Encoding.ASCII.GetBytes(hklmKey), hklmAes.GetAesKeyCopy());
        Assert.DoesNotContain(hklmKey, hklmAes.ToString(), StringComparison.Ordinal);

        // Rule 2b: HKLM SupportAES != 0 falls back to HKCU when HKLM key is absent.
        AcerAesConfig hklmFallback = AcerAesConfig.Resolve(
            agentServiceSupportAes: 1,
            agentServiceAesKey: null,
            xSenseAesKey: hkcuKey,
            agentServiceRegistryView: "Registry32");
        Assert.True(hklmFallback.UseAes);
        Assert.Equal(Encoding.ASCII.GetBytes(hkcuKey), hklmFallback.GetAesKeyCopy());
        Assert.Equal("Registry32", hklmFallback.AgentServiceMetadata.RegistryView);

        // Rule 2c: HKLM SupportAES != 0 without any valid key falls back to plaintext.
        AcerAesConfig missingKeys = AcerAesConfig.Resolve(
            agentServiceSupportAes: 1,
            agentServiceAesKey: "short",
            xSenseAesKey: null,
            agentServiceRegistryView: "Registry64");
        Assert.False(missingKeys.UseAes);
        Assert.Null(missingKeys.GetAesKeyCopy());

        // Rule 3a: HKLM SupportAES absent preserves legacy HKCU XSense AESkey.
        AcerAesConfig legacyHkcu = AcerAesConfig.Resolve(
            agentServiceSupportAes: null,
            agentServiceAesKey: null,
            xSenseAesKey: hkcuKey);
        Assert.True(legacyHkcu.UseAes);
        Assert.Equal(Encoding.ASCII.GetBytes(hkcuKey), legacyHkcu.GetAesKeyCopy());
        Assert.Equal(AgentServiceAesMetadata.Absent, legacyHkcu.AgentServiceMetadata);
        Assert.True(legacyHkcu.XSenseMetadata.Exists);
        Assert.Equal(16, legacyHkcu.XSenseMetadata.CharacterLength);

        // Rule 3b: Neither HKLM nor HKCU present -> plaintext.
        AcerAesConfig absent = AcerAesConfig.Resolve(
            agentServiceSupportAes: null,
            agentServiceAesKey: null,
            xSenseAesKey: null);
        Assert.False(absent.UseAes);
        Assert.Null(absent.GetAesKeyCopy());
        Assert.Equal(RegistryValueMetadata.Absent, absent.XSenseMetadata);
    }

    [Fact]
    public void AcerAesConfigTryParseSupportAesHandlesNumericRegistryTypes()
    {
        Assert.True(AcerAesConfig.TryParseSupportAes(0, out int zero));
        Assert.Equal(0, zero);
        Assert.True(AcerAesConfig.TryParseSupportAes(1, out int one));
        Assert.Equal(1, one);
        Assert.True(AcerAesConfig.TryParseSupportAes(2L, out int two));
        Assert.Equal(2, two);
        Assert.True(AcerAesConfig.TryParseSupportAes(" 1 ", out int parsedString));
        Assert.Equal(1, parsedString);
        Assert.False(AcerAesConfig.TryParseSupportAes("not-a-number", out _));
        Assert.False(AcerAesConfig.TryParseSupportAes(null, out _));
    }

    private static byte[] Base64UrlDecode(string segment)
    {
        string padded = segment.Replace('-', '+').Replace('_', '/');
        int remainder = padded.Length % 4;
        if (remainder == 2)
        {
            padded += "==";
        }
        else if (remainder == 3)
        {
            padded += "=";
        }

        return Convert.FromBase64String(padded);
    }
}
