using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PredatorLite.Platform.Windows.Acer;

public static class AcerPacketCodec
{
    private const int StackAllocThreshold = 512;

    private static ReadOnlySpan<byte> Magic => "ACER"u8;

    public static byte[] Encode(uint packetId, string json, byte[]? aesKey = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (aesKey is null)
        {
            return EncodeWithAes(packetId, json, aes: null);
        }

        using Aes aes = CreateAes(aesKey);
        return EncodeWithAes(packetId, json, aes);
    }

    public static string Decode(ReadOnlySpan<byte> packet, byte[]? aesKey = null)
    {
        if (packet.IsEmpty)
        {
            throw new InvalidDataException("AcerService returned an empty response.");
        }

        if (aesKey is null)
        {
            return DecodeWithAes(packet, aes: null);
        }

        using Aes aes = CreateAes(aesKey);
        return DecodeWithAes(packet, aes);
    }

    internal static byte[] EncodeWithAes(uint packetId, string json, Aes? aes)
    {
        ArgumentNullException.ThrowIfNull(json);
        int utf8Length = Encoding.UTF8.GetByteCount(json);
        if (aes is null)
        {
            byte[] plainPacket = new byte[8 + utf8Length];
            WriteHeader(plainPacket, packetId);
            Encoding.UTF8.GetBytes(json.AsSpan(), plainPacket.AsSpan(8));
            return plainPacket;
        }

        int ciphertextLength = aes.GetCiphertextLengthEcb(utf8Length, PaddingMode.PKCS7);
        byte[] encryptedPacket = new byte[8 + ciphertextLength];
        WriteHeader(encryptedPacket, packetId);

        byte[]? rented = utf8Length > StackAllocThreshold
            ? ArrayPool<byte>.Shared.Rent(utf8Length)
            : null;
        Span<byte> plaintext = rented is null
            ? stackalloc byte[utf8Length]
            : rented.AsSpan(0, utf8Length);
        try
        {
            Encoding.UTF8.GetBytes(json.AsSpan(), plaintext);
            if (!aes.TryEncryptEcb(
                    plaintext,
                    encryptedPacket.AsSpan(8),
                    PaddingMode.PKCS7,
                    out int bytesWritten) ||
                bytesWritten != ciphertextLength)
            {
                throw new CryptographicException("AcerService AES encryption failed.");
            }

            return encryptedPacket;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    internal static string DecodeWithAes(ReadOnlySpan<byte> packet, Aes? aes)
    {
        if (packet.IsEmpty)
        {
            throw new InvalidDataException("AcerService returned an empty response.");
        }

        ReadOnlySpan<byte> payload = packet[GetPayloadOffset(packet)..];
        if (aes is null)
        {
            return Encoding.UTF8.GetString(TrimTrailingZeros(payload));
        }

        if (payload.IsEmpty || payload.Length % 16 != 0)
        {
            throw new CryptographicException("AcerService AES payload length is invalid.");
        }

        byte[]? rented = payload.Length > StackAllocThreshold
            ? ArrayPool<byte>.Shared.Rent(payload.Length)
            : null;
        Span<byte> plaintext = rented is null
            ? stackalloc byte[payload.Length]
            : rented.AsSpan(0, payload.Length);
        try
        {
            if (!aes.TryDecryptEcb(
                    payload,
                    plaintext,
                    PaddingMode.PKCS7,
                    out int bytesWritten))
            {
                throw new CryptographicException("AcerService AES decryption failed.");
            }

            return Encoding.UTF8.GetString(TrimTrailingZeros(plaintext[..bytesWritten]));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    internal static Aes CreateAes(byte[] key)
    {
        if (key.Length is not (16 or 24 or 32))
        {
            throw new CryptographicException("AcerService AES key length is invalid.");
        }

        Aes aes = Aes.Create();
        try
        {
            aes.Key = key;
            return aes;
        }
        catch
        {
            aes.Dispose();
            throw;
        }
    }

    internal static int GetPayloadOffset(ReadOnlySpan<byte> packet) =>
        packet.Length >= 8 && packet[..4].SequenceEqual(Magic) ? 8 : 0;

    private static void WriteHeader(Span<byte> packet, uint packetId)
    {
        Magic.CopyTo(packet);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.Slice(4, 4), packetId);
    }

    private static ReadOnlySpan<byte> TrimTrailingZeros(ReadOnlySpan<byte> value)
    {
        while (!value.IsEmpty && value[^1] == 0)
        {
            value = value[..^1];
        }

        return value;
    }
}
