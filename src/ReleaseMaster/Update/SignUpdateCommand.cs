using System.Security.Cryptography;

namespace ReleaseMaster.Update;

/// <summary>
/// <c>ReleaseMaster sign-update &lt;Datei&gt; &lt;Version&gt;</c>: schreibt &lt;Datei&gt;.sig. Der private Schlüssel (PEM)
/// kommt aus der Umgebungsvariable RM_UPDATE_SIGNING_KEY, nie aus der Befehlszeile.
/// </summary>
public static class SignUpdateCommand
{
    public const string KeyVariable = "RM_UPDATE_SIGNING_KEY";

    public static int Run(string[] args, string? keyPem, TextWriter output)
    {
        if (args.Length != 3)
        {
            output.WriteLine("Aufruf: ReleaseMaster sign-update <Setup-Datei> <Version>   (Schlüssel in " + KeyVariable + ")");
            return 2;
        }
        var (file, version) = (args[1], args[2].TrimStart('v', 'V'));
        if (!File.Exists(file)) { output.WriteLine($"Datei nicht gefunden: {file}"); return 1; }
        if (!UpdatePlatform.IsValidVersion(version)) { output.WriteLine($"Ungültige Version: {version}"); return 1; }
        if (string.IsNullOrWhiteSpace(keyPem)) { output.WriteLine($"Kein Schlüssel: Umgebungsvariable {KeyVariable} ist leer."); return 1; }
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(keyPem);
            if (key.KeySize != 256) { output.WriteLine("Der Schlüssel muss ECDSA P-256 sein."); return 1; }
            File.WriteAllText(file + ".sig", UpdateSignature.Sign(file, version, key));
            output.WriteLine($"Signiert: {Path.GetFileName(file)} {version}");
            return 0;
        }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            output.WriteLine($"Der Schlüssel ist ungültig: {e.Message}");
            return 1;
        }
    }
}
