using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>
/// Ein Ticket-System (ITSM-Tool), aus dem Release Master Changes, Incidents und Problems liest. Das Profil sagt, wie
/// die Spalten eines Exports heissen, wie Ticketnummern aussehen, welche Status nach dem CAB als genehmigt gelten und
/// ob es eine direkte Anbindung (API) gibt. Intern heissen Tabellen und Einstellungen weiter «heat_*» und «Heat:*»,
/// damit bestehende Datenbanken, Sicherungen und versiegelte Releases unverändert bleiben.
/// </summary>
public sealed record ItsmTool(
    string Id, string Name, string Api,
    string[] ChangeCols, string[] IncidentCols, string[] ProblemCols, string[] StatusCols, string[] SubjectCols, string[] KindCols,
    Regex? ChangeKey, Regex? IncidentKey, Regex? ProblemKey, Regex? AnyKey,
    string DefaultApproved, string ExportHelp, string Examples)
{
    /// <summary>Kanonische Nummer aus einer Zelle nach den Regeln des Tools, z. B. «CHG0030001» → «30001»,
    /// «C2312-045» → «2312045», «ITSM-12» → «12». <c>null</c>, wenn die Zelle keine Nummer dieses Tools ist.</summary>
    public string? Normalize(string cell)
    {
        cell = (cell ?? "").Trim();
        if (cell.Length is 0 or > 60) return null;
        foreach (var re in new[] { ChangeKey, IncidentKey, ProblemKey, AnyKey })
            if (re?.Match(cell) is { Success: true } m)
            {
                var digits = string.Concat(m.Groups.Values.Skip(1).Where(g => g.Success).Select(g => g.Value)).TrimStart('0');
                if (digits.Length is > 0 and <= 20) return digits;
            }
        return null;
    }

    /// <summary>Art einer Nummer nach ihrer Form (z. B. «INC…» → Incidents). <c>null</c>, wenn die Form keine Art verrät.</summary>
    public string? KindOf(string cell)
    {
        cell = (cell ?? "").Trim();
        if (ChangeKey?.IsMatch(cell) == true) return HeatImportKinds.Changes;
        if (IncidentKey?.IsMatch(cell) == true) return HeatImportKinds.Incidents;
        if (ProblemKey?.IsMatch(cell) == true) return HeatImportKinds.Problems;
        return null;
    }
}

/// <summary>Namen der drei Arten, wie sie der Import verwendet.</summary>
public static class HeatImportKinds
{
    public const string Changes = "Changes", Incidents = "Incidents", Problems = "Problems";
}

/// <summary>Spaltenzuordnung für «Anderes Tool»: welche Spalte Nummer, Status, Betreff und (optional) Art enthält.</summary>
public sealed record ItsmColumns(string Number, string Status, string Subject, string Kind)
{
    public static readonly ItsmColumns Empty = new("", "", "", "");
}

public static class ItsmTools
{
    public const string Ivanti = "ivanti", ServiceNow = "servicenow", Jira = "jira", Bmc = "bmc", Topdesk = "topdesk",
        Freshservice = "freshservice", ManageEngine = "manageengine", Znuny = "znuny", Other = "other";

    /// <summary>Einstellungen: gewähltes Tool, eigener Anzeigename, Spaltenzuordnung für «Anderes Tool».</summary>
    public const string KeyTool = "Itsm:Tool", KeyName = "Itsm:Name", KeyColumns = "Itsm:Columns";

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Allgemeine Spaltennamen, die viele Tools verwenden. Jedes Profil setzt seine eigenen davor.
    private static readonly string[] GenChange = ["changenumber", "change number", "change-nr", "change nr", "changenr", "change id", "changeid", "change #", "change no", "change"];
    private static readonly string[] GenIncident = ["incidentnumber", "incident number", "incident-nr", "incident nr", "incidentnr", "incident id", "incidentid", "incident #", "incident no", "incident"];
    private static readonly string[] GenProblem = ["problemnumber", "problem number", "problem-nr", "problem nr", "problemnr", "problem id", "problemid", "problem #", "problem no", "problem", "prb"];
    private static readonly string[] GenStatus = ["status", "state", "zustand"];
    private static readonly string[] GenSubject = ["subject", "betreff", "summary", "zusammenfassung", "kurzbeschreibung", "short description", "titel", "title"];

    private static string[] P(string[] own, string[] gen) => own.Concat(gen.Where(g => !own.Contains(g))).ToArray();

