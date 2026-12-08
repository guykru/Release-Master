using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReleaseMaster.Update;

public sealed class UpdateException(string message) : Exception(message);

public sealed record UpdateSignatureInfo(string File, string Version, string Sha256);

/// <summary>
/// Signaturdatei (.sig) für Setup-Dateien: JSON mit file, version, sha256, signature.
/// Signiert wird «ReleaseMaster-Update\n{file}\n{version}\n{sha256}» mit ECDSA P-256 / SHA-256 (DER, Base64).
/// </summary>
public static class UpdateSignature
{
    private sealed record SigFile(string? File, string? Version, string? Sha256, string? Signature);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static byte[] Message(string file, string version, string sha256) =>
        Encoding.UTF8.GetBytes($"ReleaseMaster-Update\n{file}\n{version}\n{sha256}");

    public static string Sha256Of(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    public static string Sign(string path, string version, ECDsa key)
    {
        var name = Path.GetFileName(path);
        var sha = Sha256Of(path);
        var sig = key.SignData(Message(name, version, sha), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.Serialize(new SigFile(name, version, sha, Convert.ToBase64String(sig)), Json);
    }

    /// <summary>Liest die Angaben der Signaturdatei, ohne sie zu prüfen.</summary>
    public static UpdateSignatureInfo Read(string sigJson)
    {
        var s = Parse(sigJson);
        return new UpdateSignatureInfo(s.File!, s.Version!, s.Sha256!.ToLowerInvariant());
    }

    private static SigFile Parse(string sigJson)
    {
        SigFile? s;
        try { s = JsonSerializer.Deserialize<SigFile>(sigJson, Json); }
        catch (JsonException) { throw new UpdateException("Die Signaturdatei ist ungültig."); }
        if (s is null || string.IsNullOrEmpty(s.File) || string.IsNullOrEmpty(s.Version) ||
            string.IsNullOrEmpty(s.Sha256) || string.IsNullOrEmpty(s.Signature))
            throw new UpdateException("Die Signaturdatei ist unvollständig.");
        return s;
    }

    public static UpdateSignatureInfo Verify(string path, string sigJson, IReadOnlyCollection<string> trustedPems)
    {
        if (trustedPems.Count == 0)
            throw new UpdateException("Kein vertrauter Update-Schlüssel eingerichtet. Updates sind deshalb abgeschaltet.");

        var s = Parse(sigJson);
        byte[] signature;
        try { signature = Convert.FromBase64String(s.Signature!); }
        catch (FormatException) { throw new UpdateException("Die Signaturdatei ist ungültig."); }

        if (!string.Equals(s.File, Path.GetFileName(path), StringComparison.Ordinal))
            throw new UpdateException($"Die Signatur gehört zu «{s.File}», nicht zu «{Path.GetFileName(path)}».");

        var message = Message(s.File!, s.Version!, s.Sha256!);
        var ok = false;
        foreach (var pem in trustedPems)
        {
            try
            {
                using var key = ECDsa.Create();
                key.ImportFromPem(pem);
                if (key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) { ok = true; break; }
            }
            catch (Exception e) when (e is ArgumentException or CryptographicException) { }
        }
        if (!ok) throw new UpdateException("Die Signatur ist ungültig oder stammt nicht von einem vertrauten Schlüssel.");

        if (!string.Equals(Sha256Of(path), s.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Die Prüfsumme der Setup-Datei stimmt nicht. Die Datei ist beschädigt oder verändert.");

        return new UpdateSignatureInfo(s.File!, s.Version!, s.Sha256!.ToLowerInvariant());
    }
}
