namespace StickyNoteIt;

/// <summary>One sticky note. Geometry is in physical screen pixels.</summary>
public sealed class Note
{
    /// <summary>Stable identity - kept so a note can be matched across devices later.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Text { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Palette id from <see cref="NotePalette"/>, e.g. "yellow".</summary>
    public string Color { get; set; } = NotePalette.DefaultId;

    /// <summary>UTC time of the last edit.</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Put away in the storage bin: the text is kept, but no desktop window is
    /// made for it. Archived notes stay in notes.json alongside the visible ones.
    /// </summary>
    public bool Archived { get; set; }

    public DateTime? ArchivedAt { get; set; }
}
