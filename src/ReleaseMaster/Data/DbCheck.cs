using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;

namespace ReleaseMaster.Data;

/// <summary>Ein Schritt der Verbindungsprüfung. <c>Hint</c> sagt, was zu tun ist, wenn er scheitert.</summary>
public sealed record DbCheckStep(string Name, bool Ok, string Detail, string Hint = "", bool Warning = false);

/// <summary>
/// Prüft die Verbindung zu SQL Server Schritt für Schritt: Name, Port, Anmeldung mit Verschlüsselung, Datenbank, Rechte.
/// Jeder Fehler wird in Klartext erklärt, mit dem, was der DB-Admin tun muss. Bricht nach dem ersten Fehler ab.
/// </summary>
public static class DbCheck
{
    public static List<DbCheckStep> Run(DbSettings s, TimeSpan? timeout = null, bool networkOnly = false)
    {
        var steps = new List<DbCheckStep>();
        if (s.Kind != DbKind.SqlServer)
        {
            steps.Add(new("Datenbank", true, s.Describe()));
            return steps;
        }
        var wait = timeout ?? TimeSpan.FromSeconds(10);
        string host;
        int? port;
        if (s.ConnectionString.Length > 0)
        {
            var b = new SqlConnectionStringBuilder(s.ConnectionString);
            (host, port) = SplitServer(b.DataSource);
        }
        else (host, port) = SplitServer(s.Server);

        // 1. Name
        IPAddress[] addresses;
        try
        {
            addresses = host is "localhost" or "(local)" or "." ? [IPAddress.Loopback] : Dns.GetHostAddresses(host);
            steps.Add(new("Name", true, $"{host} → {string.Join(", ", addresses.Take(3).Select(a => a.ToString()))}"));
        }
        catch (SocketException e)
        {
            steps.Add(new("Name", false, $"{host} ist nicht auflösbar ({e.SocketErrorCode}).", "DNS-Namen prüfen (vollständiger Name, z. B. sqlhost.bank.local)."));
            return steps;
        }

        // 2. Port (bei benannter Instanz ohne Port fragt SqlClient den SQL Browser über UDP 1434)
        if (port is { } p)
        {
            using var tcp = new TcpClient();
            try
            {
                var task = tcp.ConnectAsync(addresses[0], p);
                if (!task.Wait(wait)) throw new TimeoutException();
                steps.Add(new("Port", true, $"TCP {p} erreichbar"));
            }
            catch (Exception e) when (e is AggregateException or SocketException or TimeoutException)
            {
                steps.Add(new("Port", false, $"TCP {p} auf {host} antwortet nicht.",
                    $"Firewall zwischen diesem Server und dem SQL Server für TCP {p} öffnen; prüfen, ob SQL Server auf diesem Port hört (SQL Server Configuration Manager › TCP/IP)."));
                return steps;
            }
        }
        else steps.Add(new("Port", true, "benannte Instanz ohne Port: SQL Browser (UDP 1434) nennt den Port", Warning: true,
            Hint: "Empfohlen: festen Port für die Instanz setzen und als sqlhost\\INSTANZ,Port angeben."));

        if (networkOnly)
        {
            steps.Add(new("Anmeldung", true, "wird beim Start des Dienstes mit dessen Konto geprüft", Warning: true,
                Hint: "Nach dem Start Ereignisprotokoll (Quelle ReleaseMaster) oder /api/health ansehen; als Dienstkonto prüfen: ReleaseMaster.exe db-test."));
            return steps;
        }

        // 3. Anmeldung mit Verschlüsselung und Zertifikat
        SqlConnection c;
        try
        {
            c = new SqlConnection(s.SqlServerConnectionString(pooling: false));
            c.Open();
        }
        catch (SqlException e)
        {
            var (what, hint) = Explain(e, s);
            steps.Add(new(what, false, e.Message, hint));
            return steps;
        }
        using (c)
        {
            var who = Scalar(c, "SELECT SUSER_SNAME()") as string ?? "";
            // CONNECTIONPROPERTY braucht kein Recht auf Serverzustand (sys.dm_exec_connections schon).
            var scheme = Scalar(c, "SELECT CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(40))") as string ?? "";
            var encrypted = Scalar(c, "SELECT CAST(CONNECTIONPROPERTY('encrypt_option') AS nvarchar(10))") as string ?? "";
            steps.Add(new("Zertifikat", true,
                s.TrustServerCertificate ? "verschlüsselt, aber Zertifikat NICHT geprüft" : "verschlüsselt, Zertifikat gültig" + (encrypted == "TRUE" ? "" : $" ({encrypted})"),
                s.TrustServerCertificate ? "Nur für Tests. Zertifikat einer internen CA am SQL Server hinterlegen und die Prüfung wieder einschalten." : "",
                Warning: s.TrustServerCertificate));
            var ntlm = scheme.Equals("NTLM", StringComparison.OrdinalIgnoreCase);
            steps.Add(new("Anmeldung", true, $"als {who}" + (scheme.Length > 0 ? $" über {scheme}" : ""),
                ntlm ? "Windows-Anmeldung lief über NTLM statt Kerberos. SPN für den SQL-Dienst prüfen: setspn -L <Dienstkonto des SQL Servers>." : "",
                Warning: ntlm));

            // 4. Datenbank
            var tables = Convert.ToInt64(Scalar(c, "SELECT COUNT_BIG(*) FROM sys.tables WHERE is_ms_shipped = 0"));
            var ours = Scalar(c, "SELECT OBJECT_ID(N'dbo.meta', N'U')") is not (null or DBNull);
            if (ours)
            {
                var version = Scalar(c, "SELECT value FROM meta WHERE [key] = N'" + Db.SchemaVersionKey + "'") as string ?? "?";
                steps.Add(new("Datenbank", true, $"{c.Database} enthält Release Master (Schema {version})"));
            }
            else if (tables == 0) steps.Add(new("Datenbank", true, $"{c.Database} ist leer, das Schema wird beim Start angelegt"));
            else
            {
                steps.Add(new("Datenbank", false, $"{c.Database} enthält {tables} fremde Tabellen.", "Eine eigene, leere Datenbank für Release Master anlegen."));
                return steps;
            }

            // 5. Rechte
            var owner = Convert.ToInt64(DbRow.Normalize(Scalar(c, "SELECT IS_ROLEMEMBER('db_owner')") ?? 0L)) == 1;
            var create = Convert.ToInt64(DbRow.Normalize(Scalar(c, "SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE')") ?? 0L)) == 1;
            if (owner) steps.Add(new("Rechte", true, "db_owner: anlegen, schreiben, lesen"));
            else if (ours) steps.Add(new("Rechte", true, "kein db_owner: Alltag möglich, Schemaänderungen bei Updates brauchen ein Konto mit db_ddladmin", Warning: true));
            else if (create) steps.Add(new("Rechte", true, "Tabellen anlegen erlaubt"));
            else
            {
                steps.Add(new("Rechte", false, "Das Konto darf in dieser Datenbank keine Tabellen anlegen.",
                    $"Beim DBA: ALTER ROLE db_owner ADD MEMBER [{who}];"));
                return steps;
            }
        }
        return steps;
    }

