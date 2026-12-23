namespace BookTrak.Data.Entities;

/// <summary>Work-level reading state. Every transition is skippable and reversible. The values are
/// in reading order, which CSV import relies on to tell which of two states is further along.</summary>
public enum BookStatus
{
    None = 0,
    WantToRead = 1,
    Reading = 2,
    Read = 3,
}
