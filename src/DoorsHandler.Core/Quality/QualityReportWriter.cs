using System.Globalization;
using System.Text;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Quality;

/// <summary>Saves a <see cref="QualityReport"/> as an Excel workbook or a CSV file.</summary>
public static class QualityReportWriter
{
    private static readonly string[] Headers =
        ["Module", "Absolute Number", "Identifier", "Object", "Rule", "Severity", "Result", "Message"];

    public static void WriteExcel(string path, QualityReport report, QualityProfile profile)
    {
        using var workbook = new SpreadsheetWriter(path);
        workbook.AddSheet("Findings", Headers, report.Results.Select(Row), wrapColumns: [3, 7],
            widths: [40, 10, 14, 40, 18, 12, 14, 70]);
        workbook.AddSheet("Summary", ["Item", "Value"],
        [
            ["Rules", report.ProfileName],
            ["Checked at", report.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)],
            ["Modules", string.Join("\n", report.Modules)],
            ["Objects", report.Objects],
            ["Checks", report.Checks],
            ["Passed", report.Passed],
            ["Findings: errors", report.FindingsWith(QualitySeverity.Error)],
            ["Findings: warnings", report.FindingsWith(QualitySeverity.Warning)],
            ["Findings: information", report.FindingsWith(QualitySeverity.Information)],
            ["Rules not applied", report.NotChecked],
            ["Note", "Findings support a review; they are not a compliance or certification assessment."],
        ], wrapColumns: [1], widths: [24, 80]);
        workbook.AddSheet("Rules", ["Rule", "Severity", "Kind", "Applies to", "Attributes", "Description"],
            profile.Rules.Select(r => (IReadOnlyList<object?>)
                [r.Id, r.Severity.ToString(), r.Kind.ToString(), r.Scope.ToString(), string.Join(", ", r.Fields), r.Description]),
            widths: [18, 12, 16, 14, 30, 70]);
    }

    /// <param name="separator">Column separator; Excel expects the Windows list separator.</param>
    public static void WriteCsv(string path, QualityReport report, char separator = ',')
    {
        var csv = new StringBuilder();
        csv.AppendJoin(separator, Headers.Select(h => Cell(h, separator))).Append("\r\n");
        foreach (var row in report.Results.Select(Row))
        {
            csv.AppendJoin(separator, row.Select(v => Cell(Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty, separator)))
                .Append("\r\n");
        }

        // UTF-8 with BOM so Excel detects the encoding (Turkish characters etc.).
        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static IReadOnlyList<object?> Row(QualityResult r) =>
    [
        r.ModuleFullName, r.AbsoluteNumber, r.Identifier, r.ObjectSummary, r.RuleId, r.Severity.ToString(), r.ResultText, r.Message,
    ];

    /// <summary>
    /// Quotes a CSV cell. Text that a spreadsheet would run as a formula (starting with = + - @) is
    /// prefixed with a tab, so opening the report never runs anything taken from DOORS.
    /// </summary>
    internal static string Cell(string value, char separator)
    {
        if (LooksLikeFormula(value)) value = "\t" + value;
        return value.IndexOfAny([separator, '"', '\r', '\n', '\t']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    internal static bool LooksLikeFormula(string value)
    {
        var start = 0;
        while (start < value.Length && (char.IsWhiteSpace(value[start]) || char.IsControl(value[start]))) start++;
        return start < value.Length && "=+-@＝＋－＠".Contains(value[start]);
    }
}
