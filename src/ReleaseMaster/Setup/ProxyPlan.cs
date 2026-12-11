using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace ReleaseMaster.Setup;

/// <summary>
/// Betrieb hinter einem Reverse Proxy (z. B. im Container): Der Proxy macht TLS, die Anwendung lauscht HTTP.
/// Angenommen werden nur Anfragen von den eingetragenen Proxy-Adressen, und nur solche, die der Proxy als HTTPS meldet.
/// So bringt ein versehentlich freigegebener Port den Dienst nicht ohne TLS ins Netz.
/// </summary>
public sealed record ProxyPlan(IReadOnlyList<IPAddress> Proxies, IReadOnlyList<IPNetwork> Networks)
{
    /// <summary>Konfiguration: <c>Server:BehindProxy</c> (true/false).</summary>
    public const string EnabledKey = "Server:BehindProxy";

    /// <summary>Konfiguration: Adressen oder Netze der Proxys, mit ; oder , getrennt, z. B. «172.30.0.0/24».</summary>
    public const string TrustedKey = "Server:TrustedProxies";

    public static bool Enabled(IConfiguration c) => bool.TryParse(c[EnabledKey], out var b) && b;

    /// <summary>Liest die Proxy-Adressen. null mit Fehlertext, wenn keine gültige Adresse angegeben ist.</summary>
    public static (ProxyPlan? Plan, string? Error) Parse(string? value)
    {
        var proxies = new List<IPAddress>();
        var networks = new List<IPNetwork>();
        foreach (var part in (value ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Contains('/'))
            {
                if (!IPNetwork.TryParse(part, out var net)) return (null, $"«{part}» ist kein gültiges Netz.");
                // Ein Netz wie 0.0.0.0/0 würde jedem erlauben, sich als Proxy auszugeben.
                if (net.PrefixLength < 8) return (null, $"Das Netz «{part}» ist zu gross für Proxy-Adressen.");
                networks.Add(net);
            }
            else if (IPAddress.TryParse(part, out var ip)) proxies.Add(Normalize(ip));
            else return (null, $"«{part}» ist keine gültige IP-Adresse.");
        }
        if (proxies.Count == 0 && networks.Count == 0)
            return (null, $"Für den Betrieb hinter einem Proxy fehlt {TrustedKey} (Adresse oder Netz des Proxys).");
        return (new ProxyPlan(proxies, networks), null);
    }

    public bool Trusts(IPAddress? remote)
    {
        if (remote is null) return false;
        var ip = Normalize(remote);
        return Proxies.Contains(ip) || Networks.Any(n => n.Contains(ip));
    }

    private static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    /// <summary>
    /// Baut die Prüfungen in die Pipeline ein, vor allem anderen: erst die Absenderadresse, dann X-Forwarded-For und
    /// -Proto auswerten, dann HTTPS verlangen. Den Host muss der Proxy unverändert weitergeben; X-Forwarded-Host wird
    /// bewusst nicht ausgewertet, er würde die Prüfung der erlaubten Namen (AllowedHosts) umgehen.
    /// </summary>
    public void UseIn(IApplicationBuilder app)
    {
        app.Use(async (ctx, next) =>
        {
            if (!IsLocalHealthCheck(ctx) && !Trusts(ctx.Connection.RemoteIpAddress))
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync("Zugriff nur über den Reverse Proxy.");
                return;
            }
            await next();
        });
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var ip in Proxies) options.KnownProxies.Add(ip);
        foreach (var net in Networks) options.KnownIPNetworks.Add(net);
        app.UseForwardedHeaders(options);
        app.Use(async (ctx, next) =>
        {
            // Der Proxy muss HTTPS melden: sonst gingen Anmeldung und Cookies ohne Verschlüsselung über das Netz.
            if (!ctx.Request.IsHttps && !IsLocalHealthCheck(ctx))
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync("Nur über HTTPS: Der Proxy muss X-Forwarded-Proto: https senden.");
                return;
            }
            await next();
        });
    }

    /// <summary>Die Zustandsabfrage aus dem Container selbst (HEALTHCHECK) kommt ohne Proxy.</summary>
    public static bool IsLocalHealthCheck(HttpContext ctx) =>
        ctx.Request.Path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
        && ctx.Connection.RemoteIpAddress is { } r && IPAddress.IsLoopback(r);
}
