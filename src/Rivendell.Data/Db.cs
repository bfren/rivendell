using System.Globalization;
using Microsoft.Data.Sqlite;
using Wrap;

namespace Rivendell.Data;

/// <summary>
/// SQLite access: plain ADO.NET with hand-written mapping (no reflection, AOT-safe).
/// </summary>
public static class Db
{
    /// <summary>
    /// Initialises the bundled native SQLite library explicitly, so nothing relies on
    /// reflection to find it. Call once at start-up.
    /// </summary>
    public static void Init() =>
        SQLitePCL.Batteries_V2.Init();

    /// <summary>
    /// The SQLite library version — proves the native library loads.
    /// </summary>
    public static async Task<Result<string>> VersionAsync(string connectionString, CancellationToken ct)
    {
        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);

            await using var command = connection.CreateCommand();
            command.CommandText = "select sqlite_version();";

            return Convert.ToString(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch (SqliteException e)
        {
            return R.Fail("SQLite error: " + e.Message);
        }
    }
}
