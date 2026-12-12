using Microsoft.AspNetCore.DataProtection;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Data;

/// <summary>Liest die Angaben zur Datenbank aus der Konfiguration und entschlüsselt dabei das Passwort eines SQL-Logins.</summary>
public static class DbConfig
{
    public const string PasswordPurpose = "ReleaseMaster.Database.Password";

    /// <summary>
    /// Gleicher Schlüsselbund wie die Anwendung (Datenverzeichnis\keys, unter Windows mit DPAPI des Computers geschützt).
    /// So kann das Setup verschlüsseln und der Dienst entschlüsseln.
    /// </summary>
    public static IDataProtector Protector(string dataDir) =>
        DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataDir, "keys")), b =>
        {
            b.SetApplicationName("ReleaseMaster");
            if (OperatingSystem.IsWindows()) b.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }).CreateProtector(PasswordPurpose);

    public static DbSettings Load(IConfiguration config, string dataDir) =>
        DbSettings.From(config, dataDir, enc => Protector(dataDir).Unprotect(enc));

    /// <summary>Für Befehle ausserhalb des Dienstes (admin, sicherung, health): config.json, Umgebung, Secret-Dateien.</summary>
    public static DbSettings Load(string dataDir)
    {
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();
        AppConfig.AddTo(builder, AppConfig.PathIn(dataDir));
        var config = builder.Build();
        var secrets = SecretFiles.Read(config);
        if (secrets.Count > 0) config = new ConfigurationBuilder().AddConfiguration(config).AddInMemoryCollection(secrets).Build();
        return Load(config, dataDir);
    }

    /// <summary>Öffnet die eingestellte Datenbank (für Befehle ausserhalb des Dienstes).</summary>
    public static Db Open(string dataDir) => new(Load(dataDir), pooling: false);
}
