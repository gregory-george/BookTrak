using BookTrak.Data.Entities;
using BookTrak.Services;

namespace BookTrak.Tests;

/// <summary>Imports against books already in the library, which resolve locally by ISBN — so the
/// network clients are never touched and can be null.</summary>
public sealed class ImportServiceTests : IDisposable
{
    private const string Isbn = "9780441013593";

    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Import_BookAlreadyRead_KeepsEverythingRecordedLocally()
    {
        var before = AddBook(book =>
        {
            book.Status = BookStatus.Read;
            book.DateStarted = new DateTime(2024, 1, 1);
            book.DateRead = new DateTime(2024, 1, 20);
            book.MyRating = 4.5;
        }, setReadEdition: true);

        await ImportAsync(rating: "3", dateRead: "2020/05/05", shelf: "read");

        var after = LoadBook();
        Assert.Equal(BookStatus.Read, after.Status);
        Assert.Equal(before.DateStarted, after.DateStarted);
        Assert.Equal(before.DateRead, after.DateRead);
        Assert.Equal(4.5, after.MyRating);
        Assert.NotNull(after.ReadEditionId);
        Assert.Equal(before.ReadEditionId, after.ReadEditionId);
    }

    [Fact]
    public async Task Import_UnratedRow_DoesNotEraseRating()
    {
        AddBook(book =>
        {
            book.Status = BookStatus.Read;
            book.MyRating = 4.5;
        });

        await ImportAsync(rating: "0", dateRead: "", shelf: "read");

        Assert.Equal(4.5, LoadBook().MyRating);
    }

    [Fact]
    public async Task Import_OlderShelf_DoesNotMoveStatusBack()
    {
        AddBook(book =>
        {
            book.Status = BookStatus.Read;
            book.DateRead = new DateTime(2024, 1, 20);
            book.MyRating = 5;
        });

        await ImportAsync(rating: "0", dateRead: "", shelf: "to-read");

        var after = LoadBook();
        Assert.Equal(BookStatus.Read, after.Status);
        Assert.Equal(new DateTime(2024, 1, 20), after.DateRead);
        Assert.Equal(5, after.MyRating);
    }

    [Fact]
    public async Task Import_BookFinishedSinceLastImport_FillsInWhatIsMissing()
    {
        AddBook(book =>
        {
            book.Status = BookStatus.Reading;
            book.DateStarted = new DateTime(2024, 3, 1);
        });

        await ImportAsync(rating: "4", dateRead: "2024/03/15", shelf: "read");

        var after = LoadBook();
        Assert.Equal(BookStatus.Read, after.Status);
        Assert.Equal(new DateTime(2024, 3, 1), after.DateStarted);
        Assert.Equal(new DateTime(2024, 3, 15), after.DateRead);
        Assert.Equal(4, after.MyRating);
    }

    private Book AddBook(Action<Book> configure, bool setReadEdition = false)
    {
        using var context = _database.CreateDbContext();
        var book = new Book { Title = "Dune" };
        configure(book);
        var edition = new Edition { Isbn13 = Isbn };
        book.Editions.Add(edition);
        context.Books.Add(book);
        context.SaveChanges();

        if (setReadEdition)
        {
            book.ReadEditionId = edition.Id;
            context.SaveChanges();
        }

        return book;
    }

    private Book LoadBook()
    {
        using var context = _database.CreateDbContext();
        return context.Books.Single();
    }

    private async Task ImportAsync(string rating, string dateRead, string shelf)
    {
        var writeService = new LibraryWriteService(_database, null!, null!, null!, null!);
        var csv = $"Title,Author,ISBN13,My Rating,Date Read,Exclusive Shelf\nDune,Frank Herbert,{Isbn},{rating},{dateRead},{shelf}\n";

        var result = await new ImportService(writeService).ImportAsync(csv, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
    }
}
