using System.Security.Cryptography;

namespace ReleaseMaster.Auth;

/// <summary>Passwörter eigener Benutzer, gespeichert als PBKDF2-SHA256 mit Salz.</summary>
public static class Passwords
{
    private const int Iterations = 210_000, SaltBytes = 16, HashBytes = 32;
    public const int MinLength = 12;

    /// <summary>Hash eines zufälligen Passworts, gegen den Anmeldungen für unbekannte Konten geprüft werden.</summary>
    public static readonly string Dummy = Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
