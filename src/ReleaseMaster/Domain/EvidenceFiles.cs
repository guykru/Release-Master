using System.IO.Compression;
using System.Text;

namespace ReleaseMaster.Domain;

/// <summary>Ein geprüftes Dokument als Testnachweis: bereinigter Name, Dateiart aus dem Inhalt, Inhaltstyp für den Download.</summary>
public sealed record EvidenceFile(string Name, string Kind, string ContentType);

/// <summary>
/// Dokumente als Testnachweis an einem Eintrag. Erlaubt sind nur Arten, die beim Öffnen nichts ausführen: PDF, Bilder,
/// Word und Excel ohne Makros, Text und Mails als Text. Massgebend ist der Inhalt der Datei, die Endung muss dazu passen.
/// </summary>
public static class EvidenceFiles
{
    /// <summary>Höchstens 20 MB je Datei und 5 Dateien je Eintrag: So bleiben Datenbank und Sicherungen überschaubar.</summary>
    public const int MaxBytes = 20 * 1024 * 1024, MaxPerEntry = 5, MaxName = 200;

    public const string Allowed = "PDF, PNG, JPG, Word (DOCX), Excel (XLSX), Text (TXT, CSV, LOG) und Mail (EML)";

    private static readonly Dictionary<string, (string Kind, string Type)> ByExt = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("pdf", "application/pdf"),
        [".png"] = ("png", "image/png"),
        [".jpg"] = ("jpg", "image/jpeg"),
        [".jpeg"] = ("jpg", "image/jpeg"),
        [".docx"] = ("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
        [".xlsx"] = ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        [".txt"] = ("text", "text/plain; charset=utf-8"),
        [".csv"] = ("text", "text/plain; charset=utf-8"),
        [".log"] = ("text", "text/plain; charset=utf-8"),
        [".eml"] = ("text", "message/rfc822"),
    };

