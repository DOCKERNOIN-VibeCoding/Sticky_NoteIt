using System.Windows.Media;

namespace StickyNoteIt;

/// <param name="Body">note background</param>
/// <param name="Header">title bar</param>
/// <param name="Edge">outer border</param>
internal sealed record NoteColor(string Id, string Name, string Body, string Header, string Edge);

/// <summary>
/// Eight pastel post-it colours. Kept deliberately light so the dark note text
/// stays readable on every one of them.
/// </summary>
internal static class NotePalette
{
    internal const string DefaultId = "yellow";

    internal static readonly IReadOnlyList<NoteColor> Colors = new[]
    {
        new NoteColor("yellow", "노랑",   "#FFF8C9", "#FBEBA1", "#E4D277"),
        new NoteColor("pink",   "분홍",   "#FFE3E8", "#FBC9D3", "#EBA9B7"),
        new NoteColor("sky",    "하늘",   "#E1F1FB", "#C1E2F5", "#9CC9E3"),
        new NoteColor("green",  "연두",   "#E6F5DA", "#CBE9B6", "#A9D18E"),
        new NoteColor("purple", "라벤더", "#EEE4F8", "#D9C8EF", "#BBA6DC"),
        new NoteColor("orange", "살구",   "#FFE9D4", "#FDD4AE", "#EDB886"),
        new NoteColor("mint",   "민트",   "#DBF3ED", "#B6E5D9", "#91CCBC"),
        new NoteColor("gray",   "회색",   "#EDEEF0", "#D9DBDF", "#BBBFC6"),
    };

    internal static NoteColor Get(string? id) =>
        Colors.FirstOrDefault(c => c.Id == id) ?? Colors[0];

    internal static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
