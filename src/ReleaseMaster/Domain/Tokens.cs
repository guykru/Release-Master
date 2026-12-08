using System.Security.Cryptography;
using System.Text;

namespace ReleaseMaster.Domain;

/// <summary>Zugangslinks für Empfänger und Prüfer. In der Datenbank steht nur der SHA-256-Wert.</summary>
public static class Tokens
{
    public const string Header = "X-Access-Token";

    public static (string Token, string Hash) New()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (token, Hash(token));
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Hash des Tokens aus der Anfrage, oder null, wenn keiner mitkam.</summary>
    public static string? FromRequest(HttpContext ctx) =>
        ctx.Request.Headers[Header].ToString() is { Length: >= 20 and <= 200 } t ? Hash(t) : null;
}
