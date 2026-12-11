namespace ReleaseMaster.Setup;

/// <summary>
/// Geheimnisse aus Dateien (Docker- und Kubernetes-Secrets): Ein Schlüssel mit der Endung _FILE nennt eine Datei,
/// deren Inhalt als Wert ohne die Endung gilt. Beispiel: Auth__Oidc__ClientSecret_FILE=/run/secrets/oidc.
/// So steht das Geheimnis nicht in einer Umgebungsvariablen, die mit «docker inspect» lesbar ist.
/// </summary>
public static class SecretFiles
{
    public const string Suffix = "_FILE";

    /// <summary>
    /// Nur diese Schlüssel: Andere Programme kennen eigene *_FILE-Variablen (PIP_CONFIG_FILE, SSL_CERT_FILE …), die
    /// weder gelesen noch ein Startfehler sein sollen.
    /// </summary>
    public static readonly string[] Keys = ["Auth:Oidc:ClientSecret", "Https:CertificatePassword", "Database:Password"];

    /// <summary>Liest die *_FILE-Angaben. Fehlt eine Datei, startet die Anwendung nicht (sonst liefe sie ohne Geheimnis).</summary>
    public static int AddTo(IConfigurationBuilder builder, IConfiguration current)
    {
        var values = Read(current);
        if (values.Count > 0) builder.Add(new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = values });
        return values.Count;
    }

    public static Dictionary<string, string?> Read(IConfiguration current)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in Keys)
        {
            var key = target + Suffix;
            if (current[key] is not { Length: > 0 } path) continue;
            if (!File.Exists(path)) throw new InvalidOperationException($"Die Datei für {key} fehlt: {path}");
            values[target] = File.ReadAllText(path).TrimEnd('\r', '\n');
        }
        return values;
    }
}
