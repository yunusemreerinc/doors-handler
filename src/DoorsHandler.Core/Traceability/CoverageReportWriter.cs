using System.Globalization;
using System.Text;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Quality;

namespace DoorsHandler.Core.Traceability;

/// <summary>Saves a <see cref="CoverageReport"/> as an Excel workbook or a CSV file.</summary>
public static class CoverageReportWriter
{
    private static readonly string[] Headers =
        ["Module", "Absolute Number", "Identifier", "Object", "Covered", "Counted links", "Outgoing links", "Incoming links", "Linked to"];

    public static void WriteExcel(string path, CoverageReport report)
    {
        using var workbook = new SpreadsheetWriter(path);
        workbook.AddSheet("Coverage",
            ["Module", "Checked", "Covered", "Not covered", "Coverage %"],
            report.Modules.Select(m => (IReadOnlyList<object?>)
                [m.ModuleFullName, m.Checked, m.Covered, m.NotCovered, Math.Round(m.Percent, 1).ToString("0.0", CultureInfo.InvariantCulture)])
                .Append(["Total", report.Checked, report.Covered, report.Checked - report.Covered,
                    Math.Round(report.Percent, 1).ToString("0.0", CultureInfo.InvariantCulture)]),
            widths: [60, 10, 10, 12, 12]);
        workbook.AddSheet("Objects", Headers, report.Rows.Select(Row), wrapColumns: [3, 8],
            widths: [40, 10, 14, 50, 9, 9, 9, 9, 60]);
        workbook.AddSheet("Settings", ["Item", "Value"],
        [
            ["Rule", report.RuleText],
            ["Checked at", report.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)],
            ["Note", "The same object linked twice counts once. An incoming link whose source module could not be opened counts as one linked object."],
        ], wrapColumns: [1], widths: [16, 90]);
    }

    /// <param name="separator">Column separator; Excel expects the Windows list separator.</param>
    public static void WriteCsv(string path, CoverageReport report, char separator = ',')
    {
        var csv = new StringBuilder();
        csv.AppendJoin(separator, Headers.Select(h => QualityReportWriter.Cell(h, separator))).Append("\r\n");
        foreach (var row in report.Rows.Select(Row))
        {
            csv.AppendJoin(separator, row.Select(v =>
                QualityReportWriter.Cell(Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty, separator))).Append("\r\n");
        }

        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static IReadOnlyList<object?> Row(CoverageRow r) =>
    [
        r.ModuleFullName, r.AbsoluteNumber, r.Identifier, r.Summary, r.CoveredText, r.CountedLinks, r.OutgoingLinks, r.IncomingLinks, r.LinkedTo,
    ];
}
