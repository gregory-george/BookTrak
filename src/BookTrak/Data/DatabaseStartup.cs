using BookTrak.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BookTrak.Data;

/// <summary>
/// Startup sequence: back up the existing DB (+ config.json) BEFORE migrating, then migrate,
/// then prune old backups. At most one backup is created per calendar day. Backing up first means
/// a bad migration never destroys the only copy.
/// </summary>
internal static class DatabaseStartup
{
    private const int MaxBackups = 10;

    public static void BackupAndMigrate(IDbContextFactory<BookTrakContext> contextFactory)
    {
        CreateBackup(replaceToday: false);

        using var context = contextFactory.CreateDbContext();
        context.Database.Migrate();
    }

    /// <summary>Copies BookTrak.db (+ config.json) to backups/ with a yyyyMMdd suffix and prunes
    /// anything past the last 10. There is at most one backup per calendar day: startup keeps the
    /// one it finds, while the settings page's "Back up now" button replaces it with the current
    /// data. Returns false if there's no database yet, or today's backup exists and was kept.</summary>
    public static bool CreateBackup(bool replaceToday) =>
        CreateBackup(AppPaths.DatabaseFile, AppPaths.ConfigFile, AppPaths.BackupsDirectory, replaceToday);

    internal static bool CreateBackup(string databaseFile, string configFile, string backupsDirectory, bool replaceToday)
    {
        if (!File.Exists(databaseFile))
        {
            return false; // first run — nothing to back up yet, Migrate() will create the db
        }

        Directory.CreateDirectory(backupsDirectory);
        var datestamp = DateTime.UtcNow.ToString("yyyyMMdd");

        var dbDest = Path.Combine(backupsDirectory, $"BookTrak_{datestamp}.db");
        if (File.Exists(dbDest) && !replaceToday)
        {
            return false; // already backed up today
        }

        CopyDatabase(databaseFile, dbDest);

        if (File.Exists(configFile))
        {
            File.Copy(configFile, Path.Combine(backupsDirectory, $"config_{datestamp}.json"), overwrite: true);
        }

        PruneByPattern(backupsDirectory, "BookTrak_*.db");
        PruneByPattern(backupsDirectory, "config_*.json");
        return true;
    }

    /// <summary>Uses SQLite's own backup rather than a file copy: in WAL mode, recent changes sit in
    /// the separate -wal file and a copy of the .db alone would miss them. Written to a temp file
    /// first, so a failed backup never replaces a good one.</summary>
    private static void CopyDatabase(string source, string destination)
    {
        var tempFile = destination + ".tmp";
        File.Delete(tempFile);

        try
        {
            using (var from = OpenUnpooled(source, SqliteOpenMode.ReadWrite))
            using (var to = OpenUnpooled(tempFile, SqliteOpenMode.ReadWriteCreate))
            {
                from.BackupDatabase(to);

                // The copy inherits WAL mode. Switching it off keeps the backup a single file even
                // while something has it open, so no stale -wal can end up beside a newer copy.
                using var command = to.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=DELETE;";
                command.ExecuteNonQuery();
            }

            File.Move(tempFile, destination, overwrite: true);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    /// <summary>Pooled connections would keep the backup file locked after they're disposed.</summary>
    private static SqliteConnection OpenUnpooled(string file, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = mode,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void PruneByPattern(string backupsDirectory, string searchPattern)
    {
        // Date-suffixed filenames sort chronologically as strings.
        var stale = Directory.GetFiles(backupsDirectory, searchPattern)
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .Skip(MaxBackups);

        foreach (var file in stale)
        {
            File.Delete(file);
        }
    }
}
