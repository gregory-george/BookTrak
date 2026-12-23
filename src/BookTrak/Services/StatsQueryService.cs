using BookTrak.Data;
using BookTrak.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace BookTrak.Services;

/// <summary>Totals for all time or one year. Pages come only from print and ebook editions and hours
/// only from audiobooks, so the two never count the same book twice.</summary>
public sealed record PeriodTotals(int Books, double Hours, int Pages, int BooksWithPages, double? AverageRating, int RatedBooks);

/// <summary>One calendar year. NewAuthors counts authors whose first dated finish was that year.</summary>
public sealed record YearStats(int Year, int Books, double Hours, int Pages, double? AverageRating, int NewAuthors);

public sealed record MonthCount(int Year, int Month, int Books);

public sealed record MonthStreak(DateTime FirstMonth, DateTime LastMonth, int Months);

/// <summary>Averages are taken over the years that have a finished book, up to today, so a long gap
/// before regular tracking began doesn't dilute them.</summary>
public sealed record ReadingPace(
    double BooksPerMonth,
    double HoursPerDay,
    MonthCount? BusiestMonth,
    MonthStreak? LongestStreak,
    int CurrentStreakMonths,
    double? MedianDaysToFinish,
    int BooksWithBothDates);

/// <summary>AuthorId is null for narrators and publishers, which have no page of their own.</summary>
public sealed record RankedName(string Name, int Books, double Hours, int? AuthorId = null);

/// <summary>The top names, and how many there are altogether.</summary>
public sealed record Ranking(int Total, IReadOnlyList<RankedName> Top);

public sealed record AuthorName(int AuthorId, string Name);

public sealed record AuthorRatingStat(int AuthorId, string Name, double AverageRating, int RatedBookCount);

public sealed record GenreRatingStat(int GenreId, string Name, double AverageRating, int RatedBookCount);

public sealed record RatingBucketCount(double Rating, int Count);

public sealed record FormatCount(EditionFormat Format, int Count);

public sealed record LengthBucket(string Label, int Count);

/// <summary>Average is in hours for audiobooks and pages for everything else.</summary>
public sealed record LengthStats(double Average, int Books, IReadOnlyList<LengthBucket> Buckets);

/// <summary>Value is in minutes for audiobooks and pages for everything else.</summary>
public sealed record BookExtreme(int BookId, string Title, int Value);

public sealed record ReadingRecords(BookExtreme? LongestListen, BookExtreme? ShortestListen, BookExtreme? LongestRead, BookExtreme? ShortestRead);

public sealed record RatingGap(int BookId, string Title, double MyRating, double OpenLibraryRating);

public sealed record OpenLibraryComparison(
    int Books,
    double MyAverage,
    double OpenLibraryAverage,
    IReadOnlyList<RatingGap> Higher,
    IReadOnlyList<RatingGap> Lower);

/// <summary>Counts the volumes in the library, which may be fewer than the series really has.</summary>
public sealed record SeriesProgress(int SeriesId, string Name, int ReadVolumes, int TotalVolumes);

/// <summary>Where the library stands today, whichever year is selected.</summary>
public sealed record LibraryNow(
    int WantToRead,
    int Reading,
    int FinishedInLastYear,
    IReadOnlyList<SeriesProgress> SeriesInProgress,
    int FinishedSeries,
    int ReadWithoutFinishDate,
    int ReadWithoutRating);

public sealed record ReadingStats(
    int? Year,
    IReadOnlyList<int> Years,
    PeriodTotals Totals,
    PeriodTotals? PreviousTotals,
    IReadOnlyList<YearStats> ByYear,
    IReadOnlyList<MonthCount> ByMonth,
    ReadingPace Pace,
    ReadingRecords Records,
    Ranking Authors,
    Ranking Narrators,
    Ranking Publishers,
    IReadOnlyList<AuthorRatingStat> TopRatedAuthors,
    IReadOnlyList<AuthorName> NewAuthors,
    IReadOnlyList<FormatCount> FormatBreakdown,
    LengthStats? ListenLength,
    LengthStats? PageLength,
    int BooksInSeries,
    IReadOnlyList<RatingBucketCount> RatingDistribution,
    OpenLibraryComparison? OpenLibrary,
    IReadOnlyList<GenreRatingStat> TopRatedGenres,
    LibraryNow Library)
{
    /// <summary>An author needs this many rated books to be ranked by average rating; with fewer, one
    /// five-star book would top the list.</summary>
    public const int MinRatedBooksPerAuthor = 3;

    /// <summary>Open Library averages from fewer ratings than this say too little to compare with.</summary>
    public const int MinOpenLibraryRatings = 5;
}

