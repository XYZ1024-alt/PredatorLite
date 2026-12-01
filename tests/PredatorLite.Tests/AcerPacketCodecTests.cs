using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerPacketCodecTests
{
    [Fact]
    public void EncodeAndDecodePlainPacketPreservesPayloadAndHeader()
    {
        const string json = "{\"Function\":\"OPERATING_MODE\"}";

        byte[] packet = AcerPacketCodec.Encode(20, json);

        Assert.Equal("ACER", Encoding.ASCII.GetString(packet, 0, 4));
        Assert.Equal((uint)20, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
        Assert.Equal(json, AcerPacketCodec.Decode(packet));
    }

    [Fact]
    public void EncodeAndDecodeEncryptedPacketRoundTrips()
    {
        byte[] key = Encoding.ASCII.GetBytes("A6052DC8A6E44210");
        const string json = "{\"Function\":\"GPU_MODE\",\"Parameter\":{\"mode\":2}}";

        byte[] packet = AcerPacketCodec.Encode(100, json, key);

        Assert.NotEqual(json, Encoding.UTF8.GetString(packet.AsSpan(8)));
        Assert.Equal(json, AcerPacketCodec.Decode(packet, key));
    }

    [Fact]
    public void PlainPacketPreservesNonAsciiUtf8()
    {
        const string json = "{\"label\":\"性能\"}";

        byte[] packet = AcerPacketCodec.Encode(20, json);

        Assert.Equal(json, AcerPacketCodec.Decode(packet));
    }

    [Fact]
    public void DecodeAcceptsPayloadWithoutAcerHeader()
    {
        byte[] payload = Encoding.UTF8.GetBytes("{\"result\":0}\0\0");

        Assert.Equal("{\"result\":0}", AcerPacketCodec.Decode(payload));
    }

    [Fact]
    public void InvalidAesKeyIsRejected()
    {
        Assert.Throws<CryptographicException>(() =>
            AcerPacketCodec.Encode(20, "{}", [1, 2, 3]));
        Assert.Throws<CryptographicException>(() =>
            AcerPacketCodec.Decode(new byte[24], [1, 2, 3]));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void EncodeAndDecodeEncryptedSupportsAllAesKeySizesAndLargePayloads(int keyLength)
    {
        byte[] key = Enumerable.Range(0, keyLength).Select(index => (byte)(index + 0x31)).ToArray();
        string[] payloads =
        [
            string.Empty,
            "{\"Function\":\"OPERATING_MODE\"}",
            $"{{\"label\":\"性能\",\"padding\":\"{new string('x', 2048)}\"}}"
        ];

        foreach (string payload in payloads)
        {
            byte[] packet = AcerPacketCodec.Encode(100, payload, key);
            Assert.Equal(0, (packet.Length - 8) % 16);
            Assert.Equal(payload, AcerPacketCodec.Decode(packet, key));
        }
    }

    [Fact]
    public void DecodeEncryptedTrimsTrailingZerosAndRejectsMalformedCiphertext()
    {
        byte[] key = Encoding.ASCII.GetBytes("A6052DC8A6E44210");
        byte[] packetWithNulls = AcerPacketCodec.Encode(20, "{\"result\":0}\0\0", key);

        Assert.Equal("{\"result\":0}", AcerPacketCodec.Decode(packetWithNulls, key));
        Assert.Throws<InvalidDataException>(() => AcerPacketCodec.Decode(ReadOnlySpan<byte>.Empty, key));
        Assert.Throws<CryptographicException>(() =>
            AcerPacketCodec.Decode(packetWithNulls.AsSpan(0, packetWithNulls.Length - 1), key));
    }

    [Fact]
    public void EncodeWithAesAndDecodeWithAesReuseSingleAesInstance()
    {
        byte[] key = Encoding.ASCII.GetBytes("A6052DC8A6E44210");
        using Aes aes = AcerPacketCodec.CreateAes(key);
        string largeJson = $"{{\"data\":\"{new string('z', 1024)}\"}}";

        byte[] smallPacket = AcerPacketCodec.EncodeWithAes(20, "{\"Function\":\"FAN_CONTROL\"}", aes);
        byte[] largePacket = AcerPacketCodec.EncodeWithAes(100, largeJson, aes);

        Assert.Equal("{\"Function\":\"FAN_CONTROL\"}", AcerPacketCodec.DecodeWithAes(smallPacket, aes));
        Assert.Equal(largeJson, AcerPacketCodec.DecodeWithAes(largePacket, aes));
    }
}
