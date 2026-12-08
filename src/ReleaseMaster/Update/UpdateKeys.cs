namespace ReleaseMaster.Update;

/// <summary>
/// Öffentliche Schlüssel, denen Updates vertrauen. Der private Schlüssel liegt nur als GitHub-Secret UPDATE_SIGNING_KEY
/// beim Herausgeber. Weitere Schlüssel nur über config.json (Update:TrustedKeys), nie über die Oberfläche.
/// </summary>
public static class UpdateKeys
{
    /// <summary>Leer, solange der Herausgeber noch keinen Schlüssel erzeugt hat: dann sind Updates aus der App abgeschaltet.</summary>
    public static readonly string[] Embedded = [];

    public static string[] Trusted(IConfiguration cfg) =>
    [
        .. Embedded,
        .. cfg.GetSection("Update:TrustedKeys").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Contains("PUBLIC KEY", StringComparison.Ordinal)),
    ];
}
