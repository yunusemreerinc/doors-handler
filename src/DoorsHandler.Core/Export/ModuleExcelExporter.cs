using System.Globalization;

namespace DoorsHandler.Core.Export;

/// <summary>
/// Writes exported modules as an Excel workbook: a "Modules" summary sheet, then one sheet per
/// module with one row per object (system attributes first, then the module's own attributes).
/// </summary>
public static class ModuleExcelExporter
{
    /// <summary>Columns every module sheet starts with, in this order.</summary>
    public static readonly IReadOnlyList<string> StandardColumns =
    [
        "Absolute Number", "Identifier", "Level", "Parent", "Object Heading", "Object Text",
        "Created By", "Created On", "Last Modified By", "Last Modified On",
    ];

    /// <returns>Problems that didn't stop the export.</returns>
    public static IReadOnlyList<string> Write(
        string path,
        IReadOnlyList<ModuleExportResult> results,
        DoorsSessionInfo? session,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        using (var workbook = new SpreadsheetWriter(path))
        {
            workbook.AddSheet(
                "Modules",
                ["Module", "Path", "Objects", "Figures", "Status", "Exported at", "DOORS user", "Database"],
                results.Select(r => (IReadOnlyList<object?>)
                [
                    r.Module.Name,
                    r.Module.FullName,
                    r.Content?.Objects.Count,
                    r.Succeeded ? r.Figures.Count : null,
                    r.Succeeded ? "Exported" : $"Not exported: {r.Error?.Message}",
                    exportedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                    session?.UserName,
                    session?.DatabaseName,
                ]),
                widths: [30, 50, 10, 10, 40, 26, 16, 20],
                cancellationToken: cancellationToken);

            foreach (var result in results.Where(r => r.Succeeded))
            {
                var content = result.Content!;
                var attributes = content.AttributeDefinitions.Select(a => a.Name)
                    .Where(name => !StandardColumns.Contains(name, StringComparer.Ordinal))
                    .ToList();
                var figuresByObject = result.Figures.ToLookup(f => f.AbsoluteNumber);
                var hasFigures = result.Figures.Count > 0;

                var headers = StandardColumns.Concat(attributes).ToList();
                if (hasFigures) headers.Add("Figures");

                var widths = new List<double?> { 10, 14, 7, 9, 40, 80, 16, 18, 16, 18 };
                widths.AddRange(attributes.Select(_ => (double?)20));
                if (hasFigures) widths.Add(40);

                var rows = content.Objects.Select(o =>
                {
                    var row = new List<object?>
                    {
                        o.AbsoluteNumber, o.Identifier, o.Level, o.ParentAbsoluteNumber, o.Heading, o.Text,
                        o.CreatedBy, o.CreatedOn, o.LastModifiedBy, o.LastModifiedOn,
                    };
                    row.AddRange(attributes.Select(a => (object?)(o.Attributes.TryGetValue(a, out var v) ? v : null)));
                    if (hasFigures) row.Add(string.Join("\n", figuresByObject[o.AbsoluteNumber].Select(f => f.Path)));
                    return (IReadOnlyList<object?>)row;
                });

                var written = workbook.AddSheet(result.Module.Name, headers, rows, wrapColumns: [4, 5], widths: widths,
                    cancellationToken: cancellationToken);
                if (written < content.Objects.Count)
                {
                    warnings.Add($"'{result.Module.FullName}': only the first {written:N0} of {content.Objects.Count:N0} objects fit into an Excel sheet.");
                }
            }

            if (workbook.TruncatedCells > 0)
            {
                warnings.Add($"{workbook.TruncatedCells} value(s) were longer than Excel allows in a cell ({SpreadsheetWriter.MaxCellCharacters:N0} characters) and were shortened. Export to JSON to keep them complete.");
            }
        }

        return warnings;
    }
}
