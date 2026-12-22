namespace ReleaseMaster.Auth;

public sealed record User(long Id, string Login, string Display, string Roles, string PendingRoles, string PendingBy,
    string PasswordHash, bool Active, string SessionStamp = "", string PendingChange = "", string PendingChangeBy = "", string PendingHash = "", string PasswordBy = "")
{
    public const string Columns = "id, login, display, roles, pending_roles, pending_by, password_hash, active, session_stamp, pending_change, pending_change_by, pending_hash, password_by";

    /// <summary>
    /// Das Passwort hat eine andere Person gesetzt (Startpasswort beim Anlegen, Zurücksetzen durch Administratoren): Sie
    /// kennt es. Bei der nächsten Anmeldung muss die Person deshalb ein eigenes wählen, vorher gibt es keine Sitzung.
    /// </summary>
    public bool MustChangePassword => PasswordBy.Length > 0;

    public static User Read(System.Data.Common.DbDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2),
        r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt64(7) == 1, r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12));
}

/// <summary>Heikle Änderungen an einer administrierenden Person. Sie gelten erst, wenn eine zweite Person bestätigt.</summary>
public static class PendingChanges
{
    public const string Deactivate = "Sperren", RemoveAdmin = "Administratorrolle entziehen", Password = "Passwort zurücksetzen",
        Reactivate = "Wieder aktivieren", Totp = "Zwei-Faktor zurücksetzen";
}

public static class Users
{
    public static User? Find(Db db, string login) =>
        db.Query($"SELECT {User.Columns} FROM users WHERE login=$a", User.Read, login).FirstOrDefault();

    public static User? Get(Db db, long id) =>
        db.Query($"SELECT {User.Columns} FROM users WHERE id=$a", User.Read, id).FirstOrDefault();

    public static bool Any(Db db) => db.Query("SELECT 1 FROM users LIMIT 1", r => 1).Count > 0;

    /// <summary>Macht den Link des Kalender-Abos ungültig. Bei Passwort- und Zwei-Faktor-Massnahmen: Ein geleakter Link
    /// soll nicht weiter alle Termine liefern, wenn das Konto gerade abgesichert wird. (Normales Abmelden lässt ihn stehen.)</summary>
    public static void EndFeeds(Db.Tx tx, long id) =>
        tx.Exec("UPDATE assistant_tip_prefs SET value='' WHERE user_id=$a AND key=$b", id, ReleaseMaster.Api.CalendarFeedApi.PrefKey);

    /// <summary>Beendet alle Sitzungen dieses Benutzers: Cookies mit dem alten Stempel gelten nicht mehr.</summary>
    public static string EndSessions(Db.Tx tx, long id)
    {
        var stamp = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        tx.Exec("UPDATE users SET session_stamp=$a WHERE id=$b", stamp, id);
        return stamp;
    }
}
