using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DoorsHandler.Core.Export;

/// <summary>
/// Writes simple Excel workbooks: one header row per sheet (bold, frozen, with a filter), text and
/// number cells. Rows are streamed, so large modules don't need the whole sheet in memory.
/// </summary>
internal sealed class SpreadsheetWriter : IDisposable
{
    /// <summary>Most characters Excel keeps in one cell.</summary>
    public const int MaxCellCharacters = 32_767;

    /// <summary>Most rows of one Excel sheet (including the header row).</summary>
    public const int MaxRows = 1_048_576;

    private const uint HeaderStyle = 1;
    private const uint WrapStyle = 2;
    private const uint TextStyle = 3;
    private const uint TextWrapStyle = 4;

    /// <summary>Added to values that had to be shortened.</summary>
    internal const string ShortenedMarker = " …[shortened]";

    private readonly SpreadsheetDocument _document;
    private readonly WorkbookPart _workbook;
    private readonly Workbook _book;
    private readonly Sheets _sheets;
    private readonly HashSet<string> _sheetNames = new(StringComparer.OrdinalIgnoreCase);
    private uint _nextSheetId = 1;

    public SpreadsheetWriter(string path)
    {
        _document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        _workbook = _document.AddWorkbookPart();
        _book = new Workbook();
        _workbook.Workbook = _book;
        _sheets = _book.AppendChild(new Sheets());

        var styles = _workbook.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = new Stylesheet(
            new Fonts(new Font(), new Font(new Bold(), new Color { Rgb = "FFFFFFFF" })),
            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                new Fill(new PatternFill(new ForegroundColor { Rgb = "FF2F5D8C" }, new BackgroundColor { Indexed = 64U })
                    { PatternType = PatternValues.Solid })),
            new Borders(new Border()),
            new CellStyleFormats(new CellFormat()),
            new CellFormats(
                new CellFormat(),
                new CellFormat { FontId = 1U, FillId = 2U, ApplyFont = true, ApplyFill = true },
                new CellFormat(new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Top }) { ApplyAlignment = true },
                // Number format 49 is Excel's "Text": what people type stays as typed ("1.0", "3-4", "=x").
                new CellFormat { NumberFormatId = 49U, ApplyNumberFormat = true },
                new CellFormat(new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Top })
                    { NumberFormatId = 49U, ApplyNumberFormat = true, ApplyAlignment = true }));
        styles.Stylesheet.Save();
    }

    /// <summary>Values that didn't fit into a cell and were shortened.</summary>
    public int TruncatedCells { get; private set; }

    /// <summary>The name given to the sheet added last (names are shortened and made unique).</summary>
    public string LastSheetName { get; private set; } = string.Empty;

    /// <summary>
    /// Adds a sheet. <paramref name="rows"/> holds the cell values: <see cref="int"/>/<see cref="long"/>
    /// become numbers, everything else text; null leaves the cell empty.
    /// </summary>
    /// <param name="wrapColumns">0-based columns whose text wraps (e.g. long requirement text).</param>
    /// <param name="widths">Column widths in characters; null for Excel's default.</param>
    /// <param name="editable">Formats text cells as "Text", so Excel doesn't reinterpret what people type into them.</param>
    /// <param name="hidden">Hides the sheet so that Excel doesn't offer to show it (for data only the app reads).</param>
    /// <returns>The number of rows written, without the header (rows beyond Excel's limit are left out).</returns>
    public int AddSheet(
        string name,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<object?>> rows,
        IReadOnlyCollection<int>? wrapColumns = null,
        IReadOnlyList<double?>? widths = null,
        bool editable = false,
        bool hidden = false,
        CancellationToken cancellationToken = default)
    {
        var worksheet = _workbook.AddNewPart<WorksheetPart>();
        LastSheetName = UniqueSheetName(name);
        var sheet = new Sheet
        {
            Id = _workbook.GetIdOfPart(worksheet),
            SheetId = _nextSheetId++,
            Name = LastSheetName,
        };
        if (hidden) sheet.State = SheetStateValues.VeryHidden;
        _sheets.Append(sheet);
        var (plain, wrapped) = editable ? (TextStyle, TextWrapStyle) : (0U, WrapStyle);

        var written = 0;
        using (var writer = OpenXmlWriter.Create(worksheet))
        {
            writer.WriteStartElement(new Worksheet());
            writer.WriteElement(new SheetViews(new SheetView(
                new Pane { VerticalSplit = 1D, TopLeftCell = "A2", ActivePane = PaneValues.BottomLeft, State = PaneStateValues.Frozen })
                { WorkbookViewId = 0U }));

            if (widths is not null && widths.Any(w => w is not null))
            {
                writer.WriteStartElement(new Columns());
                for (var i = 0; i < widths.Count; i++)
                {
                    if (widths[i] is { } width)
                    {
                        writer.WriteElement(new Column { Min = (uint)(i + 1), Max = (uint)(i + 1), Width = width, CustomWidth = true });
                    }
                }

                writer.WriteEndElement();
            }

            writer.WriteStartElement(new SheetData());
            writer.WriteStartElement(new Row { RowIndex = 1U });
            foreach (var header in headers) WriteText(writer, header, HeaderStyle);
            writer.WriteEndElement();

            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (written + 1 >= MaxRows) break;
                written++;
                writer.WriteStartElement(new Row { RowIndex = (uint)(written + 1) });
                for (var i = 0; i < row.Count; i++)
                {
                    switch (row[i])
                    {
                        case null:
                            writer.WriteElement(new Cell { StyleIndex = plain });
                            break;
                        case int or long:
                            writer.WriteElement(new Cell(new CellValue(Convert.ToString(row[i], CultureInfo.InvariantCulture)!))
                                { DataType = CellValues.Number });
                            break;
                        default:
                            WriteText(writer, Convert.ToString(row[i], CultureInfo.InvariantCulture) ?? string.Empty,
                                wrapColumns?.Contains(i) == true ? wrapped : plain);
                            break;
                    }
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement(); // SheetData
            if (headers.Count > 0)
            {
                writer.WriteElement(new AutoFilter { Reference = $"A1:{ColumnName(headers.Count - 1)}{written + 1}" });
            }

            writer.WriteEndElement(); // Worksheet
        }

        return written;
    }

    private void WriteText(OpenXmlWriter writer, string value, uint style)
    {
        var text = CellText(value);
        if (text.Length > MaxCellCharacters)
        {
            var keep = MaxCellCharacters - ShortenedMarker.Length;
            if (char.IsHighSurrogate(text[keep - 1])) keep--;
            text = text[..keep] + ShortenedMarker;
            TruncatedCells++;
        }

        writer.WriteElement(new Cell(new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve }))
            { DataType = CellValues.InlineString, StyleIndex = style });
    }

    /// <summary>
    /// Makes text safe for a spreadsheet cell: control characters (other than tab and line breaks)
    /// are written as Excel's <c>_xHHHH_</c> escapes, and literal text that looks like such an escape is
    /// protected, so Excel shows exactly the original text.
    /// </summary>
    internal static string CellText(string value)
    {
        var output = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var looksLikeEscape = c == '_' && i + 6 < value.Length && value[i + 1] is 'x' or 'X' && value[i + 6] == '_'
                && IsHex(value[i + 2]) && IsHex(value[i + 3]) && IsHex(value[i + 4]) && IsHex(value[i + 5]);
            if (looksLikeEscape) output.Append("_x005F_");
            else if (c == '\r') continue; // Excel uses \n for line breaks
            else if ((c < 32 && c is not '\t' and not '\n') || c is '\uFFFE' or '\uFFFF')
                output.Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
            else output.Append(c);
        }

        return output.ToString();
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    /// <summary>
    /// Excel sheet names: at most 31 characters, none of <c>\ / ? * : [ ]</c>, not starting or ending
    /// with an apostrophe, unique regardless of case, and not "History".
    /// </summary>
    internal string UniqueSheetName(string name)
    {
        var cleaned = new string(name.Select(c => c is '\\' or '/' or '?' or '*' or ':' or '[' or ']' || char.IsControl(c) ? '_' : c).ToArray())
            .Trim().Trim('\'');
        if (cleaned.Length == 0 || cleaned.Equals("History", StringComparison.OrdinalIgnoreCase)) cleaned = "Sheet";
        if (cleaned.Length > 31) cleaned = cleaned[..31];

        var candidate = cleaned;
        for (var n = 2; !_sheetNames.Add(candidate); n++)
        {
            var suffix = $" ({n})";
            candidate = (cleaned.Length + suffix.Length > 31 ? cleaned[..(31 - suffix.Length)] : cleaned) + suffix;
        }

        return candidate;
    }

    internal static string ColumnName(int index)
    {
        var name = string.Empty;
        for (index++; index > 0; index = (index - 1) / 26)
        {
            name = (char)('A' + (index - 1) % 26) + name;
        }

        return name;
    }

    public void Dispose()
    {
        _book.Save();
        _document.Dispose();
    }
}
