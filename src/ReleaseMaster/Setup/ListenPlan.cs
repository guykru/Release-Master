using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReleaseMaster.Setup;

/// <summary>Ob die Anwendung jede Anfrage an /api nur nach erfolgreicher Anmeldung beantwortet.</summary>
public static class AuthSupport
{
    // Auf true setzen, sobald die Anmeldung für alle /api-Aufrufe erzwungen wird. Erst dann ist ein Server im Netz erreichbar.
    public const bool Available = false;
}

/// <summary>Wo und wie Kestrel lauscht, abgeleitet aus der Konfiguration.</summary>
public sealed record ListenPlan(bool AnyIp, int Port, X509Certificate2? Certificate, string? Warning)
{
    public static ListenPlan Resolve(IConfiguration c, bool authAvailable, Func<string, X509Certificate2?> loadByThumbprint)
    {
        var isServer = string.Equals(c["Server:Mode"], "Server", StringComparison.OrdinalIgnoreCase);
        var port = int.TryParse(c["Server:Port"], out var p) && p is >= 1 and <= 65535
            ? p
            : isServer ? ConfigureCommand.ServerPort : ConfigureCommand.DesktopPort;
        if (!isServer) return new(false, port, null, null);

        var (cert, error) = LoadCertificate(c, loadByThumbprint);
        if (cert is null)
            return new(false, ConfigureCommand.DesktopPort, null,
                $"Servermodus, aber kein nutzbares HTTPS-Zertifikat: {error} Der Dienst ist nur lokal über http://127.0.0.1:{ConfigureCommand.DesktopPort} erreichbar.");
        if (!authAvailable)
            return new(false, port, cert,
                $"Servermodus: Die Anmeldung ist in dieser Version noch nicht verfügbar. Der Dienst ist deshalb nur lokal über https://127.0.0.1:{port} erreichbar.");
        return new(true, port, cert, null);
    }

    private static (X509Certificate2? Cert, string? Error) LoadCertificate(IConfiguration c, Func<string, X509Certificate2?> loadByThumbprint)
    {
        var thumbprint = c["Https:CertificateThumbprint"];
        if (!string.IsNullOrEmpty(thumbprint))
        {
            var cert = loadByThumbprint(thumbprint);
            return cert is { HasPrivateKey: true }
                ? (cert, null)
                : (null, $"Zertifikat {thumbprint} fehlt im Speicher oder hat keinen privaten Schlüssel.");
        }
        var path = c["Https:CertificatePath"];
        if (string.IsNullOrEmpty(path)) return (null, "Es ist kein Zertifikat angegeben.");
        if (!File.Exists(path)) return (null, $"Zertifikatsdatei {path} wurde nicht gefunden.");
        try
        {
            // Kein EphemeralKeySet: Windows (SChannel) kann TLS nur mit einem gespeicherten Schlüssel anbieten.
            var cert = new X509Certificate2(path, c["Https:CertificatePassword"]);
            return cert.HasPrivateKey ? (cert, null) : (null, $"Zertifikatsdatei {path} enthält keinen privaten Schlüssel.");
        }
        catch (CryptographicException e)
        {
            return (null, $"Zertifikatsdatei {path} liess sich nicht öffnen ({e.Message}).");
        }
    }
}