    /// <summary>Server, Port: «host», «host,1433», «host\INSTANZ», «host\INSTANZ,1433», «tcp:host,1433».</summary>
    public static (string Host, int? Port) SplitServer(string server)
    {
        var s = server.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? server[4..] : server;
        int? port = null;
        var comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..], out var p)) { port = p; s = s[..comma]; }
        var slash = s.IndexOf('\\');
        var named = slash > 0;
        if (named) s = s[..slash];
        return (s, port ?? (named ? null : 1433));
    }

    private static (string Step, string Hint) Explain(SqlException e, DbSettings s)
    {
        var m = e.Message;
        if (m.Contains("certificate", StringComparison.OrdinalIgnoreCase) || m.Contains("Zertifikat", StringComparison.OrdinalIgnoreCase)
            || m.Contains("SSL", StringComparison.Ordinal) || m.Contains("TLS", StringComparison.Ordinal))
            return ("Zertifikat", "Der SQL Server zeigt ein Zertifikat, dem dieser Server nicht vertraut oder dessen Name nicht passt. "
                + "Zertifikat einer internen CA mit dem Servernamen am SQL Server hinterlegen; weicht der Name ab, «Name im Zertifikat» angeben.");
        if (e.Number == 18456 && m.Contains("ANONYMOUS LOGON", StringComparison.OrdinalIgnoreCase))
            return ("Anmeldung", "Kerberos fehlt: SPN MSSQLSvc/<sqlhost>:<port> für das Dienstkonto des SQL Servers eintragen (setspn -S).");
        if (e.Number == 18456)
            return ("Anmeldung", s.Auth == "Sql"
                ? "Benutzer oder Passwort falsch, oder SQL Server erlaubt keine SQL-Logins (Server-Eigenschaften › Sicherheit › gemischter Modus). "
                    + "Im Setup eingegeben: Ein Passwort mit Anführungszeichen (\") oder mit \\ am Ende kann das Setup nicht übergeben; dann ein Passwort ohne diese Zeichen setzen."
                : "Für das Konto des Dienstes gibt es kein Login. Beim DBA: CREATE LOGIN [DOMÄNE\\SERVER$] FROM WINDOWS (bzw. das gMSA).");
        if (e.Number == 4060)
            return ("Datenbank", $"Die Datenbank {s.Database} gibt es nicht, oder das Login hat keinen Benutzer darin. Beim DBA: CREATE DATABASE und CREATE USER … FOR LOGIN ….");
        if (e.Number is 53 or -1 or 2 or 10060 or 10061 or 258)
            return ("Port", "Der SQL Server ist nicht erreichbar: Name, Port, Firewall und ob TCP/IP am SQL Server eingeschaltet ist prüfen.");
        return ("Verbindung", "Meldung an den DBA weitergeben.");
    }

    private static object? Scalar(SqlConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
