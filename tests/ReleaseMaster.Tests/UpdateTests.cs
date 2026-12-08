using System.Security.Cryptography;
using System.Text;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

public sealed class UpdateSignatureTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Directory.CreateTempSubdirectory("rm-upd-").FullName;

    public void Dispose() { _key.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Pem => _key.ExportSubjectPublicKeyInfoPem();

    private string Setup(string name, string content = "setup-bytes")
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Gueltige_Signatur_wird_angenommen()
    {
        var file = Setup("ReleaseMaster-1.2.3.msi");
        var sig = UpdateSignature.Sign(file, "1.2.3", _key);
        var r = UpdateSignature.Verify(file, sig, [Pem]);
        Assert.Equal("1.2.3", r.Version);
    }

    [Fact]
    public void Veraenderte_Datei_wird_abgelehnt()
    {
        var file = Setup("ReleaseMaster-1.2.3.msi");
        var sig = UpdateSignature.Sign(file, "1.2.3", _key);
        File.AppendAllText(file, "x");
        var e = Assert.Throws<UpdateException>(() => UpdateSignature.Verify(file, sig, [Pem]));
        Assert.Contains("Prüfsumme", e.Message);
    }

    [Fact]
    public void Fremder_Schluessel_wird_abgelehnt()
    {
        var file = Setup("ReleaseMaster-1.2.3.msi");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sig = UpdateSignature.Sign(file, "1.2.3", other);
        var e = Assert.Throws<UpdateException>(() => UpdateSignature.Verify(file, sig, [Pem]));
        Assert.Contains("Signatur", e.Message);
    }

    [Fact]
    public void Geaenderte_Version_in_der_Signaturdatei_wird_abgelehnt()
    {
        var file = Setup("ReleaseMaster-1.2.3.msi");
        var sig = UpdateSignature.Sign(file, "1.2.3", _key).Replace("\"1.2.3\"", "\"9.9.9\"");
        Assert.Throws<UpdateException>(() => UpdateSignature.Verify(file, sig, [Pem]));
    }

    [Fact]
    public void Umbenannte_Datei_wird_abgelehnt()
    {
        var file = Setup("ReleaseMaster-1.2.3.msi");
        var sig = UpdateSignature.Sign(file, "1.2.3", _key);
        var renamed = Path.Combine(_dir, "Anderes.msi");
        File.Move(file, renamed);
        Assert.Throws<UpdateException>(() => UpdateSignature.Verify(renamed, sig, [Pem]));
    }

    [Fact]
    public void Kaputte_Signaturdatei_wird_abgelehnt() =>
        Assert.Throws<UpdateException>(() => UpdateSignature.Verify(Setup("ReleaseMaster-1.2.3.msi"), "kein json", [Pem]));

    [Fact]
    public void Ohne_vertrauten_Schluessel_kein_Update() =>
        Assert.Throws<UpdateException>(() => UpdateSignature.Verify(Setup("ReleaseMaster-1.2.3.msi"),
            UpdateSignature.Sign(Path.Combine(_dir, "ReleaseMaster-1.2.3.msi"), "1.2.3", _key), []));
}

public sealed class UpdatePlatformTests
{
    [Theory]
    [InlineData("0.1.142", "0.1.150", true)]
    [InlineData("0.1.150", "0.1.150", false)]
    [InlineData("0.2.0", "0.1.999", false)]
    [InlineData("0.1.9", "0.1.10", true)]
    [InlineData("0.1.0.0", "0.1.1", true)]
    [InlineData("0.1.1", "kaputt", false)]
    public void Nur_hoehere_Versionen(string installed, string offered, bool newer) =>
        Assert.Equal(newer, UpdatePlatform.IsNewer(installed, offered));

    [Theory]
    [InlineData("windows", "x64", "1.2.3", "ReleaseMaster-1.2.3.msi")]
    [InlineData("macos", "arm64", "1.2.3", "ReleaseMaster-1.2.3-osx-arm64.pkg")]
    [InlineData("macos", "x64", "1.2.3", "ReleaseMaster-1.2.3-osx-x64.pkg")]
    public void Setup_Datei_passt_zur_Plattform(string os, string arch, string version, string expected) =>
        Assert.Equal(expected, UpdatePlatform.AssetName(os, arch, version));

    [Fact]
    public void Datei_fuer_andere_Plattform_wird_abgelehnt() =>
        Assert.False(UpdatePlatform.Matches("windows", "x64", "ReleaseMaster-1.2.3-osx-arm64.pkg", "1.2.3"));
}

public sealed class UpdateKeysTests
{
    [Fact]
    public void Eingebauter_Schluessel_ist_P256_und_lesbar()
    {
        var pem = Assert.Single(ReleaseMaster.Update.UpdateKeys.Embedded);
        using var key = System.Security.Cryptography.ECDsa.Create();
        key.ImportFromPem(pem);
        Assert.Equal(256, key.KeySize);
    }
}
