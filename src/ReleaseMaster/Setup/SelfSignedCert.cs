using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReleaseMaster.Setup;

/// <summary>Übergangszertifikat, damit ein Server sofort über HTTPS läuft. Browser warnen, bis ein echtes Zertifikat hinterlegt ist.</summary>
public static class SelfSignedCert
{
    public const string FileName = "selfsigned.pfx";

    public static (string Path, string Password) Create(string dataDir, IEnumerable<string> dnsNames)
    {
        var names = dnsNames.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        using var key = RSA.Create(3072);
        var req = new CertificateRequest($"CN={names[0]}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in names) san.AddDnsName(n);
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now.AddYears(2));

        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var path = System.IO.Path.Combine(dataDir, FileName);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
        return (path, password);
    }
}
