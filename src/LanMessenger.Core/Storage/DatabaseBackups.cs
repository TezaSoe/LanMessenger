using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace LanMessenger.Core.Storage;

/// <summary>One-off database copies taken before a migration touches an existing store.</summary>
public static class DatabaseBackups
{
    /// <summary>The backup taken before the PersistTransferOffers migration is applied.</summary>
    public const string BackupBeforePersistTransferOffers = "lanmessenger-backup-before-PersistTransferOffers.db";

    /// <summary>
    /// Makes one backup copy of the database in the data folder with SQLite's own <c>VACUUM INTO</c>,
    /// but only when a migration is actually pending on an existing (non-empty) database. An existing
    /// backup from an earlier start is kept. Returns null on success, or a short reason when the
    /// backup could not be made — a failed backup warns but never blocks the start.
    /// </summary>
    public static async Task<string?> BackUpBeforeMigrationAsync(IDbContextFactory<MessengerDbContext> factory,
        string dataDirectory, string backupFileName, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // No pending migrations means nothing is about to change: no backup, no matter how many
        // times the app starts. A brand-new database file (created empty by this check) is skipped too.
        var pending = (await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        if (pending.Count == 0)
            return null;
        var databasePath = db.Database.GetConnectionString()?
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .FirstOrDefault(p => p.Length == 2 && p[0].Equals("Data Source", StringComparison.OrdinalIgnoreCase))
            ?[1];
        if (string.IsNullOrEmpty(databasePath) || !File.Exists(databasePath) || new FileInfo(databasePath).Length == 0)
            return null;

        var backupPath = Path.Combine(dataDirectory, backupFileName);
        var connectionString = db.Database.GetConnectionString();
        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = $"VACUUM INTO {Quote(backupPath)}";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    private static string Quote(string path) => "'" + path.Replace("'", "''") + "'";
}
