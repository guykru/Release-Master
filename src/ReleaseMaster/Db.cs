using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster;

/// <summary>Lokale SQLite-Datenbank. Ein Schreibzugriff zur Zeit, das genügt für diese Grösse.</summary>
public sealed class Db(string path)
{
    private readonly string _cs = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
    private readonly object _lock = new();

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    public void Init()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS releases(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, customer TEXT NOT NULL,
              version TEXT NOT NULL, status TEXT NOT NULL, planned TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS entries(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              category TEXT NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL,
              impact TEXT NOT NULL, reference TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, user TEXT NOT NULL,
              action TEXT NOT NULL, detail TEXT NOT NULL, hash TEXT NOT NULL);
            """);
    }

    private static void Bind(SqliteCommand cmd, object[] args)
    {
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue("$" + (char)('a' + i), args[i]);
    }

    public int Exec(string sql, params object[] args)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            Bind(cmd, args);
            return cmd.ExecuteNonQuery();
        }
    }

    public long Insert(string sql, params object[] args)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql + "; SELECT last_insert_rowid();";
            Bind(cmd, args);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object[] args)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            Bind(cmd, args);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    /// <summary>Hängt einen Audit-Eintrag an. Jeder Eintrag enthält den Hash des vorherigen.</summary>
    public void Audit(string user, string action, string detail)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var last = c.CreateCommand();
            last.Transaction = tx;
            last.CommandText = "SELECT hash FROM audit ORDER BY id DESC LIMIT 1";
            var prev = last.ExecuteScalar() as string ?? "";
            var ts = DateTime.UtcNow.ToString("o");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{ts}|{user}|{action}|{detail}")));
            using var ins = c.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO audit(ts, user, action, detail, hash) VALUES($a,$b,$c,$d,$e)";
            Bind(ins, [ts, user, action, detail, hash]);
            ins.ExecuteNonQuery();
            tx.Commit();
        }
    }
}
