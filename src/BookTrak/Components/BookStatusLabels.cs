using BookTrak.Data.Entities;

namespace BookTrak.Components;

internal static class BookStatusLabels
{
    public static string Label(this BookStatus status) => status switch
    {
        BookStatus.WantToRead => "Want to read",
        BookStatus.Reading => "Reading",
        BookStatus.Read => "Read",
        _ => "No status",
    };
}
