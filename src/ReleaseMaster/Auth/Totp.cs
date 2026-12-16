using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace ReleaseMaster.Auth;

/// <summary>
/// Zwei-Faktor-Anmeldung für eigene Benutzer: Einmal-Codes aus einer Authenticator-App (TOTP nach RFC 6238: SHA-1,
/// 6 Ziffern, 30 Sekunden) und Wiederherstellungscodes für den Notfall. Der Schlüssel liegt verschlüsselt in der Spalte
/// users.totp_secret (Data Protection, an die Benutzer-ID gebunden); von den Wiederherstellungscodes nur Prüfwerte.
/// Jeder Code gilt nur einmal: users.totp_last hält den zuletzt verwendeten Zeitschritt.
/// </summary>
public static class Totp
{
    public const int Digits = 6, StepSeconds = 30, SecretBytes = 20, RecoveryCount = 10;
    private const string Purpose = "ReleaseMaster.Totp";
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    // Ohne leicht verwechselbare Zeichen (0/O, 1/I/L), damit sich Codes vom Papier abtippen lassen.
    private const string RecoveryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(SecretBytes));

    public static long Step(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>Code für einen Zeitschritt (RFC 4226, dynamische Kürzung).</summary>
    public static string Code(string secret, long step)
    {
        var counter = new byte[8];
        for (var i = 7; i >= 0; i--) { counter[i] = (byte)(step & 0xFF); step >>= 8; }
        var hash = HMACSHA1.HashData(FromBase32(secret), counter);
        var offset = hash[^1] & 0x0F;
        var bin = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    /// <summary>
    /// Zeitschritt, zu dem der Code passt (aktueller Schritt und je einer davor und danach, wegen ungenauer Uhren),
    /// oder null. Schritte bis und mit <paramref name="lastUsed"/> gelten nicht mehr: so lässt sich kein Code zweimal verwenden.
    /// </summary>
    public static long? Match(string secret, string code, DateTimeOffset now, long lastUsed)
    {
        code = new string(code.Where(char.IsDigit).ToArray());
        if (code.Length != Digits) return null;
        var current = Step(now);
        for (var s = current - 1; s <= current + 1; s++)
            if (s > lastUsed && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, s)), Encoding.ASCII.GetBytes(code)))
                return s;
        return null;
    }

    /// <summary>Adresse für den QR-Code der Authenticator-App.</summary>
    public static string Uri(string secret, string login, string issuer = "Release Master") =>
        $"otpauth://totp/{System.Uri.EscapeDataString(issuer + ":" + login)}?secret={secret}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";

    /// <summary>QR-Code als PNG (data:-Adresse), damit die Seite ohne fremden Dienst auskommt.</summary>
    public static string QrPng(string text)
    {
        using var gen = new QRCoder.QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(6);
        return "data:image/png;base64," + Convert.ToBase64String(png);
    }

    /// <summary>Schlüssel in Vierergruppen zum Abtippen, falls die App den QR-Code nicht lesen kann.</summary>
    public static string Grouped(string secret) => string.Join(' ', secret.Chunk(4).Select(c => new string(c)));

    // ---------- Wiederherstellungscodes ----------

    public static List<string> NewRecoveryCodes() => Enumerable.Range(0, RecoveryCount).Select(i =>
    {
        var chars = Enumerable.Range(0, 10).Select(j => RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)]).ToArray();
        return new string(chars, 0, 5) + "-" + new string(chars, 5, 5);
    }).ToList();

    /// <summary>Gross, ohne Trennzeichen und Leerzeichen. Zufällige 50 Bit je Code: SHA-256 als Prüfwert reicht.</summary>
    public static string Normalize(string code) => new string(code.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string HashRecovery(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(code))));

    public static bool LooksLikeRecovery(string code) => Normalize(code).Length == 10 && !Normalize(code).All(char.IsDigit);

    // ---------- Speicher ----------

    private static IDataProtector Protector(IDataProtectionProvider dp, long userId) => dp.CreateProtector(Purpose, "user:" + userId);

    public static string Protect(IDataProtectionProvider dp, long userId, string secret) => Protector(dp, userId).Protect(secret);

    /// <summary>Entschlüsselt den Schlüssel; null, wenn er auf diesem Server nicht lesbar ist (z. B. nach einer Wiederherstellung anderswo).</summary>
    public static string? Unprotect(IDataProtectionProvider dp, long userId, string stored)
    {
        if (stored.Length == 0) return null;
        try { return Protector(dp, userId).Unprotect(stored); }
        catch (CryptographicException) { return null; }
    }

    public sealed record State(long UserId, string Secret, string Pending, long Last, string Recovery)
    {
        public bool Enabled => Secret.Length > 0;
        public string[] RecoveryHashes => Recovery.Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    public static State? Load(Db db, string login) =>
        db.Query("SELECT id, totp_secret, totp_pending, totp_last, totp_recovery FROM users WHERE login=$a",
            r => new State(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4)), login).FirstOrDefault();

    public static bool Enabled(Db db, string login) => Load(db, login) is { Enabled: true };

    /// <summary>Schaltet die Zwei-Faktor-Anmeldung aus (Benutzer, Administrator oder Notfallzugang).</summary>
    public static void Clear(Db.Tx tx, long userId) =>
        tx.Exec("UPDATE users SET totp_secret='', totp_pending='', totp_last=0, totp_recovery='' WHERE id=$a", userId);

    /// <summary>Ergebnis einer Code-Prüfung bei der Anmeldung.</summary>
    public enum Check { Ok, Wrong, Unreadable }

    /// <summary>
    /// Prüft einen Code und verbraucht ihn in derselben Transaktion: Zeitschritt nur, wenn er neuer ist als der zuletzt
    /// verwendete; Wiederherstellungscode nur, wenn er noch in der Liste steht. Zwei gleichzeitige Anmeldungen mit demselben
    /// Code ergeben so nie zwei Sitzungen.
    /// </summary>
    public static (Check Result, bool Recovery, int RecoveryLeft) Verify(Db db, IDataProtectionProvider dp, string login, string code)
    {
        var s = Load(db, login);
        if (s is not { Enabled: true }) return (Check.Wrong, false, 0);
        if (LooksLikeRecovery(code))
        {
            var hash = HashRecovery(code);
            var left = -1;
            var ok = db.Write(tx =>
            {
                var now = tx.Read("SELECT totp_recovery FROM users WHERE id=$a", r => r.GetString(0), s.UserId).Single();
                var list = now.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
                var i = list.FindIndex(h => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(h), Encoding.ASCII.GetBytes(hash)));
                if (i < 0) return false;
                list.RemoveAt(i);
                if (tx.Exec("UPDATE users SET totp_recovery=$a WHERE id=$b AND totp_recovery=$c", string.Join(',', list), s.UserId, now) != 1) return false;
                left = list.Count;
                return true;
            });
            return ok ? (Check.Ok, true, left) : (Check.Wrong, true, 0);
        }
        var secret = Unprotect(dp, s.UserId, s.Secret);
        if (secret is null) return (Check.Unreadable, false, 0);
        if (Match(secret, code, AppClock.UtcNow, s.Last) is not { } step) return (Check.Wrong, false, 0);
        var used = db.Write(tx => tx.Exec("UPDATE users SET totp_last=$a WHERE id=$b AND totp_last<$a", step, s.UserId) == 1);
        return used ? (Check.Ok, false, s.RecoveryHashes.Length) : (Check.Wrong, false, 0);
    }

    // ---------- Base32 (RFC 4648, ohne Auffüllzeichen) ----------

    public static string Base32(byte[] data)
    {
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5) { sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            var v = Base32Alphabet.IndexOf(c);
            if (v < 0) continue;
            buffer = (buffer << 5) | v; bits += 5;
            if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; buffer &= (1 << bits) - 1; }
        }
        return bytes.ToArray();
    }
}
