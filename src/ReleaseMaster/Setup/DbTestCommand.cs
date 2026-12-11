using ReleaseMaster.Data;

namespace ReleaseMaster.Setup;

/// <summary>
/// <c>ReleaseMaster db-test [--db-server … --db-name … --db-auth … --db-user … --db-password … --db-encrypt … --db-trust-cert …] [--pause]</c>
/// prüft die Verbindung zum SQL Server und zeigt jeden Schritt. Ohne Angaben gilt die Einrichtung in config.json.
/// Der Installer ruft den Befehl mit dem Knopf «Verbindung testen» auf; dort läuft er unter dem angemeldeten Benutzer,
/// der Dienst später unter seinem eigenen Konto (Computerkonto oder gMSA).
/// </summary>
public static class DbTestCommand
{
    public static int Run(string[] args, string dataDir, TextWriter output)
    {
        var pause = args.Contains("--pause");
        var rest = args.Where(a => a != "--pause").ToArray();
        int code;
        try
        {
            var o = SetupOptions.Parse(rest);
            var settings = o.HasDb ? FromOptions(o) : DbConfig.Load(dataDir);
            output.WriteLine($"Prüfe: {settings.Describe()}");
            output.WriteLine($"Geprüft als: {Environment.UserDomainName}\\{Environment.UserName}");
            if (settings.Kind == DbKind.SqlServer && settings.Auth == "Windows")
                output.WriteLine($"Hinweis: Der Dienst meldet sich als sein eigenes Konto an (Computerkonto {Environment.UserDomainName}\\{Environment.MachineName}$ oder gMSA).");
            output.WriteLine();
            var steps = DbCheck.Run(settings);
            foreach (var s in steps)
            {
                output.WriteLine($"{(s.Ok ? s.Warning ? "[!]" : "[ok]" : "[X]"),-5} {s.Name}: {s.Detail}");
                if (s.Hint.Length > 0 && (!s.Ok || s.Warning)) output.WriteLine($"      → {s.Hint}");
            }
            code = steps.All(s => s.Ok) ? 0 : 1;
            output.WriteLine();
            output.WriteLine(code == 0 ? "Verbindung in Ordnung." : "Verbindung nicht in Ordnung.");
        }
        catch (Exception e) when (e is SetupException or InvalidOperationException)
        {
            output.WriteLine("Angaben unvollständig: " + e.Message);
            code = 2;
        }
        if (pause)
        {
            output.WriteLine("Taste drücken zum Schliessen …");
            try { Console.ReadKey(true); } catch (InvalidOperationException) { }
        }
        return code;
    }

    public static DbSettings FromOptions(SetupOptions o)
    {
        var s = new DbSettings
        {
            Kind = o.Db is null or "SqlServer" ? DbKind.SqlServer : DbKind.Sqlite,
            Server = o.DbServer ?? "",
            Database = o.DbName ?? "ReleaseMaster",
            Auth = o.DbAuth ?? "Windows",
            User = o.DbUser ?? "",
            Password = o.DbPassword ?? "",
            Encrypt = o.DbEncrypt ?? "Mandatory",
            TrustServerCertificate = o.DbTrustCert ?? false,
        };
        s.Validate();
        return s;
    }
}
