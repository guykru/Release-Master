namespace ReleaseMaster.Auth;

public sealed record User(long Id, string Login, string Display, string Roles, string PendingRoles, string PendingBy,
    string PasswordHash, bool Active)
{
    public const string Columns = "id, login, display, roles, pending_roles, pending_by, password_hash, active";

    public static User Read(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2),
        r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt64(7) == 1);
}

public static class Users
{
    public static User? Find(Db db, string login) =>
        db.Query($"SELECT {User.Columns} FROM users WHERE login=$a", User.Read, login).FirstOrDefault();

    public static User? Get(Db db, long id) =>
        db.Query($"SELECT {User.Columns} FROM users WHERE id=$a", User.Read, id).FirstOrDefault();

    public static bool Any(Db db) => db.Query("SELECT 1 FROM users LIMIT 1", r => 1).Count > 0;
}
