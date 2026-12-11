using Microsoft.Data.SqlClient;

namespace ReleaseMaster.Tests;

/// <summary>Legt für Tests eigene Datenbanken auf einem SQL Server an und räumt sie wieder ab.</summary>
public static class TestSqlServer
{
    public static string CreateDatabase(string master)
    {
        var name = "rmt_" + Guid.NewGuid().ToString("N")[..16];
        using (var c = new SqlConnection(master))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{name}]";
            cmd.ExecuteNonQuery();
        }
        return new SqlConnectionStringBuilder(master) { InitialCatalog = name }.ConnectionString;
    }

    public static void DropDatabase(string master, string connection)
    {
        var name = new SqlConnectionStringBuilder(connection).InitialCatalog;
        SqlConnection.ClearAllPools();
        try
        {
            using var c = new SqlConnection(master);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]";
            cmd.ExecuteNonQuery();
        }
        catch (SqlException) { }
    }
}
