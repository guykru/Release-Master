using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReleaseMaster.Setup;

/// <summary>Ob die Anwendung jede Anfrage an /api nur nach erfolgreicher Anmeldung beantwortet.</summary>
public static class AuthSupport
{
    // Die Anmeldung wird für alle /api-Aufrufe ausser health, auth/* und setup erzwungen (siehe Auth/AuthSetup.cs).
    // Nur deshalb darf ein Server im Netz erreichbar sein; wer das abschaltet, muss hier false setzen.
    public const bool Available = true;
}

/// <summary>Wo und wie Kestrel lauscht, abgeleitet aus der Konfiguration.</summary>
public sealed record ListenPlan(bool AnyIp, int Port, X509Certificate2? Certificate, string? Warning)
{
    /// <summary>Im Servermodus ohne Anmeldung darf auch eine von Hand gesetzte «Urls» den Dienst nicht ins Netz bringen.</summary>
    public bool UrlsIgnored { get; init; }

    /// <summary>Hinter einem Reverse Proxy: HTTP ohne eigenes Zertifikat, nur für diese Proxys (sonst null).</summary>
    public ProxyPlan? Proxy { get; init; }

    /// <summary>Standardport hinter einem Proxy (im Container darf ein Benutzer ohne root keine Ports unter 1024 öffnen).</summary>
    public const int ProxyPort = 8080;

    public static ListenPlan Resolve(IConfiguration c, bool authAvailable, Func<string, X509Certificate2?> loadByThumbprint)
    {
        var isServer = string.Equals(c["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase);
        var behindProxy = isServer && ProxyPlan.Enabled(c);
        var port = int.TryParse(c["Server:Port"], out var p) && p is >= 1 and <= 65535
            ? p
            : behindProxy ? ProxyPort : isServer ? ConfigureCommand.ServerPort : ConfigureCommand.DesktopPort;
        if (!isServer) return new(false, port, null, null);
        if (behindProxy) return ResolveProxy(c, port, authAvailable);
        if (!authAvailable) return ResolveServer(c, port, false, loadByThumbprint) with { UrlsIgnored = true };
        return ResolveServer(c, port, true, loadByThumbprint);
    }

    private static ListenPlan ResolveProxy(IConfiguration c, int port, bool authAvailable)
    {
        var (proxy, error) = ProxyPlan.Parse(c[ProxyPlan.TrustedKey]);
        if (proxy is null)
            return new(false, ConfigureCommand.DesktopPort, null,
                $"Servermodus hinter Proxy, aber {error} Der Dienst ist nur lokal über http://127.0.0.1:{ConfigureCommand.DesktopPort} erreichbar.");
        if (!authAvailable)
            return new(false, port, null,
                $"Servermodus: Die Anmeldung ist in dieser Version noch nicht verfügbar. Der Dienst ist deshalb nur lokal über http://127.0.0.1:{port} erreichbar.")
            { UrlsIgnored = true };
        return new(true, port, null, null) { Proxy = proxy };
    }

    private static ListenPlan ResolveServer(IConfiguration c, int port, bool authAvailable, Func<string, X509Certificate2?> loadByThumbprint)
    {

        var (cert, error) = LoadCertificate(c, loadByThumbprint);
        if (cert is null)
            return new(false, ConfigureCommand.DesktopPort, null,
                $"Servermodus, aber kein nutzbares HTTPS-Zertifikat: {error} Der Dienst ist nur lokal über http://127.0.0.1:{ConfigureCommand.DesktopPort} erreichbar.");
        if (!authAvailable)
            return new(false, port, cert,
                $"Servermodus: Die Anmeldung ist in dieser Version noch nicht verfügbar. Der Dienst ist deshalb nur lokal über https://127.0.0.1:{port} erreichbar.");
        var expiry = cert.NotAfter < DateTime.Now.AddDays(30)
            ? $"Das HTTPS-Zertifikat läuft am {cert.NotAfter:dd.MM.yyyy} ab. Bitte rechtzeitig ersetzen."
            : null;
        return new(true, port, cert, expiry);
    }

    /// <summary>Anfang der Warnung, wenn das Dienstkonto den privaten Schlüssel nicht lesen darf.</summary>
    public const string KeyAccessDenied = "Kein Zugriff auf den privaten Schlüssel von Zertifikat";

    private static (X509Certificate2? Cert, string? Error) LoadCertificate(IConfiguration c, Func<string, X509Certificate2?> loadByThumbprint)
    {
        var thumbprint = c["Https:CertificateThumbprint"];
        if (!string.IsNullOrEmpty(thumbprint))
        {
            var cert = loadByThumbprint(thumbprint);
            if (cert is not { HasPrivateKey: true }) return (null, $"Zertifikat {thumbprint} fehlt im Speicher oder hat keinen privaten Schlüssel.");
            // Der Dienst läuft unter einem eigenen Konto: Nach einer Erneuerung fehlt ihm oft das Leserecht auf den Schlüssel.
            try { using var key = (AsymmetricAlgorithm?)cert.GetRSAPrivateKey() ?? cert.GetECDsaPrivateKey(); }
            catch (CryptographicException e)
            {
                return (null, $"{KeyAccessDenied} {thumbprint} ({e.Message}). Der Update-Helfer trägt das Recht nach und startet den Dienst neu.");
            }
            return (cert, null);
        }
        var path = c["Https:CertificatePath"];
        if (string.IsNullOrEmpty(path)) return (null, "Es ist kein Zertifikat angegeben.");
        if (!File.Exists(path)) return (null, $"Zertifikatsdatei {path} wurde nicht gefunden.");
        try
        {
            // Kein EphemeralKeySet: Windows (SChannel) kann TLS nur mit einem gespeicherten Schlüssel anbieten.
            var cert = X509CertificateLoader.LoadPkcs12FromFile(path, c["Https:CertificatePassword"]);
            return cert.HasPrivateKey ? (cert, null) : (null, $"Zertifikatsdatei {path} enthält keinen privaten Schlüssel.");
        }
        catch (CryptographicException e)
        {
            return (null, $"Zertifikatsdatei {path} liess sich nicht öffnen ({e.Message}).");
        }
    }
}
