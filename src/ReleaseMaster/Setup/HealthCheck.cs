namespace ReleaseMaster.Setup;

/// <summary>
/// <c>ReleaseMaster healthcheck</c>: fragt den laufenden Dienst über 127.0.0.1 nach /api/health. Für den HEALTHCHECK
/// im Container, der weder curl noch eine Shell enthält. Rückgabe 0 = gesund.
/// </summary>
public static class HealthCheck
{
    public static int Run(string dataDir, TextWriter output)
    {
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();
        AppConfig.AddTo(builder, AppConfig.PathIn(dataDir));
        var cfg = builder.Build();
        // Ein zweites Build() ginge nicht: die Quelle aus config.json ist ein Stream, der nur einmal gelesen wird.
        var withSecrets = new ConfigurationBuilder().AddConfiguration(cfg).AddInMemoryCollection(SecretFiles.Read(cfg)).Build();
        var plan = ListenPlan.Resolve(withSecrets, AuthSupport.Available, _ => null);
        var url = $"{(plan.Certificate is null ? "http" : "https")}://127.0.0.1:{plan.Port}/api/health";
        // Nur die eigene Adresse 127.0.0.1: Das Zertifikat lautet auf den Servernamen, nicht auf diese Adresse.
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            // Die Prüfung der erlaubten Namen (AllowedHosts) gilt auch hier: einen davon als Host nennen.
            if (HostFor(withSecrets["AllowedHosts"]) is { } host) req.Headers.Host = host;
            using var res = http.Send(req);
            output.WriteLine($"{url}: {(int)res.StatusCode}");
            return res.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            output.WriteLine($"{url}: {e.Message}");
            return 1;
        }
    }

    /// <summary>Erster erlaubter Name; bei «*.firma.ch» ein Name darunter. null: keine Einschränkung angegeben.</summary>
    public static string? HostFor(string? allowedHosts)
    {
        var first = (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first is null or "*" ? null : first.StartsWith("*.", StringComparison.Ordinal) ? "health" + first[1..] : first;
    }
}
