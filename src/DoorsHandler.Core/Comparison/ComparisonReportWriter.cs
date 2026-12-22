using System.Globalization;
using System.Text;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Quality;

namespace DoorsHandler.Core.Comparison;

/// <summary>Saves a <see cref="ModuleComparison"/> (and optional change impact) as an Excel workbook or a CSV file.</summary>
public static class ComparisonReportWriter
{
    private static readonly string[] ChangeHeaders =
        ["Absolute Number", "Identifier", "Change", "Object", "Changed fields", "Last Modified By", "Last Modified On"];

    public static void WriteExcel(string path, ModuleComparison comparison, ChangeImpactReport? impact, DateTimeOffset createdAt)
    {
        using var workbook = new SpreadsheetWriter(path);
        var summary = new List<IReadOnlyList<object?>>
        {
            new object?[] { "Module", comparison.ModuleFullName },
            new object?[] { "Compared", $"{comparison.FromLabel} → {comparison.ToLabel}" },
            new object?[] { "Added", comparison.Added },
            new object?[] { "Deleted", comparison.Deleted },
            new object?[] { "Modified", comparison.Modified },
            new object?[] { "Unchanged", comparison.Unchanged },
        };
        if (impact is not null) summary.Add(new object?[] { "Change impact", impact.Summary });
        summary.Add(new object?[] { "Created", createdAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) });
        summary.AddRange(comparison.Notes.Concat(impact?.Notes ?? []).Select(n => (IReadOnlyList<object?>)new object?[] { "Note", n }));
        workbook.AddSheet("Summary", ["Item", "Value"], summary, wrapColumns: [1], widths: [18, 100]);

        workbook.AddSheet("Changes", ChangeHeaders, comparison.Changes.Select(ChangeRow), wrapColumns: [3],
            widths: [10, 14, 10, 60, 30, 16, 18]);

        workbook.AddSheet("Field changes",
            ["Absolute Number", "Identifier", "Change", "Field", "Before", "After"],
            comparison.Changes.SelectMany(FieldRows), wrapColumns: [4, 5], widths: [10, 14, 10, 18, 60, 60]);

        if (impact is not null)
        {
            workbook.AddSheet("Impact",
                ["Changed object", "Change", "Changed fields", "Direction", "Link module", "Linked module", "Linked absolute number", "Linked identifier", "Linked object"],
                impact.Rows.Select(r => (IReadOnlyList<object?>)
                [
                    r.Change.Identifier, Kind(r.Change.Kind), r.Change.ChangedFields, r.DirectionText, r.LinkModuleName,
                    r.Link.OtherModule, r.Link.OtherAbsoluteNumber, r.Link.OtherIdentifier, r.Link.OtherSummary,
                ]),
                wrapColumns: [8], widths: [14, 10, 24, 14, 22, 40, 10, 14, 60]);
        }
    }

    /// <summary>Writes one row per changed field (and one per added or deleted object).</summary>
    /// <param name="separator">Column separator; Excel expects the Windows list separator.</param>
    public static void WriteCsv(string path, ModuleComparison comparison, char separator = ',')
    {
        var csv = new StringBuilder();
        string[] headers = ["Absolute Number", "Identifier", "Change", "Field", "Before", "After"];
        csv.AppendJoin(separator, headers.Select(h => QualityReportWriter.Cell(h, separator))).Append("\r\n");
        foreach (var row in comparison.Changes.SelectMany(FieldRows))
        {
            csv.AppendJoin(separator, row.Select(v =>
                QualityReportWriter.Cell(Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty, separator))).Append("\r\n");
        }

        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Kind(ObjectChangeKind kind) => kind.ToString();

    private static IReadOnlyList<object?> ChangeRow(ObjectChange c) =>
        [c.AbsoluteNumber, c.Identifier, Kind(c.Kind), c.Summary, c.ChangedFields, c.LastModifiedBy, c.LastModifiedOn];

    private static IEnumerable<IReadOnlyList<object?>> FieldRows(ObjectChange c)
    {
        switch (c.Kind)
        {
            case ObjectChangeKind.Added:
                yield return [c.AbsoluteNumber, c.Identifier, Kind(c.Kind), "", "", Content(c.After!)];
                break;
            case ObjectChangeKind.Deleted:
                yield return [c.AbsoluteNumber, c.Identifier, Kind(c.Kind), "", Content(c.Before!), ""];
                break;
            default:
                foreach (var f in c.Changes) yield return [c.AbsoluteNumber, c.Identifier, Kind(c.Kind), f.Field, f.Before, f.After];
                break;
        }
    }

    private static string Content(DoorsObject o) =>
        o.Heading.Length > 0 && o.Text.Length > 0 ? $"{o.Heading}\n{o.Text}" : o.Heading + o.Text;
}
