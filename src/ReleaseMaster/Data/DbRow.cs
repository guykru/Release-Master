using System.Collections;
using System.Data.Common;
using System.Globalization;

namespace ReleaseMaster.Data;

/// <summary>
/// Liest eine Zeile von SQL Server so, wie der Code es von SQLite kennt: Ganzzahlen kommen als long an, auch wenn
/// SQL Server einen Ausdruck wie <c>CASE … THEN 1</c> als int liefert, und GetString gibt Zahlen als Text zurück.
/// </summary>
public sealed class DbRow(DbDataReader inner) : DbDataReader
{
    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override int Depth => inner.Depth;
    public override int FieldCount => inner.FieldCount;
    public override bool HasRows => inner.HasRows;
    public override bool IsClosed => inner.IsClosed;
    public override int RecordsAffected => inner.RecordsAffected;

    public override bool GetBoolean(int ordinal) => System.Convert.ToBoolean(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override byte GetByte(int ordinal) => System.Convert.ToByte(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
    public override char GetChar(int ordinal) => inner.GetChar(ordinal);
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
    public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
    public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
    public override decimal GetDecimal(int ordinal) => System.Convert.ToDecimal(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override double GetDouble(int ordinal) => System.Convert.ToDouble(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override Type GetFieldType(int ordinal) => Normalize(inner.GetFieldType(ordinal));
    public override float GetFloat(int ordinal) => System.Convert.ToSingle(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
    public override short GetInt16(int ordinal) => System.Convert.ToInt16(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override int GetInt32(int ordinal) => System.Convert.ToInt32(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override long GetInt64(int ordinal) => System.Convert.ToInt64(inner.GetValue(ordinal), CultureInfo.InvariantCulture);
    public override string GetName(int ordinal) => inner.GetName(ordinal);
    public override int GetOrdinal(string name) => inner.GetOrdinal(name);

    public override string GetString(int ordinal) => inner.GetValue(ordinal) switch
    {
        string s => s,
        DBNull => inner.GetString(ordinal), // gleiche Ausnahme wie sonst bei NULL
        var v => System.Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };

    public override object GetValue(int ordinal) => Normalize(inner.GetValue(ordinal));

    public override int GetValues(object[] values)
    {
        var n = inner.GetValues(values);
        for (var i = 0; i < n; i++) values[i] = Normalize(values[i]);
        return n;
    }

    public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
    public override bool NextResult() => inner.NextResult();
    public override bool Read() => inner.Read();
    public override IEnumerator GetEnumerator() => ((IEnumerable)inner).GetEnumerator();
    public override void Close() => inner.Close();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Ganzzahlen als long, wie SQLite sie liefert.</summary>
    public static object Normalize(object value) => value switch
    {
        int i => (long)i,
        short s => (long)s,
        byte b => (long)b,
        bool b => b ? 1L : 0L,
        _ => value,
    };

    private static Type Normalize(Type t) => t == typeof(int) || t == typeof(short) || t == typeof(byte) || t == typeof(bool) ? typeof(long) : t;
}
