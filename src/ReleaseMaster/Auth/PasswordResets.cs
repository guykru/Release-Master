using System.Security.Cryptography;

namespace ReleaseMaster.Auth;

/// <summary>
/// «Passwort vergessen» für eigene Benutzer. Zwei Wege:
/// <list type="bullet">
/// <item>Antrag an die Administratoren (immer): Eine administrierende Person prüft, ob es wirklich die Person ist (Rückruf,
/// persönlich), und erstellt einen Einmal-Code, den sie mündlich weitergibt. Bei Administratoren und Freigebern braucht der
/// Code zusätzlich das OK einer zweiten administrierenden Person (Vier-Augen-Prinzip wie beim Passwort setzen).</item>
/// <item>Link per Mail (nur wenn eingeschaltet): Konten mit hinterlegter Mailadresse bekommen einen Link, der 30 Minuten gilt.
/// Nie für Administratoren und Freigeber: Wer deren Postfach liest, hätte sonst das Konto.</item>
/// </list>
/// Gespeichert wird nur der Prüfwert des Codes. Der Code gilt einmal, 30 Minuten, höchstens 5 Fehlversuche.
/// </summary>
public static class PasswordResets
{
    public const string KindAdmin = "admin", KindMail = "mail";
    public const string Open = "offen", AwaitingConfirm = "bestaetigen", Active = "aktiv", Done = "erledigt", Rejected = "abgelehnt", Expired = "verfallen";
    public static readonly string[] Pending = [Open, AwaitingConfirm, Active];

    /// <summary>Einstellung für den Link per Mail: «an» oder «aus» (Vorgabe).</summary>
    public const string MailSetting = "Auth:ResetByMail";

    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30), RequestLifetime = TimeSpan.FromHours(24);
    public const int MaxTries = 5;

    /// <summary>Ohne leicht verwechselbare Zeichen (0/O, 1/I/L), damit sich der Code am Telefon sicher durchgeben lässt.</summary>
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public sealed record Reset(long Id, long UserId, string Kind, string State, string CreatedAt, string Origin, string CodeHash,
        string CodeBy, string CodeAt, string ConfirmedBy, string ExpiresAt, long Tries)
    {
        public const string Columns = "id, user_id, kind, state, created_at, origin, code_hash, code_by, code_at, confirmed_by, expires_at, tries";

        public static Reset Read(System.Data.Common.DbDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetInt64(11));
    }

    /// <summary>Einmal-Code für die mündliche Weitergabe: 8 Zeichen, als XXXX-XXXX angezeigt (rund 40 Bit).</summary>
    public static string NewCode()
    {
        var chars = new char[8];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars, 0, 4) + "-" + new string(chars, 4, 4);
    }

    /// <summary>Code aus der Eingabe so, wie er geprüft wird: Gross/klein, Leerzeichen, Bindestriche und unsichtbare Zeichen
    /// (aus Chat oder Mail kopiert) spielen keine Rolle. Es zählen nur Buchstaben A–Z und Ziffern.</summary>
    public static string NormalizeCode(string code) =>
        new string(code.ToUpperInvariant().Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9').ToArray());

    public static string Now() => DateTime.UtcNow.ToString("o");

    public static bool IsPast(string isoUtc) =>
        DateTime.TryParse(isoUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t.ToUniversalTime() <= DateTime.UtcNow;

    /// <summary>Abgelaufene Anträge und Codes schliessen. Läuft vor jedem Lesen und Schreiben, braucht keinen Hintergrunddienst.</summary>
    public static void ExpireOld(Db.Tx tx)
    {
        var rows = tx.Read($"SELECT {Reset.Columns} FROM password_resets WHERE state IN ($a,$b,$c)", Reset.Read, Open, AwaitingConfirm, Active);
        foreach (var r in rows)
        {
            var until = r.State == Active ? r.ExpiresAt : DateTime.Parse(r.CreatedAt, null, System.Globalization.DateTimeStyles.RoundtripKind).Add(RequestLifetime).ToString("o");
            if (!IsPast(until)) continue;
            tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by='System' WHERE id=$c", Expired, Now(), r.Id);
        }
    }

    public static Reset? PendingFor(Db.Tx tx, long userId) =>
        tx.Read($"SELECT {Reset.Columns} FROM password_resets WHERE user_id=$a AND state IN ($b,$c,$d) ORDER BY id DESC", Reset.Read,
            userId, Open, AwaitingConfirm, Active).FirstOrDefault();

    public static Reset? Get(Db.Tx tx, long id) =>
        tx.Read($"SELECT {Reset.Columns} FROM password_resets WHERE id=$a", Reset.Read, id).FirstOrDefault();

    /// <summary>Einfache Prüfung einer Mailadresse: genau ein @, Teile davor und danach, kein Leer- oder Steuerzeichen.</summary>
    public static bool ValidEmail(string email) =>
        email.Length is > 2 and <= Limits.Name && email.Count(c => c == '@') == 1 && email.IndexOf('@') is > 0 and var at && at < email.Length - 1
        && email[(at + 1)..].Contains('.') && !email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ',' or ';' or '<' or '>' or '"');
}
