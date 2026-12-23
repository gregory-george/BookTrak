using BookTrak.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BookTrak.Tests;

/// <summary>A migrated SQLite database in its own temp folder, deleted on dispose.</summary>
internal sealed class TestDatabase : IDbContextFactory<BookTrakContext>, IDisposable
{
    public TestDatabase()
    {
        Directory.CreateDirectory(Folder);
        using var context = CreateDbContext();
        context.Database.Migrate();
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"BookTrak.Tests-{Guid.NewGuid():N}");

    public string DatabaseFile => Path.Combine(Folder, "BookTrak.db");

    public BookTrakContext CreateDbContext() => new(new DbContextOptionsBuilder<BookTrakContext>()
        .UseSqlite($"Data Source={DatabaseFile}")
        .AddInterceptors(new SqlitePragmaInterceptor())
        .Options);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // pooled connections keep the file locked
        Directory.Delete(Folder, recursive: true);
    }
}
