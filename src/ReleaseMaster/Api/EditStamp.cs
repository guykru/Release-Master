using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// Überschreibschutz für Applikationen und Kundenkartei (Optimierung 2), wie die Revision bei Einträgen: Wer bearbeitet,
/// bekommt einen Stempel des gelesenen Stands und schickt ihn beim Speichern mit. Hat jemand anders inzwischen gespeichert,
/// passt der Stempel nicht mehr, und die Änderung wird mit 409 abgelehnt, statt still die andere zu überschreiben.
/// Der Stempel ist ein Hash über die ganze Zeile, darum braucht es keine neue Spalte. Ohne Stempel (Skripte, ältere
/// Oberfläche) wird wie bisher gespeichert.
/// </summary>
public static class EditStamp
{
    public static string Of(AppRecord a) => Hash(JsonSerializer.Serialize(new { a.F, a.Extra, a.Origin, a.UpdatedAt, a.UpdatedBy, a.VersionFrom, a.VersionAt, a.VersionReleaseId }));

    public static string Of(Customer c) => Hash(JsonSerializer.Serialize(c));

    /// <summary>true, wenn gespeichert werden darf: kein Stempel mitgeschickt oder er passt zum aktuellen Stand.</summary>
    public static bool Fits(string? sent, string current) => string.IsNullOrEmpty(sent) || sent == current;

    public static IResult Conflict(string what, string updatedBy) => Results.Json(new
    {
        message = $"{what} wurde inzwischen geändert" + (updatedBy.Length > 0 ? $" (zuletzt von {updatedBy})" : "") +
            ". Ihre Änderungen sind nicht gespeichert. Laden Sie neu und tragen Sie sie erneut ein.",
        conflict = true,
    }, statusCode: 409);

    private static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
}
