using BookTrak.Data.Entities;
using BookTrak.Services;

namespace BookTrak.Tests;

public sealed class StatsQueryServiceTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 7, 2);

    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task EmptyLibrary_ReturnsZeros()
    {
        var stats = await GetStatsAsync();

        Assert.Equal(0, stats.Totals.Books);
        Assert.Null(stats.Totals.AverageRating);
        Assert.Equal([2026], stats.Years);
        Assert.Equal(0, stats.Pace.BooksPerMonth);
        Assert.Null(stats.Pace.BusiestMonth);
        Assert.Null(stats.ListenLength);
        Assert.Null(stats.OpenLibrary);
    }

    [Fact]
    public async Task Year_CountsOnlyBooksFinishedThatYear()
    {
        AddBook("This year", read: "2026-03-01", hours: 10, rating: 5);
        AddBook("Last year", read: "2025-03-01", hours: 7, rating: 4);
        AddBook("No date", hours: 3);
        AddBook("Unread", status: BookStatus.WantToRead, hours: 50);

        var allTime = await GetStatsAsync();
        var thisYear = await GetStatsAsync(2026);

        Assert.Equal(3, allTime.Totals.Books);
        Assert.Equal(20, allTime.Totals.Hours);
        Assert.Null(allTime.PreviousTotals);
        Assert.Equal(1, allTime.Library.ReadWithoutFinishDate);
        Assert.Equal(1, allTime.Library.ReadWithoutRating);

        Assert.Equal(1, thisYear.Totals.Books);
        Assert.Equal(10, thisYear.Totals.Hours);
        Assert.Equal(5, thisYear.Totals.AverageRating);
    }

    [Fact]
    public async Task Year_WithNothingFinished_FallsBackToAllTime()
    {
        AddBook("Read", read: "2025-03-01");

        Assert.Null((await GetStatsAsync(1990)).Year);
        Assert.Equal(2026, (await GetStatsAsync(2026)).Year);
    }

    [Fact]
    public async Task PreviousTotals_ForTheCurrentYear_StopAtTheSameDate()
    {
        AddBook("This year", read: "2026-03-01");
        AddBook("Same day last year", read: "2025-07-02");
        AddBook("Later last year", read: "2025-07-03");
        AddBook("Late in 2024", read: "2024-12-31");

        Assert.Equal(1, (await GetStatsAsync(2026)).PreviousTotals!.Books);
        Assert.Equal(1, (await GetStatsAsync(2025)).PreviousTotals!.Books);
        Assert.Null((await GetStatsAsync(2024)).PreviousTotals);
    }

    [Fact]
    public async Task ByYear_IncludesEmptyYearsAndCountsAnAuthorAsNewOnce()
    {
        AddBook("First", read: "2023-05-01", author: "Ann");
        AddBook("Second", read: "2025-05-01", author: "Ann");
        AddBook("Third", read: "2025-06-01", author: "Bob");

        var stats = await GetStatsAsync(2025);

        Assert.Equal([2023, 2024, 2025, 2026], stats.ByYear.Select(y => y.Year));
        Assert.Equal([1, 0, 2, 0], stats.ByYear.Select(y => y.Books));
        Assert.Equal([1, 0, 1, 0], stats.ByYear.Select(y => y.NewAuthors));
        Assert.Equal(["Bob"], stats.NewAuthors.Select(a => a.Name));
    }

    [Fact]
    public async Task Pace_IgnoresYearsWithNothingFinished()
    {
        AddBook("Long ago", read: "2000-01-15", hours: 366);
        AddBook("This year", read: "2026-03-01", hours: 183);

        var pace = (await GetStatsAsync()).Pace;

        // 2000 had 366 days, and July 2 is day 183 of 2026.
        Assert.Equal(1, pace.HoursPerDay, precision: 6);
        Assert.Equal(2 / (549 / (365.25 / 12)), pace.BooksPerMonth, precision: 6);
    }

    [Fact]
    public async Task Pace_FindsStreaksAndTheBusiestMonth()
    {
        foreach (var date in new[] { "2024-11-05", "2024-12-05", "2025-01-05", "2025-01-06", "2026-05-01", "2026-06-01" })
        {
            AddBook(date, read: date);
        }

        var pace = (await GetStatsAsync()).Pace;

        Assert.Equal(new MonthStreak(new DateTime(2024, 11, 1), new DateTime(2025, 1, 1), 3), pace.LongestStreak);
        Assert.Equal(new MonthCount(2025, 1, 2), pace.BusiestMonth);
        Assert.Equal(2, pace.CurrentStreakMonths); // July isn't over, so a streak up to June still runs.
    }

    [Fact]
    public async Task Pace_CurrentStreak_EndsAfterAMissedMonth()
    {
        AddBook("May", read: "2026-05-01");

        Assert.Equal(0, (await GetStatsAsync()).Pace.CurrentStreakMonths);
    }

    [Fact]
    public async Task Pace_MedianDaysToFinish_SkipsMissingAndReversedDates()
    {
        AddBook("Two days", started: "2026-01-01", read: "2026-01-03");
        AddBook("Five days", started: "2026-02-01", read: "2026-02-06");
        AddBook("No start", read: "2026-03-01");
        AddBook("Reversed", started: "2026-04-10", read: "2026-04-01");

        var pace = (await GetStatsAsync()).Pace;

        Assert.Equal(3.5, pace.MedianDaysToFinish);
        Assert.Equal(2, pace.BooksWithBothDates);
    }

    [Fact]
    public async Task Listens_WithNoRealDuration_AreLeftOut()
    {
        AddBook("Unknown", hours: 0);
        AddBook("Short", hours: 0.05);
        AddBook("Long", hours: 49);

        var stats = await GetStatsAsync();

        Assert.Equal("Short", stats.Records.ShortestListen!.Title);
        Assert.Equal(3, stats.Records.ShortestListen.Value);
        Assert.Equal(49 * 60, stats.Records.LongestListen!.Value);
        Assert.Equal(2, stats.ListenLength!.Books);
        Assert.Equal([1, 0, 0, 0, 0, 1], stats.ListenLength.Buckets.Select(b => b.Count));
    }

    [Fact]
    public async Task Details_ComeFromTheEditionRead_NotThePreferredOne()
    {
        AddBook("Both", hours: 8, narrator: "Reader", preferredPages: 500);

        var stats = await GetStatsAsync();

        Assert.Equal(8, stats.Totals.Hours);
        Assert.Equal(0, stats.Totals.Pages);
        Assert.Equal(EditionFormat.Audiobook, Assert.Single(stats.FormatBreakdown).Format);
    }

    [Fact]
    public async Task Narrators_AreSplitAndMatchedIgnoringCase()
    {
        AddBook("One", hours: 2, narrator: "Ann Lee, Bob Ray");
        AddBook("Two", hours: 3, narrator: "ann lee");

        var narrators = (await GetStatsAsync()).Narrators;

        Assert.Equal(2, narrators.Total);
        Assert.Equal(2, narrators.Top[0].Books);
        Assert.Equal(5, narrators.Top[0].Hours);
    }

    [Fact]
    public async Task Authors_WithTheSameName_CountAsOne()
    {
        AddBook("One", read: "2025-01-01", author: "Ann");
        AddBook("Two", read: "2025-01-01", author: "Ann");
        AddBook("Three", read: "2025-01-01", author: "Ann");
        AddBook("Four", read: "2026-01-01");
        int mainId;
        using (var context = _database.CreateDbContext())
        {
            // A second record for the same person, on a new book and on one the first already has.
            mainId = context.Authors.Single().Id;
            var duplicate = new Author { Name = "ann" };
            foreach (var book in context.Books.Where(b => b.Title == "Three" || b.Title == "Four"))
            {
                book.BookAuthors.Add(new BookAuthor { Author = duplicate });
            }

            context.SaveChanges();
        }

        var allTime = await GetStatsAsync();

        Assert.Empty((await GetStatsAsync(2026)).NewAuthors);
        Assert.Equal(1, allTime.Authors.Total);
        Assert.Equal(4, allTime.Authors.Top[0].Books);
        Assert.Equal(mainId, allTime.Authors.Top[0].AuthorId);
    }

    [Fact]
    public async Task TopRatedAuthors_NeedEnoughRatedBooks()
    {
        AddBook("Only one", author: "Ann", rating: 5);
        foreach (var title in new[] { "A", "B", "C" })
        {
            AddBook(title, author: "Bob", rating: 4);
        }

        var author = Assert.Single((await GetStatsAsync()).TopRatedAuthors);

        Assert.Equal("Bob", author.Name);
        Assert.Equal(3, author.RatedBookCount);
    }

    [Fact]
    public async Task OpenLibrary_ComparesOnlyBooksWithEnoughRatings()
    {
        AddBook("Higher", rating: 5, openLibrary: (3, 10));
        AddBook("Lower", rating: 3, openLibrary: (4, 5));
        AddBook("Too few", rating: 5, openLibrary: (1, 4));

        var comparison = (await GetStatsAsync()).OpenLibrary!;

        Assert.Equal(2, comparison.Books);
        Assert.Equal("Higher", Assert.Single(comparison.Higher).Title);
        Assert.Equal("Lower", Assert.Single(comparison.Lower).Title);
    }

    [Fact]
    public async Task Library_ReportsSeriesProgressAndSkipsIgnoredBooks()
    {
        AddBook("Partway 1", series: "Partway");
        AddBook("Partway 2", series: "Partway", status: BookStatus.WantToRead);
        AddBook("Partway 3", series: "Partway", status: BookStatus.None, ignored: true);
        AddBook("Done 1", series: "Done");
        AddBook("Done 2", series: "Done");
        AddBook("Alone", series: "Alone");
        AddBook("Hidden", status: BookStatus.WantToRead, ignored: true);

        var library = (await GetStatsAsync()).Library;

        var series = Assert.Single(library.SeriesInProgress);
        Assert.Equal(("Partway", 1, 2), (series.Name, series.ReadVolumes, series.TotalVolumes));
        Assert.Equal(1, library.FinishedSeries);
        Assert.Equal(1, library.WantToRead);
    }

    private Task<ReadingStats> GetStatsAsync(int? year = null) =>
        new StatsQueryService(_database).GetStatsAsync(Today, year, TestContext.Current.CancellationToken);

    /// <summary>Adds a book, with an audiobook edition marked as the one read when it has hours.</summary>
    private void AddBook(
        string title,
        string? read = null,
        string? started = null,
        BookStatus status = BookStatus.Read,
        double? hours = null,
        string? narrator = null,
        int? preferredPages = null,
        double? rating = null,
        (double Average, int Count)? openLibrary = null,
        string? author = null,
        string? series = null,
        bool ignored = false)
    {
        using var context = _database.CreateDbContext();
        var book = new Book
        {
            Title = title,
            Status = status,
            DateRead = read is null ? null : DateTime.Parse(read),
            DateStarted = started is null ? null : DateTime.Parse(started),
            MyRating = rating,
            AverageRating = openLibrary?.Average,
            RatingsCount = openLibrary?.Count,
            IsIgnored = ignored,
        };
        if (author is not null)
        {
            book.BookAuthors.Add(new BookAuthor { Author = context.Authors.FirstOrDefault(a => a.Name == author) ?? new Author { Name = author } });
        }

        if (series is not null)
        {
            book.Series = context.Series.FirstOrDefault(s => s.Name == series) ?? new Series { Name = series };
        }

        context.Books.Add(book);
        context.SaveChanges();

        if (hours is not null)
        {
            book.ReadEdition = new Edition { BookId = book.Id, Format = EditionFormat.Audiobook, DurationSeconds = (int)(hours * 3600), Narrator = narrator };
        }

        if (preferredPages is not null)
        {
            book.PreferredEdition = new Edition { BookId = book.Id, Format = EditionFormat.Physical, NumberOfPages = preferredPages };
        }

        context.SaveChanges();
    }
}
