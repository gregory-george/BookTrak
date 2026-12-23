using BookTrak.Data;
using BookTrak.Data.Entities;
using Microsoft.Data.Sqlite;

namespace BookTrak.Tests;

public sealed class DatabaseBackupTests : IDisposable
{
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private string BackupsDirectory => Path.Combine(_database.Folder, "backups");

    [Fact]
    public void CreateBackup_WhileAppIsRunning_IncludesLatestChanges()
    {
        AddBook("Dune"); // the pooled connection stays open, so this is still only in the -wal file

        Assert.True(CreateBackup(replaceToday: false));

        Assert.Equal(["Dune"], ReadBackedUpTitles());
    }

    [Fact]
    public void CreateBackup_Startup_KeepsTodaysBackup()
    {
        AddBook("Dune");
        CreateBackup(replaceToday: false);
        AddBook("Emma");

        Assert.False(CreateBackup(replaceToday: false));

        Assert.Equal(["Dune"], ReadBackedUpTitles());
    }

    [Fact]
    public void CreateBackup_BackUpNow_ReplacesTodaysBackup()
    {
        AddBook("Dune");
        CreateBackup(replaceToday: false);
        AddBook("Emma");

        Assert.True(CreateBackup(replaceToday: true));

        Assert.Equal(["Dune", "Emma"], ReadBackedUpTitles());
    }

    [Fact]
    public void CreateBackup_FailedCopy_LeavesTodaysBackupIntact()
    {
        AddBook("Dune");
        CreateBackup(replaceToday: false);
        var corrupt = Path.Combine(_database.Folder, "corrupt.db");
        File.WriteAllText(corrupt, new string('x', 8192));

        Assert.Throws<SqliteException>(() =>
            DatabaseStartup.CreateBackup(corrupt, "missing.json", BackupsDirectory, replaceToday: true));

        Assert.Equal(["Dune"], ReadBackedUpTitles());
    }

    [Fact]
    public void CreateBackup_NoDatabaseYet_ReturnsFalse() =>
        Assert.False(DatabaseStartup.CreateBackup(Path.Combine(_database.Folder, "missing.db"), "missing.json", BackupsDirectory, replaceToday: true));

    [Fact]
    public void CreateBackup_KeepsTheTenNewest()
    {
        Directory.CreateDirectory(BackupsDirectory);
        for (var day = 1; day <= 12; day++)
        {
            File.WriteAllText(Path.Combine(BackupsDirectory, $"BookTrak_202001{day:00}.db"), "");
        }

        CreateBackup(replaceToday: false);

        var kept = Directory.GetFiles(BackupsDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(10, kept.Count);
        Assert.Equal("BookTrak_20200104.db", kept[0]);
    }

    private bool CreateBackup(bool replaceToday) =>
        DatabaseStartup.CreateBackup(_database.DatabaseFile, "missing.json", BackupsDirectory, replaceToday);

    private void AddBook(string title)
    {
        using var context = _database.CreateDbContext();
        context.Books.Add(new Book { Title = title });
        context.SaveChanges();
    }

    /// <summary>Also checks that the backup is one self-contained file, even while it's open.</summary>
    private List<string> ReadBackedUpTitles()
    {
        var backup = Assert.Single(Directory.GetFiles(BackupsDirectory));
        using var connection = new SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Title FROM Books ORDER BY Title";
        using var reader = command.ExecuteReader();
        var titles = new List<string>();
        while (reader.Read())
        {
            titles.Add(reader.GetString(0));
        }

        Assert.Single(Directory.GetFiles(BackupsDirectory));
        return titles;
    }
}
