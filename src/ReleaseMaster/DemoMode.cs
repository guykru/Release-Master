using ReleaseMaster.Domain;

namespace ReleaseMaster;

/// <summary>
/// Demo-Modus: Die Oberfläche arbeitet mit einer eigenen SQLite-Datei voller erfundener Beispieldaten (Ordner «demo» im
/// Datenverzeichnis). Die echte Datenbank bleibt dabei, wie sie ist: Keine Anfrage aus der Demo liest oder ändert sie, die
/// Prüfwert-Ketten von Audit-Trail und Siegeln, die Kundenkartei und die Sicherungen bleiben getrennt. Der Betrieb im
/// Hintergrund (Sicherung, Heat-Abgleich, Vorankündigungen, Updates) läuft weiter auf den echten Daten.
/// Aus der Demo geht nichts nach aussen: kein Mailversand, keine Heat-Abfrage, keine KI-Anfrage.
/// Nur das Ein- und Ausschalten steht im Audit-Trail der echten Datenbank.
/// </summary>
public sealed class DemoMode
{
    /// <summary>Merker in der echten Datenbank (Tabelle meta): eingeschaltet seit, von wem. So überlebt die Demo einen Neustart.</summary>
    public const string ActiveKey = "demo_active", ByKey = "demo_by";

    public const string AccountsBlocked = "Im Demo-Modus nicht möglich: Passwörter und Sperren würden nur in der Demo gelten und beim Beenden verfallen. Bitte zuerst den Demo-Modus beenden (Einstellungen › Demo-Modus).";

    private const string RequestKey = "rm_db";

    /// <summary>Die Datenbank dieser Anfrage: beim ersten Zugriff festgelegt und bis zum Ende der Anfrage dieselbe. So gelten
    /// Rollenprüfung, Sperren und die Arbeit selbst immer für dieselbe Datenbank, auch wenn gerade umgeschaltet wird.</summary>
    public Db For(HttpContext ctx)
    {
        if (ctx.Items[RequestKey] is Db db) return db;
        db = Current;
        ctx.Items[RequestKey] = db;
        return db;
    }

    public const string Blocked = "Im Demo-Modus nicht verfügbar. Bitte zuerst den Demo-Modus beenden (Einstellungen › Demo-Modus).";

    private readonly object _gate = new();
    private readonly string _folder;
    private volatile Db? _demo;

    public DemoMode(Db real, string dataDir)
    {
        Real = real;
        _folder = Path.Combine(dataDir, "demo");
    }

    /// <summary>Die echte Datenbank.</summary>
    public Db Real { get; }

    /// <summary>Die Datenbank, mit der Anfragen gerade arbeiten: im Demo-Modus die Demo-Datenbank, sonst die echte.</summary>
    public Db Current => _demo ?? Real;

    public bool Active => _demo is not null;

    /// <summary>Für öffentliche Links (Empfänger, Prüfer): Ein Link aus dem echten Betrieb gilt auch während der Demo und
    /// arbeitet mit der echten Datenbank. Die Vorankündigungen laufen ja weiter; ihre Empfänger sollen bestätigen können.
    /// Links, die in der Demo entstanden sind, bleiben in der Demo.</summary>
    public Db ForLink(Func<Db, bool> knownInReal) => Active && knownInReal(Real) ? Real : Current;

    /// <summary>Merker in der Demo-Datenbank: Die Beispieldaten sind vollständig angelegt.</summary>
    private const string SeededKey = "demo_seeded";

    private static bool Seeded(Db demo) =>
        demo.Query("SELECT 1 FROM meta WHERE key=$a", r => 1, SeededKey).Count > 0;

    /// <summary>Seit wann und von wem eingeschaltet (aus der echten Datenbank), oder null.</summary>
    public (string Since, string By)? Started()
    {
        var meta = Real.Query("SELECT key, value FROM meta WHERE key IN ($a,$b)", r => (r.GetString(0), r.GetString(1)), ActiveKey, ByKey)
            .ToDictionary(x => x.Item1, x => x.Item2);
        return meta.TryGetValue(ActiveKey, out var since) ? (since, meta.GetValueOrDefault(ByKey, "")) : null;
    }

