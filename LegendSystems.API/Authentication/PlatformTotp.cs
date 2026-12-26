using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LegendSystems.API.Authentication;

internal sealed class PlatformTotp(byte[] key)
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public byte[] Protect(ulong user, byte[] secret)
    {
        var envelope = new byte[12 + 16 + secret.Length];
        RandomNumberGenerator.Fill(envelope.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(envelope.AsSpan(0, 12), secret, envelope.AsSpan(28), envelope.AsSpan(12, 16), AssociatedData(user));
        return envelope;
    }

    public byte[] Unprotect(ulong user, byte[] envelope)
    {
        if (envelope.Length != 48) throw new CryptographicException("Invalid authenticator data.");
        var secret = new byte[20];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), secret, AssociatedData(user));
        return secret;
    }

    private static byte[] AssociatedData(ulong user) =>
        Encoding.ASCII.GetBytes(FormattableString.Invariant($"backoffice/platform-totp/v1/{user}"));

    internal static long? Match(byte[] secret, string? code, DateTimeOffset now, long last)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit)) return null;
        var candidate = Encoding.ASCII.GetBytes(code);
        var step = now.ToUnixTimeSeconds() / 30;
        for (var counter = step - 1; counter <= step + 1; counter++)
        {
            if (counter <= last || counter < 0) continue;
            if (CryptographicOperations.FixedTimeEquals(candidate, Encoding.ASCII.GetBytes(Code(secret, counter)))) return counter;
        }
        return null;
    }

    internal static string Code(byte[] secret, long counter)
    {
        Span<byte> number = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(number, counter);
        var mac = HMACSHA1.HashData(secret, number);
        int offset = mac[^1] & 15;
        var code = BinaryPrimitives.ReadUInt32BigEndian(mac.AsSpan(offset, 4)) & 0x7fffffff;
        return (code % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    internal static string Base32(byte[] bytes)
    {
        var text = new StringBuilder();
        int bits = 0, buffer = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                text.Append(Alphabet[(buffer >> bits) & 31]);
            }
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }
}

internal interface IPlatformEnrollmentDelivery
{
    void QueueEnrollment(string address, string credential, DateTime expiresAt);
}
