namespace ReleaseMaster.Update;

/// <summary>
/// Öffentliche Schlüssel, denen Updates vertrauen. Der private Schlüssel liegt nur als GitHub-Secret UPDATE_SIGNING_KEY
/// beim Herausgeber. Weitere Schlüssel nur über config.json (Update:TrustedKeys), nie über die Oberfläche.
/// </summary>
public static class UpdateKeys
{
    /// <summary>Update-Schlüssel des Herausgebers (seit 08.12.2026). Der private Teil ist das Secret UPDATE_SIGNING_KEY.</summary>
    public static readonly string[] Embedded =
    [
        """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEZf8LMzHFK7RSYYKUmckLJCHD9+HR
        hrmDci7KJ3cFc7eqf+327zJKVsQNKtieOyRR103EGLHnrvZdDVteXCk6vQ==
        -----END PUBLIC KEY-----
        """,
    ];

    public static string[] Trusted(IConfiguration cfg) =>
    [
        .. Embedded,
        .. cfg.GetSection("Update:TrustedKeys").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Contains("PUBLIC KEY", StringComparison.Ordinal)),
    ];
}
