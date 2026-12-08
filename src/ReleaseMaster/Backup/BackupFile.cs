using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ReleaseMaster.Backup;

/// <summary>Fehler beim Lesen oder Schreiben einer Sicherung. Die Meldung ist für Administratoren bestimmt.</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>
/// Hülle einer Sicherungsdatei. Ohne Passwort: Kopf und ZIP. Mit Passwort: AES-256-GCM in Blöcken zu 1 MiB.
/// Jeder Block trägt seine Nummer und das Kennzeichen «letzter Block» als zusätzliche Daten, damit Vertauschen,
/// Weglassen und Abschneiden auffallen.
/// </summary>
public static class BackupFile
{
    public const int BlockSize = 1024 * 1024;
    public const int MinPasswordLength = 12;
    public const int Iterations = 600_000;
    private static readonly byte[] Magic = "RMBK"u8.ToArray();
    private const byte Version = 1;
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16;
    private const int HeaderPlain = 6, HeaderEncrypted = HeaderPlain + SaltSize + 4 + NonceSize;

    public static void Write(Stream content, Stream output, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            output.Write([.. Magic, Version, 0]);
            content.CopyTo(output);
            return;
        }
        if (password.Length < MinPasswordLength)
            throw new BackupException($"Das Passwort für die Sicherung braucht mindestens {MinPasswordLength} Zeichen.");

        var header = new byte[HeaderEncrypted];
        Magic.CopyTo(header, 0);
        header[4] = Version;
        header[5] = 1;
        RandomNumberGenerator.Fill(header.AsSpan(HeaderPlain, SaltSize));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HeaderPlain + SaltSize), Iterations);
        RandomNumberGenerator.Fill(header.AsSpan(HeaderPlain + SaltSize + 4, NonceSize));
        output.Write(header);

        using var aes = new AesGcm(Key(password, header.AsSpan(HeaderPlain, SaltSize), Iterations), TagSize);
        var baseNonce = header.AsSpan(HeaderPlain + SaltSize + 4, NonceSize).ToArray();
        var current = new byte[BlockSize];
        var next = new byte[BlockSize];
        var currentLength = Fill(content, current);
        var cipher = new byte[BlockSize];
        var tag = new byte[TagSize];
        var length = new byte[4];
        for (long index = 0; ; index++)
        {
            var nextLength = currentLength == BlockSize ? Fill(content, next) : 0;
            var last = nextLength == 0;
            aes.Encrypt(Nonce(baseNonce, index), current.AsSpan(0, currentLength), cipher.AsSpan(0, currentLength), tag, Aad(header, index, last));
            BinaryPrimitives.WriteInt32LittleEndian(length, currentLength);
            output.Write(length);
            output.Write(cipher, 0, currentLength);
            output.Write(tag);
            if (last) return;
            (current, next) = (next, current);
            currentLength = nextLength;
        }
    }

    public static bool IsEncrypted(Stream input)
    {
        var start = input.Position;
        var head = new byte[HeaderPlain];
        var n = Fill(input, head);
        input.Position = start;
        CheckMagic(head, n);
        return head[5] == 1;
    }

    public static void Read(Stream input, Stream content, string? password)
    {
        var head = new byte[HeaderPlain];
        CheckMagic(head, Fill(input, head));
        if (head[5] == 0)
        {
            input.CopyTo(content);
            return;
        }
        if (head[5] != 1) throw new BackupException("Diese Sicherung stammt aus einer neueren Version von Release Master.");
        if (string.IsNullOrEmpty(password)) throw new BackupException("Diese Sicherung ist verschlüsselt. Bitte das Passwort angeben.");

        var header = new byte[HeaderEncrypted];
        head.CopyTo(header, 0);
        if (Fill(input, header.AsSpan(HeaderPlain)) != HeaderEncrypted - HeaderPlain) throw Damaged();
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(HeaderPlain + SaltSize));
        // Eine präparierte Datei soll den Dienst nicht mit Milliarden Runden beschäftigen.
        if (iterations is < 100_000 or > 10_000_000) throw Damaged();
        using var aes = new AesGcm(Key(password, header.AsSpan(HeaderPlain, SaltSize), iterations), TagSize);
        var baseNonce = header.AsSpan(HeaderPlain + SaltSize + 4, NonceSize).ToArray();

        var length = new byte[4];
        var cipher = new byte[BlockSize];
        var plain = new byte[BlockSize];
        var tag = new byte[TagSize];
        if (Fill(input, length) != 4) throw Damaged();
        for (long index = 0; ; index++)
        {
            var n = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (n is < 0 or > BlockSize) throw Damaged();
            if (Fill(input, cipher.AsSpan(0, n)) != n || Fill(input, tag) != TagSize) throw Damaged();
            // Ob ein weiterer Block folgt, zeigt erst die nächste Längenangabe.
            var more = Fill(input, length);
            if (more is > 0 and < 4) throw Damaged();
            var last = more == 0;
            try { aes.Decrypt(Nonce(baseNonce, index), cipher.AsSpan(0, n), tag, plain.AsSpan(0, n), Aad(header, index, last)); }
            catch (AuthenticationTagMismatchException)
            {
                throw index == 0
                    ? new BackupException("Das Passwort stimmt nicht, oder die Datei ist beschädigt.")
                    : Damaged();
            }
            content.Write(plain, 0, n);
            if (last) return;
        }
    }

    private static BackupException Damaged() => new("Die Sicherungsdatei ist beschädigt oder unvollständig.");

    private static void CheckMagic(byte[] head, int n)
    {
        if (n < HeaderPlain || !head.AsSpan(0, 4).SequenceEqual(Magic))
            throw new BackupException("Diese Datei ist keine Sicherung von Release Master.");
        if (head[4] != Version) throw new BackupException("Diese Sicherung stammt aus einer neueren Version von Release Master.");
    }

    private static byte[] Key(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Nonce(byte[] baseNonce, long index)
    {
        var nonce = (byte[])baseNonce.Clone();
        var counter = BinaryPrimitives.ReadInt64LittleEndian(nonce.AsSpan(4)) ^ index;
        BinaryPrimitives.WriteInt64LittleEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    private static byte[] Aad(byte[] header, long index, bool last)
    {
        var aad = new byte[header.Length + 9];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteInt64LittleEndian(aad.AsSpan(header.Length), index);
        aad[^1] = last ? (byte)1 : (byte)0;
        return aad;
    }

    private static int Fill(Stream s, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = s.Read(buffer[total..]);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static int Fill(Stream s, byte[] buffer) => Fill(s, buffer.AsSpan());
}