/// <summary>Every number here is derived from existing Book/Edition/Author/Genre rows — no new
/// schema (per spec). Per-book page count, duration, narrator, publisher and format come from the
/// edition actually read (Book.ReadEditionId), falling back to the preferred edition when
/// ReadEditionId wasn't specified at "mark as read" time.</summary>
public interface IStatsQueryService
{
    /// <summary>Stats for one year, or for all time when <paramref name="year"/> is null or has no
    /// finished books. <paramref name="today"/> is the local date, because finish dates are local.
    /// Books read without a finish date count toward all time only.</summary>
    Task<ReadingStats> GetStatsAsync(DateTime today, int? year = null, CancellationToken cancellationToken = default);
}

internal sealed class StatsQueryService(IDbContextFactory<BookTrakContext> contextFactory) : IStatsQueryService
{
    private const int TopCount = 10;
    private const int GapCount = 5;
    private const double DaysPerMonth = 365.25 / 12;

    /// <summary>audnexus reports a duration of 0 for a few titles, which means it isn't known.</summary>
    private const int MinDurationSeconds = 60;

    private static readonly (string Label, double Below)[] ListenBuckets =
    [
        ("Under 5 h", 5), ("5–10 h", 10), ("10–15 h", 15), ("15–20 h", 20), ("20–30 h", 30), ("30 h or more", double.MaxValue),
    ];

    private static readonly (string Label, double Below)[] PageBuckets =
    [
        ("Under 200", 200), ("200–299", 300), ("300–399", 400), ("400–499", 500), ("500–599", 600), ("600 or more", double.MaxValue),
    ];

    private sealed record ReadBook(
        int Id,
        string Title,
        double? MyRating,
        double? OpenLibraryRating,
        int? OpenLibraryRatingsCount,
        DateTime? DateStarted,
        DateTime? DateRead,
        int? SeriesId,
        Edition? Edition)
    {
        public int? Pages => Edition?.NumberOfPages;

        public int? Seconds => Edition?.DurationSeconds >= MinDurationSeconds ? Edition.DurationSeconds : null;

        public double Hours => (Seconds ?? 0) / 3600.0;
    }

    private sealed record AuthorLink(int BookId, int AuthorId, string Name);

    private sealed record GenreLink(int BookId, int GenreId, string Name);

