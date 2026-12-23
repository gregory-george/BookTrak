# BookTrak

Portable book and audiobook manager for one user on one Windows x64 machine. A WinForms tray app (.NET 11) hosts a Blazor Server UI on `127.0.0.1` and keeps everything in SQLite beside the exe. It must work fully offline: Open Library (OL), audnexus and Audible only enrich local data.

The app has shipped and its design is settled, so extend the existing patterns, don't reopen past decisions, and change only what was asked. The code is the source of truth. [BookTrak-Requirements-and-Build-Plan.md](BookTrak-Requirements-and-Build-Plan.md) is a frozen record of why things were decided; the note at its top lists where the app has moved on.

## Commands

```powershell
dotnet build BookTrak.slnx
dotnet test                                                  # everything
dotnet test --filter-class "BookTrak.Tests.CsvParserTests"   # one class
dotnet test --filter-method "*PickConfident*"                # matching tests
dotnet run --project src/BookTrak
dotnet ef migrations add <Name> --project src/BookTrak
```

- **Test coverage:** parsing, normalization, audiobook matching, shutdown, backups, re-importing a CSV, client timeouts and the stats calculations. Check any other database, service or UI change in the running app. Tests that need a database use `TestDatabase`.
- **Dev data:** lives in `src/BookTrak/bin/Debug/net11.0-windows/`, separate from the live library.
- **Dev address:** `http://127.0.0.1:<port>`. The port starts at 6123 and moves up if taken; `BookTrak.lock` in the dev data folder holds the current one.
- **Dev lifetime:** the app opens the default browser and quits 5 seconds after its last tab closes. If any copy is already open, including the live one, `dotnet run` exits without an error.
- **Deploying:** `publish.ps1` without `-Destination` overwrites the live app on the network share. Run it that way only when asked; for a test build, pass a local folder. It ends with `pause`, so a non-interactive run reports an error even after a successful copy.
- **Live data:** the deploy folder also holds the database, covers and backups. The script may mirror `wwwroot/`, but everywhere else it must only add or overwrite files.
- **Version:** set only in `<Version>` in `BookTrak.csproj`.

## Data model

- **`Author → Work → Edition`:** `Book` is an OL work. ISBN, pages, language and cover belong to `Edition`. An audiobook is an `Edition` with `Format = Audiobook`.
- **Authors:** linked only through `BookAuthor`, because a work can have several. `Book` has no `AuthorId`.
- **Covers:** a book shows its preferred edition's cover. `Book` has no cover column.
- **Ratings:** `double`, never `decimal`, which EF stores as text in SQLite and sorts wrongly. `MyRating` runs from 0.5 to 5.0 in half stars.
- **Strings, not numbers or dates:** OL dates are free text ("circa 1800"), and `SeriesPosition` can be "3.5".
- **`IsIgnored`:** separate from `Status`, on both `Book` and `Edition`. The UI can ignore a book, but an edition can only be deleted. Older data can still hold ignored editions, so keep honoring the flag.
- **Preferred edition:** must never be an ignored one. `SetPreferredEditionAsync` doesn't check, so its caller has to.
- **Genres:** unfinished. The tables, Library filter and Stats card (hidden while empty) exist, but nothing assigns a genre yet. Keep them, and don't assume they hold data. `Book.Subjects` is raw OL tags, not genres.
- **Preferences:** stored in `config.json`. Change them with `AppConfig.Update`, because saving an already loaded copy undoes other pages' changes. The `Settings` table is unused.

## Database rules

- Get every context from `IDbContextFactory`, one short-lived context per operation. Blazor events overlap, and a shared context throws.
- Delete books and editions through `LibraryWriteService`, which first clears or repoints the preferred and read edition links that would block the delete.
- `UpdateStatusAsync` writes every argument as given, so a null erases the stored rating, dates or read edition. Pass existing values through.
- CSV import goes through `ApplyImportedReadingStateAsync`, which only fills in what's missing. Re-importing must never overwrite reading data recorded in the app.
- Refreshing from OL updates OL fields only. It never touches status, rating, reading dates, ignored flags, or the read and preferred editions.
- Startup backs up the database before migrating. Keep that order.
- Copy the database only through `DatabaseStartup.CreateBackup`. A plain file copy misses recent changes still in the `-wal` file.

### Migrations that break search

- **Cause:** altering or dropping a column of `Books`, `Authors` or `BookAuthors`, or giving one of them a new foreign key, makes EF rebuild that table. The rebuild silently drops its `BookSearch` triggers, and search goes stale.
- **Fix:** recreate the triggers in a second migration, copying the SQL from `AddFts5Search`. In the same migration they are lost again, because EF runs raw SQL before the rebuild.

## External services

- Copy an existing client when adding a request. Send it through that source's `PoliteRateLimiter` and `PoliteRetryPolicy`, and wrap it in `InFlightOperationCounter.Track()` so that shutdown waits for it.
- A failed call must not break the page. Clients throw their `*UnavailableException` (the cover cache returns null), and callers fall back to local data or manual entry. Timeouts arrive as Polly's `ExecutionRejectedException`, not `HttpRequestException`, so catch both.
- OL and audnexus require the descriptive `UserAgent`. Audible's client deliberately sends none.
- Clean up source quirks in the raw types, JSON converters and normalizers, so the rest of the app sees plain types. OL's `description` and `bio` arrive as a string or a `{type, value}` object.
- Never scrape Audible. The one exception is `BookTrak.Audible`, which calls Audible's unofficial catalog-search JSON endpoint (US region) for discovery only: title and author in, candidate ASINs out. The metadata itself always comes from audnexus, by ASIN.
- Audiobook matching is best effort. Adding one book attaches an audiobook only on a single confident match, bulk "Add All" skips the lookup, and pasting an ASIN always works as the fallback.

## UI

- Take colors from the CSS variables at the top of `wwwroot/booktrak.css`. A new one needs a value that works in both the light and dark theme.
- Ship every script, font and icon with the app, never from a CDN. Icons are inline paths in `Components/Icons.cs`, drawn by `SvgIcon`.

## Hosting and packaging

- Kestrel stays bound to `127.0.0.1`. The app has no login, so that is its only access control.
- Work happens only while the app is open: no scheduled or overnight jobs.
- Runtime files live beside the exe. Get their paths from `AppPaths`, and store cover paths relative to the app folder.
- Two csproj settings look removable but aren't. Without `_AddBlazorFrameworkStaticWebAssetsForWinExe` the UI loads but ignores clicks, and without `IncludeNativeLibrariesForSelfExtract` the published exe can't load SQLite.

## Left out on purpose

App-level login and CSV export. Don't add or suggest them unless asked.