    /// <summary>Beim Start des Dienstes: war die Demo eingeschaltet, geht es mit derselben Demo-Datenbank weiter (fehlt sie,
    /// entsteht eine neue). Gibt einen Hinweis fürs Protokoll zurück oder null.</summary>
    public string? Resume()
    {
        lock (_gate)
        {
            if (Started() is not { } s) { Cleanup(null); return null; }
            try
            {
                var latest = Directory.Exists(_folder)
                    ? Directory.GetFiles(_folder, "demo-*.db").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault()
                    : null;
                Db demo;
                if (latest is not null)
                {
                    demo = Open(latest);
                    demo.Init();
                    demo.UseWal();
                    // Beim Aufbau unterbrochen (Dienst beendet): nicht mit halben Daten oder ohne Benutzer weiterlaufen.
                    if (!Seeded(demo)) demo = Build(s.By.Length > 0 ? s.By : "System");
                }
                else demo = Build(s.By.Length > 0 ? s.By : "System");
                _demo = demo;
                Cleanup(demo.Path);
                return $"Demo-Modus ist eingeschaltet (seit {s.Since}, {s.By}). Anfragen arbeiten mit {demo.Path}.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException or ImportException)
            {
                // Lieber ohne Demo starten als gar nicht: der Merker geht weg, und das steht im Audit-Trail.
                Real.Write(tx =>
                {
                    tx.Exec("DELETE FROM meta WHERE key IN ($a,$b)", ActiveKey, ByKey);
                    tx.Audit("System", "Demo-Modus beendet", "Die Demo-Datenbank liess sich beim Start nicht öffnen: " + e.Message);
                    return 0;
                });
                return "Demo-Modus beendet: Die Demo-Datenbank liess sich nicht öffnen (" + e.Message + ").";
            }
        }
    }

    /// <summary>Schaltet ein: baut eine neue Demo-Datenbank auf und schaltet erst um, wenn sie fertig ist.</summary>
    public DemoSummary Start(string user)
    {
        lock (_gate)
        {
            if (Active) throw new InvalidOperationException("Der Demo-Modus ist schon eingeschaltet.");
            var demo = Build(user);
            var summary = DemoSeed.Summary(demo);
            Real.Write(tx =>
            {
                tx.SetMeta(ActiveKey, DateTime.UtcNow.ToString("o"));
                tx.SetMeta(ByKey, user);
                tx.Audit(user, "Demo-Modus eingeschaltet", $"Anfragen arbeiten mit erfundenen Beispieldaten ({summary.Text}). Diese Datenbank bleibt unverändert.");
                return 0;
            });
            _demo = demo;
            Cleanup(demo.Path);
            return summary;
        }
    }

    /// <summary>Schaltet aus: zurück zur echten Datenbank, die Demo-Datenbank wird gelöscht.</summary>
    public void Stop(string user)
    {
        lock (_gate)
        {
            if (!Active) throw new InvalidOperationException("Der Demo-Modus ist nicht eingeschaltet.");
            Real.Write(tx =>
            {
                tx.Exec("DELETE FROM meta WHERE key IN ($a,$b)", ActiveKey, ByKey);
                tx.Audit(user, "Demo-Modus beendet", "Demo-Daten gelöscht, Anfragen arbeiten wieder mit dieser Datenbank.");
                return 0;
            });
            _demo = null;
            Cleanup(null);
            RetryCleanup();
        }
    }

    /// <summary>Die Demo-Datei enthält Kopien der Konten samt Passwort-Prüfwerten. Hält eine noch laufende Anfrage sie
    /// offen, scheitert das Löschen; dann später noch einmal, und ein endgültiger Fehlschlag steht im Protokoll.</summary>
    private void RetryCleanup()
    {
        if (!Leftover()) return;
        _ = Task.Run(async () =>
        {
            foreach (var wait in new[] { 2, 15, 60 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait));
                lock (_gate)
                {
                    if (Active) return;
                    Cleanup(null);
                    if (!Leftover()) return;
                }
            }
            Console.Error.WriteLine($"Demo-Modus: Die Demo-Datei in {_folder} liess sich nicht löschen. Sie enthält Kopien der Konten; bitte von Hand löschen oder den Dienst neu starten.");
        });
    }

    private bool Leftover() => Directory.Exists(_folder) && Directory.GetFiles(_folder, "demo-*.db*").Length > 0;

    /// <summary>Baut die Demo-Daten neu auf. Was in der Demo erfasst wurde, geht verloren.</summary>
    public DemoSummary Reset(string user)
    {
        lock (_gate)
        {
            if (!Active) throw new InvalidOperationException("Der Demo-Modus ist nicht eingeschaltet.");
            var demo = Build(user);
            var summary = DemoSeed.Summary(demo);
            _demo = demo;
            Real.Write(tx => { tx.Audit(user, "Demo-Daten zurückgesetzt", $"Neu aufgebaut: {summary.Text}."); return 0; });
            Cleanup(demo.Path);
            return summary;
        }
    }

    /// <summary>Ohne Pool: so lässt sich die Datei gleich nach dem Ausschalten löschen (Windows hält offene Dateien fest).</summary>
    private static Db Open(string file) => new(file, pooling: false) { IsDemo = true };

    private Db Build(string user)
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, $"demo-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}.db");
        try
        {
            var demo = Open(file);
            demo.Init();
            demo.UseWal();
            DemoSeed.Run(demo, Real, user);
            demo.Write(tx => { tx.SetMeta(SeededKey, DateTime.UtcNow.ToString("o")); return 0; });
            return demo;
        }
        catch
        {
            Delete(file);
            throw;
        }
    }

    /// <summary>Löscht alte Demo-Dateien. Was gerade noch offen ist, verschwindet beim nächsten Mal.</summary>
    private void Cleanup(string? keep)
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var f in Directory.GetFiles(_folder, "demo-*.db"))
            if (!string.Equals(f, keep, StringComparison.Ordinal)) Delete(f);
    }

    private static void Delete(string file)
    {
        foreach (var f in new[] { file, file + "-wal", file + "-shm" })
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* noch offen: beim nächsten Mal */ }
        }
    }

    /// <summary>Was im Demo-Modus gesperrt ist: Sicherung und Wiederherstellen, Updates, Einrichten und Abfragen der
    /// Heat-Anbindung. Sie würden echte Dateien, echte Systeme oder die echte Datenbank betreffen.</summary>
    public static bool Blocks(HttpRequest r)
    {
        var p = r.Path;
        if (p.StartsWithSegments("/api/backup") || p.StartsWithSegments("/api/update")) return true;
        if (p.StartsWithSegments("/api/heat/test") || p.StartsWithSegments("/api/heat/sync")) return true;
        // Auch mit Schrägstrich am Ende: Das Routing nimmt «/api/heat/» wie «/api/heat».
        return string.Equals((p.Value ?? "").TrimEnd('/'), "/api/heat", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsGet(r.Method);
    }
}
