using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace ReleaseMaster.Domain;

/// <summary>
/// Liest XML aus Word- und Excel-Dateien mit festen Grenzen. Eine kleine ZIP-Datei kann sich auf viele Gigabyte
/// entpacken oder Zellen in Spalte «ZZZZZZ» nennen; ohne Grenzen bringt eine einzige solche Datei den Dienst zum Stehen.
/// </summary>
public static class OfficeXml
{
    /// <summary>Entpackte Grösse eines Teils. Ein Blatt mit 5000 Zeilen und 200 Spalten bleibt weit darunter.</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;
    /// <summary>Letzte Spalte in Excel ist XFD.</summary>
    public const int MaxColumns = 16384;
    /// <summary>Zellen, die beim Lesen eines Blatts höchstens im Speicher gehalten werden.</summary>
    public const int MaxCells = 2_000_000;

    public static ImportException TooLarge() =>
        new("Die Datei ist zu gross oder ungewöhnlich aufgebaut. Bitte nur den benötigten Bereich in eine neue Datei kopieren.");

    public static XDocument Load(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxPartBytes) throw TooLarge();
        using var raw = entry.Open();
        using var limited = new LimitedStream(raw, MaxPartBytes);
        using var reader = XmlReader.Create(limited, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    /// <summary>Die angegebene Grösse im ZIP kann gelogen sein, deshalb zählt der Strom selbst mit.</summary>
    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if ((_read += n) > max) throw TooLarge();
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
