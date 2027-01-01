using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

public sealed record InvApp(string Name, string Version);
public sealed record InvKb(string Id, string Kind, string InstalledOn);
public sealed record Inventory(string Computer, string Timestamp, string Release, List<InvApp> Apps, List<InvKb> Kbs);

public sealed record InvRow(string Found, string Version, string Status, long? AppId, string? AppName, string OldVersion, string How);
public sealed record InvNoise(string Kind, int Count, string Example);
public sealed record InvResult(List<InvRow> Rows, List<InvNoise> Noise, int Total, int Hidden, int Duplicates);

/// <summary>Liest das Inventar eines Servers (PowerShell-JSON) und gleicht die Programme mit der Applikationsliste ab.</summary>
public static partial class InventoryReader
{
    public const string AliasPrefix = "invalias:";
    /// <summary>settings.key fasst auf SQL Server 400 Zeichen: Längere Zuordnungen werden nicht gemerkt (statt den ganzen Import zu kippen).</summary>
    public const int MaxAliasKey = 400;

    /// <summary>Liest das erste JSON-Objekt der Datei. Text dahinter (z. B. eine eingefügte Frage) wird ignoriert.</summary>
    public static Inventory Parse(byte[] bytes)
    {
        var span = new ReadOnlySpan<byte>(bytes);
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];
        JsonDocument doc;
        try
        {
            var reader = new Utf8JsonReader(span);
            doc = JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException) { throw new ImportException("Das ist keine gültige JSON-Datei."); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Applications", out var apps) || apps.ValueKind != JsonValueKind.Array)
                throw new ImportException("In der Datei fehlt die Liste «Applications».");
            if (apps.GetArrayLength() > 20000) throw new ImportException("Die Datei hat mehr als 20 000 Programme.");
            string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? Cut(v.ToString()) : "";
            var meta = root.TryGetProperty("metadata", out var m) ? m : default;
            var list = new List<InvApp>();
            foreach (var a in apps.EnumerateArray())
                if (S(a, "Name").Trim() is { Length: > 0 } n) list.Add(new(n, S(a, "Version").Trim()));
            var kbs = new List<InvKb>();
            if (root.TryGetProperty("WindowsUpdates", out var w) && w.ValueKind == JsonValueKind.Array)
                foreach (var k in w.EnumerateArray())
                    if (S(k, "HotfixID").Trim() is { Length: > 0 } id) kbs.Add(new(id, S(k, "Description"), S(k, "InstalledOn")));
            return new(S(meta, "Computername"), S(meta, "Timestamp"), S(meta, "Release"), list, kbs);
        }
    }

    private static string Cut(string s) => s.Length > 300 ? s[..300] : s;

    [GeneratedRegex(@"^[a-z0-9_]+([._-][a-z0-9_]+)+$", RegexOptions.IgnoreCase)]
    private static partial Regex Technical();
    [GeneratedRegex(@"^(vs_|icecap_|windows_|vcpp_|fnc\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Component();
    [GeneratedRegex(@"(Click-to-Run|Localization|Language Pack|\bMUI\b|Intellisense|Zielversionen|Targeting Pack|Redistributable|Runtime|\bHost\b|Shared Framework|AppHost|Workload|Toolset|Templates|CRT|Update for|Hotfix|\bSDK\b|Singleton|Helper|Bootstrapper|Dictionaries|font pack|Fonts Pack|Setup Configuration|Setup WMI|Debugger)", RegexOptions.IgnoreCase)]
    private static partial Regex Part();

    /// <summary>Teile anderer Programme: technische Namen, Laufzeiten, Sprachpakete.</summary>
    public static string? NoiseKind(string name)
    {
        if (!name.Contains(' ') && (Technical().IsMatch(name) || Component().IsMatch(name))) return "Teilkomponenten mit technischem Namen";
        if (Component().IsMatch(name)) return "Teilkomponenten mit technischem Namen";
        if (Regex.IsMatch(name, @"(\.NET|Visual C\+\+|ASP\.NET|Redistributable|Runtime)", RegexOptions.IgnoreCase)) return ".NET-, Visual-C++- und andere Laufzeiten";
        if (Regex.IsMatch(name, @"(Language Pack|Localization|\bMUI\b|Dictionaries|font pack|Fonts Pack|Intellisense)", RegexOptions.IgnoreCase)) return "Sprachpakete und Wörterbücher";
        if (Part().IsMatch(name)) return "Entwickler-Werkzeuge und Zubehör";
        return null;
    }

    [GeneratedRegex(@"\((x64|x86|64-bit|32-bit|64 bit|32 bit|x64 edition|x64_[a-z0-9]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Arch();
    [GeneratedRegex(@"\b(v?\d+([.,_]\d+)+\w*|20\d\d|r\d|ltsr|cu\d|build \d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Versionish();

    /// <summary>Name ohne Architektur, Versionen und Jahrgang, zum Vergleichen.</summary>
    public static string Normalize(string name)
    {
        var s = Arch().Replace(name, " ");
        s = Versionish().Replace(s, " ");
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string AliasKey(string customer, string found) => AliasPrefix + customer.Trim().ToLowerInvariant() + "|" + found.Trim().ToLowerInvariant();

    /// <summary>Teilt die Programme in echte Applikationen und Rauschen und ordnet sie der Liste zu.</summary>
    public static InvResult Compute(Inventory inv, List<AppRecord> all, string customer, Func<string, long?> alias)
    {
        var apps = all.Where(a => customer.Length == 0 || a.Customer.Equals(customer, StringComparison.OrdinalIgnoreCase)).ToList();
        var byId = apps.ToDictionary(a => a.Id);
        var noise = new Dictionary<string, (int, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dups = 0;
        var cands = new List<(string Found, string Ver, long? Id, int Score, string How)>();
        foreach (var a in inv.Apps)
        {
            var kind = NoiseKind(a.Name);
            if (kind is not null) { noise[kind] = (noise.GetValueOrDefault(kind).Item1 + 1, noise.TryGetValue(kind, out var x) ? x.Item2 : a.Name); continue; }
            if (!seen.Add(a.Name)) { dups++; continue; }
            if (alias(a.Name) is { } al && byId.ContainsKey(al)) { cands.Add((a.Name, a.Version, al, 3, "gemerkte Zuordnung")); continue; }
            var n = Normalize(a.Name);
            long? best = null; var score = 0; var how = "";
            foreach (var app in apps)
            {
                var m = Normalize(app.Name);
                if (m.Length < 3 || n.Length == 0) continue;
                int sc;
                if (m == n) sc = 2;
                else if (m.Length >= 4 && (n.StartsWith(m + " ") || m.StartsWith(n + " "))) sc = 1;
                else continue;
                if (sc > score || (sc == score && best is { } b && app.Name.Length > byId[b].Name.Length)) { best = app.Id; score = sc; }
            }
            if (best is not null) how = score == 2 ? (byId[best.Value].Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase) ? "gleicher Name" : "Name ähnlich") : "Name ähnlich";
            cands.Add((a.Name, a.Version, best, best is null ? 0 : score, how));
        }
        // Mehrere Programme für dieselbe Applikation (z. B. Module): das beste gilt, die übrigen werden nicht doppelt gezählt.
        var rows = new List<InvRow>();
        foreach (var g in cands.Where(c => c.Id is not null).GroupBy(c => c.Id!.Value))
        {
            var top = g.OrderByDescending(c => c.Score).ThenBy(c => c.Found.Length).First();
            dups += g.Count() - 1;
            var app = byId[g.Key];
            var old = app.F["version"];
            rows.Add(new(top.Found, top.Ver, old == top.Ver ? "same" : "changed", app.Id, app.Name, old, top.How));
        }
        foreach (var c in cands.Where(c => c.Id is null)) rows.Add(new(c.Found, c.Ver, "new", null, null, "", "nicht in der Liste"));
        rows = rows.OrderBy(r => r.AppName ?? r.Found, StringComparer.OrdinalIgnoreCase).ToList();
        var hidden = noise.Values.Sum(v => v.Item1);
        return new(rows, noise.OrderByDescending(n => n.Value.Item1).Select(n => new InvNoise(n.Key, n.Value.Item1, n.Value.Item2)).ToList(), inv.Apps.Count, hidden, dups);
    }

    public const int MaxAsk = 120, MaxKnown = 400;

    public static (string System, string User) AiPrompt(List<string> found, List<string> known)
    {
        var system = "Du ordnest Programmnamen aus einem Software-Inventar den Applikationen einer Bank zu. Antworte nur mit einem JSON-Array: " +
                     "[{\"found\":\"Programmname aus der ersten Liste\",\"app\":\"genau ein Name aus der zweiten Liste\",\"reason\":\"kurz, auf Deutsch\"}]. " +
                     "Nimm nur Paare auf, bei denen das Programm sicher zur Applikation gehört (z. B. Office-Add-in oder Client zur selben Applikation). Im Zweifel weglassen.";
        var user = "Programme im Inventar:\n" + string.Join("\n", found.Select(f => "- " + f)) +
                   "\n\nApplikationen der Liste:\n" + string.Join("\n", known.Select(k => "- " + k));
        return (system, user);
    }

    /// <summary>Prüft die Antwort streng: nur Namen aus den Listen, jede Programmzeile höchstens einmal.</summary>
    public static List<InvAiHint> ParseAi(string text, List<string> found, List<string> known)
    {
        var a = text.IndexOf('['); var b = text.LastIndexOf(']');
        if (a < 0 || b <= a) throw new AssistantException("Der Assistent hat keine lesbare Antwort geliefert.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text[a..(b + 1)]); }
        catch (JsonException) { throw new AssistantException("Der Assistent hat keine lesbare Antwort geliefert."); }
        using (doc)
        {
            var res = new List<InvAiHint>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string G(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                var f = found.FirstOrDefault(x => x.Equals(G("found"), StringComparison.OrdinalIgnoreCase));
                var k = known.FirstOrDefault(x => x.Equals(G("app"), StringComparison.OrdinalIgnoreCase));
                if (f is null || k is null || !used.Add(f)) continue;
                var r = G("reason"); res.Add(new(f, k, r.Length > 160 ? r[..160] : r));
            }
            return res;
        }
    }
}

public sealed record InvAiHint(string Found, string App, string Reason);
