using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Api;

public sealed record ClientErrorIn(string? Message, string? Stack, string? Page, string? Source);

/// <summary>
/// Skriptfehler im Browser landen im Serverprotokoll (Optimierung 9). Bisher sah sie nur die Person am Bildschirm; wer den
/// Betrieb macht, erfuhr davon erst über eine Meldung. Nur angemeldete Benutzer, gekürzt, ohne Zeilenumbrüche aus dem Browser
/// (keine gefälschten Protokollzeilen) und je Person höchstens <see cref="Limit"/> Meldungen in 10 Minuten.
/// </summary>
public static class ClientErrorApi
{
    public const int Limit = 20;
    public const int MaxMessage = 500, MaxStack = 4000, MaxPage = 200, MaxSource = 300;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, (int Count, DateTime Since)> Counts = new(StringComparer.OrdinalIgnoreCase);

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/client-error", (ClientErrorIn input, ClaimsPrincipal u, ILoggerFactory logs) =>
        {
            var login = u.Login();
            if (!Allow(login, DateTime.UtcNow)) return Results.StatusCode(429);
            var message = Clean(input.Message, MaxMessage);
            if (message.Length == 0) return Http.Fail(400, "Fehlermeldung fehlt.");
            logs.CreateLogger("ReleaseMaster.Browser").LogWarning(
                "Browser-Fehler bei {User} auf {Page}: {Message} | Quelle: {Source} | Stapel: {Stack}",
                login, Clean(input.Page, MaxPage), message, Clean(input.Source, MaxSource), Clean(input.Stack, MaxStack));
            return Results.NoContent();
        });
    }

    /// <summary>Höchstens <see cref="Limit"/> Meldungen je Person und Zeitfenster; danach wird bis zum nächsten Fenster verworfen.</summary>
    public static bool Allow(string login, DateTime now)
    {
        if (Counts.Count > 1000)
            foreach (var (key, c) in Counts)
                if (now - c.Since > Window) Counts.TryRemove(key, out _);
        var entry = Counts.AddOrUpdate(login, _ => (1, now), (_, c) => now - c.Since > Window ? (1, now) : (c.Count + 1, c.Since));
        return entry.Count <= Limit;
    }

    /// <summary>Gekürzt; Steuerzeichen (auch Zeilenumbrüche) werden zu « ⏎ » bzw. Leerzeichen.</summary>
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var b = new StringBuilder(Math.Min(s.Length, max) + 8);
        foreach (var ch in s)
        {
            if (b.Length >= max) { b.Append('…'); break; }
            if (ch is '\n') b.Append(" ⏎ ");
            else if (char.IsControl(ch) || ch is '\u2028' or '\u2029') b.Append(' ');
            else b.Append(ch);
        }
        return b.ToString().Trim();
    }
}