    public static readonly ItsmTool[] All =
    [
        new(Ivanti, "Ivanti Service Manager (Heat)", "ivanti", GenChange, GenIncident, GenProblem, GenStatus, GenSubject, [],
            null, null, null, null, "Approved, Scheduled, Implemented",
            "In Ivanti die Liste der Changes, Incidents oder Problems als Excel oder CSV exportieren (z. B. «Export to Excel – All Columns»). Nötig sind Nummer und Status.",
            "Change 4711, Incident 218733"),
        new(ServiceNow, "ServiceNow", "servicenow", P(["number", "nummer"], GenChange), P(["number", "nummer"], GenIncident), P(["number", "nummer"], GenProblem),
            P(["state", "status"], GenStatus), P(["short description", "short_description", "kurzbeschreibung"], GenSubject), [],
            R(@"^\s*CHG\s*0*(\d{1,20})\s*$"), R(@"^\s*INC\s*0*(\d{1,20})\s*$"), R(@"^\s*PRB\s*0*(\d{1,20})\s*$"), null,
            "Scheduled, Implement, Review, Closed",
            "In ServiceNow die Liste (change_request, incident oder problem) öffnen, Spalten Number, State und Short description einblenden, dann im Spaltenmenü «Export › Excel» oder «CSV».",
            "CHG0030001, INC0010001, PRB0040001"),
        new(Jira, "Jira Service Management", "jira", ["issue key", "schlüssel", "vorgangsschlüssel", "key"], ["issue key", "schlüssel", "vorgangsschlüssel", "key"], ["issue key", "schlüssel", "vorgangsschlüssel", "key"],
            ["status"], ["summary", "zusammenfassung", "titel", "title"], ["issue type", "vorgangstyp", "request type", "anfragetyp", "typ", "type"],
            null, null, null, R(@"^\s*[A-Z][A-Z0-9_]{0,19}-(\d{1,20})\s*$"),
            "Awaiting implementation, Implementing, Completed",
            "In Jira die Vorgänge filtern (z. B. Projekt und Vorgangstyp Change), dann «Exportieren › CSV (aktuelle Felder)». Nötig sind Schlüssel, Status und Zusammenfassung; der Vorgangstyp hilft bei der Erkennung.",
            "ITSM-12, ITSM-345"),
        new(Bmc, "BMC Helix ITSM / Remedy", "", P(["change id*", "change id", "infrastructure change id", "change request id"], GenChange),
            P(["incident id*", "incident id", "incident number"], GenIncident), P(["problem investigation id*", "problem investigation id", "problem id*", "problem id"], GenProblem),
            P(["status", "change status"], GenStatus), P(["summary", "description"], GenSubject), [],
            R(@"^\s*CRQ\s*0*(\d{1,20})\s*$"), R(@"^\s*INC\s*0*(\d{1,20})\s*$"), R(@"^\s*PBI\s*0*(\d{1,20})\s*$"), null,
            "Scheduled, Scheduled For Approval, Implementation In Progress, Completed",
            "In BMC Helix oder Remedy die Übersicht der Changes (CRQ…), Incidents (INC…) oder Problems (PBI…) als Bericht nach Excel oder CSV exportieren.",
            "CRQ000000012345, INC000000123456, PBI000000001234"),
        new(Topdesk, "TOPdesk", "", P(["wijzigingsnummer", "change number", "nummer", "number"], GenChange), P(["meldingsnummer", "call number", "nummer", "number"], GenIncident),
            P(["probleemnummer", "problem number", "nummer", "number"], GenProblem), P(["status", "fase", "phase"], GenStatus),
            P(["brief description", "korte omschrijving", "kurzbeschreibung", "kurze beschreibung"], GenSubject), [],
            R(@"^\s*C\s?(\d{4})[\s-]?(\d{1,8})\s*$"), R(@"^\s*I\s?(\d{4})[\s-]?(\d{1,8})\s*$"), R(@"^\s*P\s?(\d{4})[\s-]?(\d{1,8})\s*$"), null,
            "Approved, In progress, Completed",
            "In TOPdesk die Auswahlliste der Changes, Meldungen (Incidents) oder Problems öffnen und über «Exportieren» als Excel speichern. Nötig sind Nummer und Status.",
            "C2312-045, I2312-123, P2312-012"),
        new(Freshservice, "Freshservice", "", P(["change id", "id"], GenChange), P(["ticket id", "incident id", "id"], GenIncident), P(["problem id", "id"], GenProblem),
            GenStatus, P(["subject", "title"], GenSubject), ["type", "ticket type", "typ"],
            R(@"^\s*#?\s*CHN-?\s*(\d{1,20})\s*$"), R(@"^\s*#?\s*(?:INC|SR)-?\s*(\d{1,20})\s*$"), R(@"^\s*#?\s*PRB-?\s*(\d{1,20})\s*$"), null,
            "Pending Release, Pending Review, Closed",
            "In Freshservice die Liste der Changes, Tickets oder Problems filtern und «Exportieren › CSV» wählen. Nötig sind ID und Status.",
            "CHN-12, INC-345, PRB-7"),
        new(ManageEngine, "ManageEngine ServiceDesk Plus", "", P(["change id"], GenChange), P(["request id", "incident id"], GenIncident), P(["problem id"], GenProblem),
            P(["status", "stage"], GenStatus), P(["title", "subject"], GenSubject), ["request type", "type"],
            null, null, null, R(@"^\s*#?\s*(\d{1,20})\s*$"),
            "Approved, Implementation, Release, Completed",
            "In ServiceDesk Plus die Liste der Changes, Requests oder Problems öffnen und über «Exportieren» als CSV oder Excel speichern. Nötig sind ID und Status.",
            "Change 1045, Request 23011"),
        new(Znuny, "Znuny / OTRS (ITSM)", "", P(["changenumber", "change#", "ticket#", "ticketnumber", "ticket number", "number"], GenChange),
            P(["ticket#", "ticketnumber", "ticket number", "number"], GenIncident), P(["ticket#", "ticketnumber", "ticket number", "number"], GenProblem),
            P(["state", "status", "changestate"], GenStatus), P(["title", "changetitle", "titel"], GenSubject), ["type", "typ"],
            null, null, null, R(@"^\s*(\d{3,20})\s*$"),
            "approved, in progress, successful",
            "In Znuny oder OTRS eine Statistik oder Ticketliste der Changes, Incidents oder Problems als CSV exportieren. Nötig sind Nummer und Status.",
            "2026121210000012"),
        new(Other, "Anderes Tool (CSV/Excel)", "", [], [], [], GenStatus, GenSubject, [],
            null, null, null, null, "Approved",
            "Aus dem Tool eine Liste als CSV oder Excel exportieren und unten einmal zuordnen, welche Spalte Nummer, Status und Betreff enthält.",
            ""),
    ];