    public async Task<ReadingStats> GetStatsAsync(DateTime today, int? year = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var readRows = await context.Books
            .AsNoTracking()
            .Where(b => b.Status == BookStatus.Read)
            .Select(b => new
            {
                b.Id,
                b.Title,
                b.MyRating,
                b.AverageRating,
                b.RatingsCount,
                b.DateStarted,
                b.DateRead,
                b.SeriesId,
                b.ReadEdition,
                b.PreferredEdition,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var allRead = readRows
            .Select(b => new ReadBook(b.Id, b.Title, b.MyRating, b.AverageRating, b.RatingsCount, b.DateStarted, b.DateRead, b.SeriesId, b.ReadEdition ?? b.PreferredEdition))
            .ToList();

        var authorLinks = CombineDuplicateAuthors(await context.BookAuthors
            .Where(ba => ba.Book.Status == BookStatus.Read)
            .Select(ba => new AuthorLink(ba.BookId, ba.AuthorId, ba.Author.Name))
            .ToListAsync(cancellationToken).ConfigureAwait(false));

        var genreLinks = await context.BookGenres
            .Where(bg => bg.Book.Status == BookStatus.Read)
            .Select(bg => new GenreLink(bg.BookId, bg.GenreId, bg.Genre.Name))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var years = allRead
            .Where(b => b.DateRead is not null)
            .Select(b => b.DateRead!.Value.Year)
            .Append(today.Year)
            .Distinct()
            .OrderDescending()
            .ToList();
        if (year is { } requested && !years.Contains(requested))
        {
            year = null;
        }

        var books = year is null ? allRead : allRead.Where(b => b.DateRead?.Year == year).ToList();
        var firstReads = GetFirstReads(allRead, authorLinks);

        return new ReadingStats(
            year,
            years,
            GetTotals(books),
            GetPreviousTotals(allRead, year, today),
            GetByYear(allRead, firstReads, years),
            GetByMonth(books),
            GetPace(books, year, today),
            GetRecords(books),
            GetAuthors(books, authorLinks),
            GetNames(books, b => SplitNames(b.Edition?.Narrator)),
            GetNames(books, b => string.IsNullOrWhiteSpace(b.Edition?.Publisher) ? [] : [b.Edition.Publisher.Trim()]),
            GetTopRatedAuthors(books, authorLinks),
            year is null ? [] : firstReads.Where(f => f.Year == year).Select(f => f.Author).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            books.Where(b => b.Edition is not null).GroupBy(b => b.Edition!.Format).Select(g => new FormatCount(g.Key, g.Count())).OrderByDescending(f => f.Count).ToList(),
            GetLengths(books.Where(b => b.Seconds is not null).Select(b => b.Hours).ToList(), ListenBuckets),
            GetLengths(books.Where(b => b.Pages is not null).Select(b => (double)b.Pages!.Value).ToList(), PageBuckets),
            books.Count(b => b.SeriesId is not null),
            GetRatingDistribution(books),
            GetOpenLibraryComparison(books),
            GetTopRatedGenres(books, genreLinks),
            await GetLibraryNowAsync(context, allRead, today, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Open Library often has several records for one person, and each becomes an Author here.
    /// The same name counts as one author, linked to whichever record has the most read books.</summary>
    private static List<AuthorLink> CombineDuplicateAuthors(IReadOnlyList<AuthorLink> links) => links
        .GroupBy(l => l.Name.Trim(), StringComparer.OrdinalIgnoreCase)
        .SelectMany(g =>
        {
            var authorId = g.CountBy(l => l.AuthorId).MaxBy(c => c.Value).Key;
            return g.DistinctBy(l => l.BookId).Select(l => new AuthorLink(l.BookId, authorId, g.Key));
        })
        .ToList();

    private static PeriodTotals GetTotals(IReadOnlyCollection<ReadBook> books) => new(
        books.Count,
        books.Sum(b => b.Hours),
        books.Sum(b => b.Pages ?? 0),
        books.Count(b => b.Pages is not null),
        books.Average(b => b.MyRating),
        books.Count(b => b.MyRating is not null));

    /// <summary>The year before, cut off at the same date when the selected year is still running.</summary>
    private static PeriodTotals? GetPreviousTotals(IReadOnlyList<ReadBook> allRead, int? year, DateTime today)
    {
        if (year is null)
        {
            return null;
        }

        var cutoff = year == today.Year ? today.Date.AddYears(-1) : DateTime.MaxValue;
        var previous = allRead.Where(b => b.DateRead?.Year == year - 1 && b.DateRead.Value.Date <= cutoff).ToList();
        return previous.Count == 0 ? null : GetTotals(previous);
    }

    private static List<(AuthorName Author, int Year)> GetFirstReads(IReadOnlyList<ReadBook> allRead, IReadOnlyList<AuthorLink> authorLinks) => authorLinks
        .Join(allRead.Where(b => b.DateRead is not null), a => a.BookId, b => b.Id, (a, b) => (a.AuthorId, a.Name, b.DateRead!.Value.Year))
        .GroupBy(x => x.AuthorId)
        .Select(g => (new AuthorName(g.Key, g.First().Name), g.Min(x => x.Year)))
        .ToList();

    /// <summary>Every year from the first to the last, oldest first, including any with no books.</summary>
    private static List<YearStats> GetByYear(IReadOnlyList<ReadBook> allRead, IReadOnlyList<(AuthorName Author, int Year)> firstReads, IReadOnlyList<int> years)
    {
        var booksByYear = allRead.Where(b => b.DateRead is not null).ToLookup(b => b.DateRead!.Value.Year);
        return Enumerable.Range(years[^1], years[0] - years[^1] + 1)
            .Select(y => (Year: y, Totals: GetTotals(booksByYear[y].ToList())))
            .Select(y => new YearStats(y.Year, y.Totals.Books, y.Totals.Hours, y.Totals.Pages, y.Totals.AverageRating, firstReads.Count(f => f.Year == y.Year)))
            .ToList();
    }

    private static List<MonthCount> GetByMonth(IReadOnlyList<ReadBook> books) => books
        .Where(b => b.DateRead is not null)
        .GroupBy(b => (b.DateRead!.Value.Year, b.DateRead.Value.Month))
        .Select(g => new MonthCount(g.Key.Year, g.Key.Month, g.Count()))
        .OrderBy(m => m.Year)
        .ThenBy(m => m.Month)
        .ToList();

    private static ReadingPace GetPace(IReadOnlyList<ReadBook> books, int? year, DateTime today)
    {
        var dated = books.Where(b => b.DateRead is not null).ToList();
        var months = GetByMonth(dated);

        var activeYears = year is { } y ? [y] : months.Select(m => m.Year).Distinct().ToList();
        var days = activeYears.Sum(a => a == today.Year ? today.DayOfYear : DateTime.IsLeapYear(a) ? 366 : 365);

        var daysToFinish = dated
            .Where(b => b.DateStarted is not null && b.DateRead!.Value.Date >= b.DateStarted.Value.Date)
            .Select(b => (b.DateRead!.Value.Date - b.DateStarted!.Value.Date).Days)
            .Order()
            .ToList();

        var (longest, current) = GetStreaks(months, today);

        return new ReadingPace(
            days == 0 ? 0 : dated.Count / (days / DaysPerMonth),
            days == 0 ? 0 : dated.Sum(b => b.Hours) / days,
            months.OrderByDescending(m => m.Books).ThenByDescending(m => m.Year).ThenByDescending(m => m.Month).FirstOrDefault(),
            longest,
            current,
            daysToFinish.Count == 0 ? null : (daysToFinish[(daysToFinish.Count - 1) / 2] + daysToFinish[daysToFinish.Count / 2]) / 2.0,
            daysToFinish.Count);
    }

    /// <summary>Runs of back-to-back months with a finished book. The current one may end last month,
    /// since this month isn't over yet.</summary>
    private static (MonthStreak? Longest, int Current) GetStreaks(IReadOnlyList<MonthCount> months, DateTime today)
    {
        var thisMonth = new DateTime(today.Year, today.Month, 1);
        MonthStreak? longest = null;
        var current = 0;
        MonthStreak? run = null;

        foreach (var date in months.Select(m => new DateTime(m.Year, m.Month, 1)))
        {
            run = run is not null && run.LastMonth.AddMonths(1) == date
                ? run with { LastMonth = date, Months = run.Months + 1 }
                : new MonthStreak(date, date, 1);

            if (longest is null || run.Months >= longest.Months)
            {
                longest = run;
            }

            if (date == thisMonth || date == thisMonth.AddMonths(-1))
            {
                current = run.Months;
            }
        }

        return (longest, current);
    }

    private static ReadingRecords GetRecords(IReadOnlyList<ReadBook> books)
    {
        var listens = books.Where(b => b.Seconds is not null).OrderByDescending(b => b.Seconds).Select(b => new BookExtreme(b.Id, b.Title, b.Seconds!.Value / 60)).ToList();
        var reads = books.Where(b => b.Pages is not null).OrderByDescending(b => b.Pages).Select(b => new BookExtreme(b.Id, b.Title, b.Pages!.Value)).ToList();

        // With a single book, longest and shortest would be the same one.
        return new ReadingRecords(
            listens.FirstOrDefault(),
            listens.Count > 1 ? listens[^1] : null,
            reads.FirstOrDefault(),
            reads.Count > 1 ? reads[^1] : null);
    }

    private static Ranking GetAuthors(IReadOnlyList<ReadBook> books, IReadOnlyList<AuthorLink> authorLinks) => Rank(authorLinks
        .Join(books, a => a.BookId, b => b.Id, (a, b) => (Author: a, Book: b))
        .GroupBy(x => x.Author.AuthorId)
        .Select(g => new RankedName(g.First().Author.Name, g.Count(), g.Sum(x => x.Book.Hours), g.Key)));

    private static Ranking GetNames(IReadOnlyList<ReadBook> books, Func<ReadBook, IEnumerable<string>> getNames) => Rank(books
        .SelectMany(b => getNames(b).Select(name => (Name: name, Book: b)))
        .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new RankedName(g.Key, g.Count(), g.Sum(x => x.Book.Hours))));

    private static Ranking Rank(IEnumerable<RankedName> names)
    {
        var ranked = names
            .OrderByDescending(n => n.Books)
            .ThenByDescending(n => n.Hours)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new Ranking(ranked.Count, ranked.Take(TopCount).ToList());
    }

    private static IEnumerable<string> SplitNames(string? names) => (names ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static List<AuthorRatingStat> GetTopRatedAuthors(IReadOnlyList<ReadBook> books, IReadOnlyList<AuthorLink> authorLinks) => authorLinks
        .Join(books.Where(b => b.MyRating is not null), a => a.BookId, b => b.Id, (a, b) => (Author: a, Rating: b.MyRating!.Value))
        .GroupBy(x => x.Author.AuthorId)
        .Select(g => new AuthorRatingStat(g.Key, g.First().Author.Name, g.Average(x => x.Rating), g.Count()))
        .Where(a => a.RatedBookCount >= ReadingStats.MinRatedBooksPerAuthor)
        .OrderByDescending(a => a.AverageRating)
        .ThenByDescending(a => a.RatedBookCount)
        .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
        .Take(TopCount)
        .ToList();

    private static List<GenreRatingStat> GetTopRatedGenres(IReadOnlyList<ReadBook> books, IReadOnlyList<GenreLink> genreLinks) => genreLinks
        .Join(books.Where(b => b.MyRating is not null), g => g.BookId, b => b.Id, (g, b) => (Genre: g, Rating: b.MyRating!.Value))
        .GroupBy(x => (x.Genre.GenreId, x.Genre.Name))
        .Select(g => new GenreRatingStat(g.Key.GenreId, g.Key.Name, g.Average(x => x.Rating), g.Count()))
        .OrderByDescending(g => g.AverageRating)
        .ThenByDescending(g => g.RatedBookCount)
        .Take(TopCount)
        .ToList();

    private static LengthStats? GetLengths(IReadOnlyList<double> lengths, (string Label, double Below)[] buckets)
    {
        if (lengths.Count == 0)
        {
            return null;
        }

        var counts = lengths.CountBy(length => Array.FindIndex(buckets, b => length < b.Below)).ToDictionary();
        return new LengthStats(
            lengths.Average(),
            lengths.Count,
            buckets.Select((b, i) => new LengthBucket(b.Label, counts.GetValueOrDefault(i))).ToList());
    }

    private static List<RatingBucketCount> GetRatingDistribution(IReadOnlyList<ReadBook> books)
    {
        var counts = books.Where(b => b.MyRating is not null).CountBy(b => b.MyRating!.Value).ToDictionary();
        return Enumerable.Range(1, 10)
            .Select(i => i * 0.5)
            .Select(r => new RatingBucketCount(r, counts.GetValueOrDefault(r)))
            .OrderByDescending(r => r.Rating)
            .ToList();
    }

    private static OpenLibraryComparison? GetOpenLibraryComparison(IReadOnlyList<ReadBook> books)
    {
        var rated = books
            .Where(b => b.MyRating is not null && b.OpenLibraryRating is not null && b.OpenLibraryRatingsCount >= ReadingStats.MinOpenLibraryRatings)
            .Select(b => new RatingGap(b.Id, b.Title, b.MyRating!.Value, b.OpenLibraryRating!.Value))
            .OrderByDescending(b => b.MyRating - b.OpenLibraryRating)
            .ToList();
        if (rated.Count == 0)
        {
            return null;
        }

        return new OpenLibraryComparison(
            rated.Count,
            rated.Average(b => b.MyRating),
            rated.Average(b => b.OpenLibraryRating),
            rated.Where(b => b.MyRating > b.OpenLibraryRating).Take(GapCount).ToList(),
            rated.Where(b => b.MyRating < b.OpenLibraryRating).Reverse().Take(GapCount).ToList());
    }

    private static async Task<LibraryNow> GetLibraryNowAsync(BookTrakContext context, IReadOnlyList<ReadBook> allRead, DateTime today, CancellationToken cancellationToken)
    {
        var visible = context.Books.Where(b => !b.IsIgnored);
        var wantToRead = await visible.CountAsync(b => b.Status == BookStatus.WantToRead, cancellationToken).ConfigureAwait(false);
        var reading = await visible.CountAsync(b => b.Status == BookStatus.Reading, cancellationToken).ConfigureAwait(false);
        var volumes = await visible
            .Where(b => b.SeriesId != null)
            .Select(b => new { SeriesId = b.SeriesId!.Value, b.Series!.Name, b.Status })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // One book of a series says nothing about progress through it.
        var series = volumes
            .GroupBy(v => (v.SeriesId, v.Name))
            .Select(g => new SeriesProgress(g.Key.SeriesId, g.Key.Name, g.Count(v => v.Status == BookStatus.Read), g.Count()))
            .Where(s => s.TotalVolumes > 1)
            .ToList();

        var yearAgo = today.Date.AddYears(-1);
        return new LibraryNow(
            wantToRead,
            reading,
            allRead.Count(b => b.DateRead?.Date > yearAgo && b.DateRead.Value.Date <= today.Date),
            series
                .Where(s => s.ReadVolumes > 0 && s.ReadVolumes < s.TotalVolumes)
                .OrderByDescending(s => (double)s.ReadVolumes / s.TotalVolumes)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Take(TopCount)
                .ToList(),
            series.Count(s => s.ReadVolumes == s.TotalVolumes),
            allRead.Count(b => b.DateRead is null),
            allRead.Count(b => b.MyRating is null));
    }
}