    /// <summary>Dateiname ohne Pfad, Steuerzeichen und Zeichen, die in Kopfzeilen oder unter Windows stören. Leer, wenn nichts übrig bleibt.</summary>
    public static string CleanName(string? raw)
    {
        var name = (raw ?? "").Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var sb = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsControl(c) || c is '"' or '<' or '>' or '|' or ':' or '*' or '?' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) continue;
            sb.Append(c);
        }
        name = sb.ToString().Trim().TrimStart('.').Trim();
        if (name.Length > MaxName)
        {
            // Eine überlange «Endung» (Punkt weit vorne) würde sonst den Ausschnitt negativ machen.
            var ext = Path.GetExtension(name);
            if (ext.Length > 20) ext = "";
            name = name[..(MaxName - ext.Length)] + ext;
        }
        return name;
    }

    /// <summary>Prüft Name und Inhalt. Gibt die Datei zurück oder eine Fehlermeldung für die Oberfläche.</summary>
    public static (EvidenceFile? File, string? Error) Check(string? rawName, byte[] content)
    {
        var name = CleanName(rawName);
        if (name.Length == 0) return (null, "Der Dateiname fehlt.");
        if (content.Length == 0) return (null, "Die Datei ist leer.");
        if (content.Length > MaxBytes) return (null, $"Die Datei ist grösser als {MaxBytes / 1024 / 1024} MB.");
        if (!ByExt.TryGetValue(Path.GetExtension(name), out var expected))
            return (null, $"Diese Dateiart ist nicht erlaubt. Erlaubt sind {Allowed}.");
        var actual = Sniff(content, expected.Kind);
        if (actual is null)
            return (null, expected.Kind is "docx" or "xlsx"
                ? "Die Datei ist kein gültiges Word- oder Excel-Dokument, oder sie enthält Makros. Bitte ohne Makros speichern (DOCX, XLSX)."
                : "Der Inhalt passt nicht zur Endung der Datei.");
        return (new EvidenceFile(name, expected.Kind, expected.Type), null);
    }

    /// <summary>Erkennt die Dateiart am Inhalt. null, wenn er nicht zur erwarteten Art passt.</summary>
    private static string? Sniff(byte[] b, string expected) => expected switch
    {
        "pdf" => Starts(b, "%PDF-"u8) ? "pdf" : null,
        "png" => Starts(b, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "png" : null,
        "jpg" => Starts(b, [0xFF, 0xD8, 0xFF]) ? "jpg" : null,
        "docx" => Office(b, "word/document.xml") ? "docx" : null,
        "xlsx" => Office(b, "xl/workbook.xml") ? "xlsx" : null,
        "text" => Text(b) ? "text" : null,
        _ => null,
    };

    private static bool Starts(byte[] b, ReadOnlySpan<byte> magic) => b.AsSpan().StartsWith(magic);

    /// <summary>Text: keine Nullbytes und gültiges UTF-8 (oder reines Latin-1 ohne Steuerzeichen ausser Tab und Zeilenwechsel).</summary>
    private static bool Text(byte[] b)
    {
        if (Array.IndexOf(b, (byte)0) >= 0) return false;
        try { _ = new UTF8Encoding(false, true).GetCharCount(b); return true; }
        catch (DecoderFallbackException) { }
        foreach (var x in b) if (x < 0x20 && x is not (0x09 or 0x0A or 0x0D or 0x0C)) return false;
        return true;
    }

    /// <summary>
    /// Office Open XML ohne Makros: ein ZIP mit dem Hauptteil, ohne vbaProject.bin und ohne makrofähigen Inhaltstyp.
    /// Gelesen werden nur die Namen und die kleine Datei [Content_Types].xml, nichts wird entpackt.
    /// </summary>
    private static bool Office(byte[] b, string mainPart)
    {
        if (!Starts(b, [0x50, 0x4B, 0x03, 0x04])) return false;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(b, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > 10_000) return false;
            var main = false;
            foreach (var e in zip.Entries)
            {
                var n = e.FullName.Replace('\\', '/');
                if (n.Equals(mainPart, StringComparison.OrdinalIgnoreCase)) main = true;
                if (n.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && n.Contains("activeX", StringComparison.OrdinalIgnoreCase))
                    return false;
                // Eingebettete OLE-Objekte (oleObject*.bin, Pakete mit Programmen) führen beim Doppelklick Code aus.
                // Erlaubt bleiben eingebettete Office-Dateien ohne Makros (z. B. die Tabelle hinter einem Diagramm) und Bilder.
                if (n.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) && !SafeEmbedding.Contains(Path.GetExtension(n)))
                    return false;
                if (n.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) && !Relations(e)) return false;
            }
            if (!main) return false;
            var types = zip.GetEntry("[Content_Types].xml");
            if (types is null || types.Length > 1024 * 1024) return false;
            using var r = new StreamReader(types.Open());
            var xml = r.ReadToEnd();
            return !xml.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) && !xml.Contains("vbaProject", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException) { return false; }
    }

    private static readonly HashSet<string> SafeEmbedding = new(StringComparer.OrdinalIgnoreCase) { ".xlsx", ".docx", ".pptx", ".png", ".jpg", ".jpeg", ".gif", ".emf", ".wmf" };

    /// <summary>
    /// Externe Verweise nur als Hyperlink: Eine externe Vorlage (attachedTemplate) oder ein externes OLE-Objekt
    /// lädt Office beim Öffnen von einem fremden Server nach (Remote-Template-Injection, «Follina»).
    /// </summary>
    private static bool Relations(ZipArchiveEntry e)
    {
        if (e.Length > 1024 * 1024) return false;
        using var stream = e.Open();
        using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        try
        {
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element || reader.LocalName != "Relationship") continue;
                if (!string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
                if (!(reader.GetAttribute("Type") ?? "").EndsWith("/hyperlink", StringComparison.Ordinal)) return false;
            }
        }
        catch (System.Xml.XmlException) { return false; }
        return true;
    }

    /// <summary>Grösse lesbar: «412 KB», «3.4 MB».</summary>
    public static string Size(long bytes) => bytes >= 1024 * 1024
        ? (bytes / 1024d / 1024d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB"
        : Math.Max(1, (bytes + 1023) / 1024) + " KB";
}