    public static ItsmTool Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    public static bool Exists(string? id) => All.Any(t => t.Id == id);

    /// <summary>Gewähltes Tool, Anzeigename (eigener oder Name des Tools) und Spaltenzuordnung für «Anderes Tool».</summary>
    public sealed record Choice(ItsmTool Tool, string DisplayName, string CustomName, ItsmColumns Columns);

    public static Choice Load(Db db)
    {
        var v = db.Query("SELECT key, value FROM settings WHERE key LIKE 'Itsm:%'", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);
        var tool = Get(v.GetValueOrDefault(KeyTool));
        var name = (v.GetValueOrDefault(KeyName) ?? "").Trim();
        return new Choice(tool, name.Length > 0 ? name : ShortName(tool), name, ParseColumns(v.GetValueOrDefault(KeyColumns)));
    }

    /// <summary>Name ohne Klammerzusatz, für Sätze wie «Original aus ServiceNow».</summary>
    public static string ShortName(ItsmTool t) => t.Id switch
    {
        Ivanti => "Ivanti", Other => "Ticket-System", Bmc => "BMC Helix", Znuny => "Znuny", ManageEngine => "ServiceDesk Plus", _ => t.Name,
    };

    public static ItsmColumns ParseColumns(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ItsmColumns.Empty;
        try
        {
            using var d = JsonDocument.Parse(json);
            string S(string n) => d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "").Trim() : "";
            return new ItsmColumns(S("number"), S("status"), S("subject"), S("kind"));
        }
        catch (JsonException) { return ItsmColumns.Empty; }
    }

    public static string ColumnsJson(ItsmColumns c) =>
        JsonSerializer.Serialize(new { number = c.Number, status = c.Status, subject = c.Subject, kind = c.Kind });

    /// <summary>Art aus dem Wert einer Typ-Spalte (z. B. Jira «Vorgangstyp» = «[System] Change»). <c>null</c>, wenn unklar.</summary>
    public static string? KindFromTypeValue(string value)
    {
        var v = (value ?? "").ToLowerInvariant();
        var hits = new List<string>();
        if (v.Contains("change") || v.Contains("änderung") || v.Contains("aenderung") || v.Contains("wijziging")) hits.Add(HeatImportKinds.Changes);
        if (v.Contains("incident") || v.Contains("störung") || v.Contains("stoerung") || v.Contains("melding")) hits.Add(HeatImportKinds.Incidents);
        if (v.Contains("problem") || v.Contains("probleem")) hits.Add(HeatImportKinds.Problems);
        return hits.Count == 1 ? hits[0] : null;
    }
}
