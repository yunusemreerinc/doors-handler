using System.Globalization;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Writing;

/// <summary>
/// The record of an update: every value before and after. It is created before anything is written,
/// so the old values are on disk even if the app or DOORS stops halfway.
/// </summary>
public static class UpdateLog
{
    /// <summary>A new file name next to the edited workbook.</summary>
    public static string PathFor(string workbookPath, DateTime now) => Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(workbookPath))!,
        $"{Path.GetFileNameWithoutExtension(workbookPath)}_changes_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.xlsx");

    /// <summary>Writes the log; <paramref name="results"/> is null before writing starts.</summary>
    public static void Write(string path, IReadOnlyList<UpdateItem> items, IReadOnlyList<UpdateResult>? results, DoorsSessionInfo session)
    {
        var byItem = results?.ToDictionary(r => (r.Item.Module, r.Item.AbsoluteNumber, r.Item.Attribute));
        using var workbook = new SpreadsheetWriter(path);
        workbook.AddSheet("Changes",
            ["Module", "Absolute Number", "Identifier", "Attribute", "Old value", "New value", "Result", "Details", "DOORS user", "Database"],
            items.Select(i =>
            {
                var result = byItem?.GetValueOrDefault((i.Module, i.AbsoluteNumber, i.Attribute));
                return (IReadOnlyList<object?>)
                [
                    i.Module, i.AbsoluteNumber, i.Identifier, i.Attribute, i.CurrentValue, i.NewValue,
                    result is null ? "Started, not finished" : Describe(result.Outcome), result?.Message, session.UserName, session.DatabaseName,
                ];
            }),
            wrapColumns: [4, 5, 7], widths: [40, 10, 14, 22, 60, 60, 20, 50, 16, 20]);
    }

    public static string Describe(UpdateOutcome outcome) => outcome switch
    {
        UpdateOutcome.Written => "Written",
        UpdateOutcome.NotWritten => "Not written",
        _ => "Check in DOORS",
    };
}
