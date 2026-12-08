using System.Security.Cryptography;
using ReleaseMaster.Backup;

namespace ReleaseMaster.Tests;

public sealed class BackupFileTests
{
    private static readonly byte[] Data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 123);

    private static byte[] Pack(byte[] data, string? password)
    {
        using var output = new MemoryStream();
        BackupFile.Write(new MemoryStream(data), output, password);
        return output.ToArray();
    }

    private static byte[] Unpack(byte[] file, string? password)
    {
        using var output = new MemoryStream();
        BackupFile.Read(new MemoryStream(file), output, password);
        return output.ToArray();
    }

    [Fact]
    public void Rundlauf_ohne_Passwort()
    {
        var file = Pack(Data, null);
        Assert.False(BackupFile.IsEncrypted(new MemoryStream(file)));
        Assert.Equal(Data, Unpack(file, null));
    }

    [Fact]
    public void Rundlauf_mit_Passwort_und_Inhalt_nicht_lesbar()
    {
        var file = Pack(Data, "ein-langes-passwort");
        Assert.True(BackupFile.IsEncrypted(new MemoryStream(file)));
        Assert.Equal(-1, file.AsSpan().IndexOf(Data.AsSpan(0, 64)));
        Assert.Equal(Data, Unpack(file, "ein-langes-passwort"));
    }

    [Fact]
    public void Falsches_Passwort_wird_gemeldet()
    {
        var e = Assert.Throws<BackupException>(() => Unpack(Pack(Data, "ein-langes-passwort"), "ein-anderes-passwort"));
        Assert.Contains("Passwort stimmt nicht", e.Message);
    }

    [Fact]
    public void Verschluesselt_ohne_Passwort_wird_gemeldet()
    {
        var e = Assert.Throws<BackupException>(() => Unpack(Pack(Data, "ein-langes-passwort"), null));
        Assert.Contains("Passwort", e.Message);
    }

    [Fact]
    public void Abgeschnittene_Datei_wird_erkannt()
    {
        var file = Pack(Data, "ein-langes-passwort");
        // Genau an einer Blockgrenze abschneiden: der Rest wäre für sich gültig.
        var cut = file.Length - (Data.Length % BackupFile.BlockSize) - 4 - 16;
        Assert.Throws<BackupException>(() => Unpack(file[..cut], "ein-langes-passwort"));
        Assert.Throws<BackupException>(() => Unpack(file[..(file.Length - 5)], "ein-langes-passwort"));
    }

    [Fact]
    public void Vertauschte_Bloecke_werden_erkannt()
    {
        var data = RandomNumberGenerator.GetBytes(3 * BackupFile.BlockSize);
        var file = Pack(data, "ein-langes-passwort");
        var header = file.Length - 3 * (4 + BackupFile.BlockSize + 16);
        var block = 4 + BackupFile.BlockSize + 16;
        var swapped = (byte[])file.Clone();
        Array.Copy(file, header, swapped, header + block, block);
        Array.Copy(file, header + block, swapped, header, block);
        Assert.Throws<BackupException>(() => Unpack(swapped, "ein-langes-passwort"));
    }

    [Fact]
    public void Fremde_Datei_wird_abgelehnt()
    {
        var e = Assert.Throws<BackupException>(() => Unpack("PK\u0003\u0004 irgendwas"u8.ToArray(), null));
        Assert.Contains("keine Sicherung von Release Master", e.Message);
    }

    [Fact]
    public void Zu_kurzes_Passwort_wird_abgelehnt() =>
        Assert.Throws<BackupException>(() => Pack(Data, "kurz"));
}
