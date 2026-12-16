using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;

namespace ReleaseMaster;

/// <summary>
/// Versionsstempel für Skripte und Stylesheets der Oberfläche. Die HTML-Seiten werden beim Ausliefern so umgeschrieben,
/// dass jede eigene .js- und .css-Datei mit «?v=» und einem Kurz-Hash ihres Inhalts geladen wird. Passt der Stempel zum
/// aktuellen Inhalt, darf der Browser die Datei ein Jahr lang behalten, ohne nachzufragen. Nach einem Update ändert sich
/// der Stempel, die HTML-Seite selbst wird nie zwischengespeichert, also lädt der Browser sofort die neue Fassung.
/// </summary>
public sealed partial class AssetStamp(IFileProvider files)
{
    /// <summary>Seiten, die umgeschrieben werden. Andere Dateien gehen unverändert an die statischen Dateien.</summary>
    public static readonly string[] Pages = ["/index.html", "/empfang.html", "/pruefung.html"];

    public const string LongCache = "public, max-age=31536000, immutable";

    private readonly ConcurrentDictionary<string, (DateTimeOffset Modified, long Length, string Stamp)> stamps = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset Modified, long Length, string Html)> pages = new();

    /// <summary>Kurz-Hash des Inhalts; neu berechnet, sobald sich Datum oder Grösse der Datei ändern.</summary>
    public string? Stamp(string path)
    {
        var f = files.GetFileInfo(path);
        if (!f.Exists || f.IsDirectory) return null;
        if (stamps.TryGetValue(path, out var s) && s.Modified == f.LastModified && s.Length == f.Length) return s.Stamp;
        using var stream = f.CreateReadStream();
        var stamp = Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
        stamps[path] = (f.LastModified, f.Length, stamp);
        return stamp;
    }

    /// <summary>Die Seite mit gestempelten Verweisen, oder null, wenn es sie nicht gibt.</summary>
    public string? Page(string path)
    {
        var f = files.GetFileInfo(path);
        if (!f.Exists || f.IsDirectory) return null;
        if (pages.TryGetValue(path, out var p) && p.Modified == f.LastModified && p.Length == f.Length) return p.Html;
        string html;
        using (var reader = new StreamReader(f.CreateReadStream())) html = reader.ReadToEnd();
        html = Rewrite(html);
        pages[path] = (f.LastModified, f.Length, html);
        return html;
    }

    /// <summary>Hängt an src="x.js" und href="x.css" (nur eigene, relative Pfade) den Stempel an.</summary>
    public string Rewrite(string html) => Ref().Replace(html, m =>
    {
        var stamp = Stamp("/" + m.Groups["path"].Value);
        return stamp is null ? m.Value : $"{m.Groups["attr"].Value}=\"{m.Groups["path"].Value}?v={stamp}\"";
    });

    /// <summary>true, wenn die Anfrage den Stempel trägt, der zum aktuellen Inhalt passt.</summary>
    public bool Matches(string path, string? v) => !string.IsNullOrEmpty(v) && v == Stamp(path);

    [GeneratedRegex(@"(?<attr>src|href)=""(?<path>(?:js/)?[A-Za-z0-9_.-]+\.(?:js|css))""")]
    private static partial Regex Ref();
}
