using System.Globalization;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Writing;

/// <summary>A cell someone edited in an exported workbook.</summary>
/// <param name="OriginalHash">Hash of the value at the time of the export.</param>
/// <param name="Problem">Why the cell can't be used, e.g. because Excel turned the text into a date; null if it can.</param>
public sealed record CellEdit(int AbsoluteNumber, string Attribute, string NewValue, string OriginalHash, string? Problem = null);

/// <summary>The edits on one module's sheet.</summary>
public sealed record ModuleEdits(string FullName, string SheetName, IReadOnlyList<CellEdit> Edits);

/// <summary>Raised when a workbook can't be used to update DOORS; the message is meant for the user.</summary>
public sealed class UpdateWorkbookException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>An exported workbook, reduced to what was edited since the export.</summary>
/// <param name="Notes">Edits that are ignored (new rows, removed sheets, …).</param>
public sealed record UpdateWorkbook(
    string Path, string DatabaseName, DateTimeOffset? ExportedAt, IReadOnlyList<ModuleEdits> Modules, IReadOnlyList<string> Notes)
{
    /// <summary>Reads the last saved state of the workbook; it may still be open in Excel.</summary>
    public static UpdateWorkbook Read(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = SpreadsheetDocument.Open(stream, isEditable: false);
            return new Reader(document, path, cancellationToken).Read();
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or FileFormatException or InvalidDataException or JsonException or System.Xml.XmlException)
        {
            throw new UpdateWorkbookException("The file is not a readable Excel workbook (.xlsx).", ex);
        }
    }

    private sealed record Original(string Sheet, string FullName, IReadOnlyList<string> Attributes, Dictionary<int, string> Hashes);

    /// <summary>A cell's text, or why it has none that can be written to DOORS.</summary>
    private readonly record struct CellText(string Text, string? Problem);

    private sealed class Reader(SpreadsheetDocument document, string path, CancellationToken cancellationToken)
    {
        private readonly WorkbookPart _workbook = document.WorkbookPart ?? throw new UpdateWorkbookException("The file is not a readable Excel workbook (.xlsx).");
        private readonly List<string> _notes = [];
        private List<string> _shared = [];
        private HashSet<uint> _dateStyles = [];

        public UpdateWorkbook Read()
        {
            _shared = _workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(PlainText).ToList() ?? [];
            _dateStyles = DateStyles();

            var (database, exportedAt, originals) = ReadOriginals();
            var modules = new List<ModuleEdits>();
            foreach (var original in originals)
            {
                var rows = Rows(original.Sheet);
                if (rows is null)
                {
                    _notes.Add($"The sheet '{original.Sheet}' was renamed or removed, so '{original.FullName}' is left out.");
                    continue;
                }

                modules.Add(new ModuleEdits(original.FullName, original.Sheet, ReadEdits(original, rows)));
            }

            return new UpdateWorkbook(path, database, exportedAt, modules, _notes);
        }

        private (string Database, DateTimeOffset? ExportedAt, List<Original> Modules) ReadOriginals()
        {
            var rows = Rows(UpdateOriginals.SheetName) ?? throw new UpdateWorkbookException(
                "This workbook can't be used to update DOORS: it has no record of the exported values. "
                + "Export the module to Excel again with this version of DOORS Handler and edit that file.");
            string? database = null;
            DateTimeOffset? exportedAt = null;
            var modules = new List<Original>();
            foreach (var row in rows)
            {
                string Text(int column) => row.TryGetValue(column, out var c) ? c.Text : string.Empty;
                switch (Text(0))
                {
                    case "F":
                        if (Text(1) != UpdateOriginals.Format)
                        {
                            throw new UpdateWorkbookException("This workbook was exported by a different version of DOORS Handler. Export the module again.");
                        }

                        database = Text(2);
                        exportedAt = DateTimeOffset.TryParse(Text(3), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
                        break;
                    case "M":
                        modules.Add(new Original(Text(1), Text(2), JsonSerializer.Deserialize<List<string>>(Text(3)) ?? [], []));
                        break;
                    case "O" when modules.Count > 0 && int.TryParse(Text(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number):
                        modules[^1].Hashes[number] = Text(2);
                        break;
                }
            }

            return database is null
                ? throw new UpdateWorkbookException("The record of the exported values in this workbook is damaged. Export the module again.")
                : (database, exportedAt, modules);
        }

        private List<CellEdit> ReadEdits(Original original, IEnumerable<Dictionary<int, CellText>> rows)
        {
            var edits = new List<CellEdit>();
            var seen = new HashSet<int>();
            string[] attributes = ["Object Heading", "Object Text", .. original.Attributes];
            List<(int Column, int Index)>? columns = null;
            var numberColumn = -1;
            var newRows = 0;
            var shortened = 0;
            var duplicates = new List<int>();
            foreach (var row in rows)
            {
                if (columns is null)
                {
                    // Columns are found by their title, so they may be moved or removed.
                    var titles = row.GroupBy(c => c.Value.Text.Trim(), StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.Select(c => c.Key).Order().ToList(), StringComparer.Ordinal);
                    numberColumn = titles.TryGetValue("Absolute Number", out var n) ? n[0] : -1;
                    if (numberColumn < 0)
                    {
                        _notes.Add($"The sheet '{original.Sheet}' has no 'Absolute Number' column any more, so '{original.FullName}' is left out.");
                        return [];
                    }

                    columns = [];
                    for (var i = 0; i < attributes.Length; i++)
                    {
                        if (!titles.TryGetValue(attributes[i].Trim(), out var found)) continue;
                        if (found.Count == 1) columns.Add((found[0], i));
                        else _notes.Add($"The sheet '{original.Sheet}' has several columns called '{attributes[i]}', so they are ignored.");
                    }

                    continue;
                }

                if (!row.TryGetValue(numberColumn, out var numberCell) || numberCell.Text.Trim().Length == 0)
                {
                    if (row.Values.Any(c => c.Text.Length > 0)) newRows++;
                    continue;
                }

                if (!int.TryParse(numberCell.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                    || !original.Hashes.TryGetValue(number, out var hashes))
                {
                    newRows++;
                    continue;
                }

                if (!seen.Add(number))
                {
                    duplicates.Add(number);
                    continue;
                }

                foreach (var (column, index) in columns)
                {
                    if (hashes.Length < (index + 1) * UpdateOriginals.HashLength) continue;
                    var hash = hashes.Substring(index * UpdateOriginals.HashLength, UpdateOriginals.HashLength);
                    var cell = row.TryGetValue(column, out var c) ? c : new CellText(string.Empty, null);
                    var text = UpdateOriginals.Normalize(cell.Text);
                    if (cell.Problem is null && UpdateOriginals.Hash(text) == hash) continue;

                    // Writing a value the export had to shorten would delete the rest of it.
                    if (text.EndsWith(SpreadsheetWriter.ShortenedMarker, StringComparison.Ordinal))
                    {
                        shortened++;
                        continue;
                    }

                    edits.Add(new CellEdit(number, attributes[index], text, hash, cell.Problem));
                }
            }

            if (duplicates.Count > 0)
            {
                // Which of the rows is meant can't be known, so none of them is used.
                edits.RemoveAll(e => duplicates.Contains(e.AbsoluteNumber));
                _notes.Add($"The sheet '{original.Sheet}' has more than one row for object(s) {string.Join(", ", duplicates.Distinct().Take(20))}, so they are ignored.");
            }

            if (shortened > 0) _notes.Add($"The sheet '{original.Sheet}' has {shortened} value(s) that were too long for Excel and had to be shortened, so they are ignored.");
            if (newRows > 0) _notes.Add($"The sheet '{original.Sheet}' has {newRows} row(s) that were not exported. New objects can't be created from Excel, so they are ignored.");
            return edits;
        }

        /// <summary>The rows of a sheet as 0-based column → text, read one by one; null if there is no such sheet.</summary>
        private IEnumerable<Dictionary<int, CellText>>? Rows(string sheetName)
        {
            var sheet = _workbook.Workbook?.Sheets?.Elements<Sheet>().FirstOrDefault(s => s.Name?.Value == sheetName);
            return sheet?.Id?.Value is { } id && _workbook.GetPartById(id) is WorksheetPart part ? Stream(part) : null;
        }

        private IEnumerable<Dictionary<int, CellText>> Stream(WorksheetPart part)
        {
            using var reader = OpenXmlReader.Create(part);
            while (reader.Read())
            {
                if (reader.ElementType != typeof(Row) || !reader.IsStartElement) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var cells = new Dictionary<int, CellText>();
                var next = 0;
                foreach (var cell in reader.LoadCurrentElement()!.Elements<Cell>())
                {
                    var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : next;
                    next = column + 1;
                    cells[column] = Text(cell);
                }

                yield return cells;
            }
        }

        private CellText Text(Cell cell)
        {
            var raw = cell.CellValue?.Text ?? string.Empty;
            var type = cell.DataType?.Value;
            if (type == CellValues.InlineString) return new(Unescape(cell.InlineString is { } inline ? PlainText(inline) : string.Empty), null);
            if (type == CellValues.SharedString)
            {
                return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < _shared.Count
                    ? new(Unescape(_shared[i]), null)
                    : new(string.Empty, "The cell can't be read.");
            }

            if (type == CellValues.String) return new(Unescape(raw), null);
            if (type == CellValues.Boolean) return new(raw == "1" ? "True" : "False", null);
            if (type == CellValues.Error) return new(raw, $"The cell shows an Excel error ({raw}).");
            if (raw.Length == 0) return new(string.Empty, null);
            if (type == CellValues.Date || _dateStyles.Contains(cell.StyleIndex?.Value ?? 0))
            {
                return new(raw, "Excel turned this into a date. Format the cell as Text and type the value again as DOORS shows it.");
            }

            // Excel stores 0.1 as 0.10000000000000001; use what it shows.
            return new(double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? Math.Abs(number) < 1e15 && number == Math.Truncate(number)
                    ? number.ToString("0", CultureInfo.InvariantCulture)
                    : number.ToString("G15", CultureInfo.InvariantCulture)
                : raw, null);
        }

        /// <summary>The text of a string item without phonetic hints; formatted text is stored in runs.</summary>
        private static string PlainText(OpenXmlElement item) =>
            string.Concat(item.ChildElements.Select(e => e switch
            {
                Text t => t.Text,
                Run r => r.Text?.Text ?? string.Empty,
                _ => string.Empty,
            }));

        /// <summary>Reverses Excel's <c>_xHHHH_</c> escapes (see <see cref="SpreadsheetWriter.CellText"/>).</summary>
        private static string Unescape(string value)
        {
            if (!value.Contains("_x", StringComparison.OrdinalIgnoreCase)) return value;
            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '_' && i + 6 < value.Length && value[i + 1] is 'x' or 'X' && value[i + 6] == '_'
                    && ushort.TryParse(value.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                {
                    sb.Append((char)code);
                    i += 6;
                }
                else
                {
                    sb.Append(value[i]);
                }
            }

            return sb.ToString();
        }

        private static int ColumnIndex(string reference)
        {
            var index = 0;
            foreach (var c in reference.TakeWhile(char.IsAsciiLetter)) index = index * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
            return index - 1;
        }

        /// <summary>The cell styles that show a number as a date or time.</summary>
        private HashSet<uint> DateStyles()
        {
            var sheet = _workbook.WorkbookStylesPart?.Stylesheet;
            var custom = sheet?.NumberingFormats?.Elements<NumberingFormat>()
                .Where(f => f.NumberFormatId?.Value is not null && IsDateFormat(f.FormatCode?.Value ?? string.Empty))
                .Select(f => f.NumberFormatId!.Value).ToHashSet() ?? [];
            var result = new HashSet<uint>();
            uint index = 0;
            foreach (var format in sheet?.CellFormats?.Elements<CellFormat>() ?? [])
            {
                var id = format.NumberFormatId?.Value ?? 0;
                if (id is (>= 14 and <= 22) or (>= 27 and <= 36) or (>= 45 and <= 47) or (>= 50 and <= 58) || custom.Contains(id)) result.Add(index);
                index++;
            }

            return result;
        }

        private static bool IsDateFormat(string code)
        {
            var quoted = false;
            for (var i = 0; i < code.Length; i++)
            {
                var c = code[i];
                if (c == '"') quoted = !quoted;
                else if (quoted) continue;
                else if (c == '\\') i++;
                else if (c == '[')
                {
                    var end = code.IndexOf(']', i);
                    if (end < 0) return false;
                    if (code[(i + 1)..end].All(x => x is 'h' or 'm' or 's' or 'H' or 'M' or 'S')) return true;
                    i = end;
                }
                else if (c is 'y' or 'Y' or 'd' or 'D' or 'h' or 'H' or 's' or 'S' or 'm' or 'M') return true;
            }

            return false;
        }
    }
}
