namespace DoorsHandler.Core.Export;

/// <summary>File formats the module contents can be exported to.</summary>
public enum ModuleExportFormat
{
    /// <summary>One JSON file with every module, for other programs.</summary>
    Json,

    /// <summary>An Excel workbook with a summary sheet and one sheet per module.</summary>
    Excel,

    /// <summary>A self-contained HTML report that opens in any browser and prints well.</summary>
    Html,
}

public static class ModuleExportFormats
{
    public static string Extension(this ModuleExportFormat format) => format switch
    {
        ModuleExportFormat.Excel => ".xlsx",
        ModuleExportFormat.Html => ".html",
        _ => ".json",
    };

    /// <summary>The format for a file name chosen by the user, from its extension; null if unknown.</summary>
    public static ModuleExportFormat? FromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => ModuleExportFormat.Json,
        ".xlsx" => ModuleExportFormat.Excel,
        ".html" or ".htm" => ModuleExportFormat.Html,
        _ => null,
    };

    /// <summary>
    /// Writes the exported modules in <paramref name="format"/>. Writes to a temporary file first,
    /// so an existing file is only replaced by a complete one.
    /// </summary>
    /// <returns>Problems that didn't stop the export (e.g. values Excel had to shorten).</returns>
    public static async Task<IReadOnlyList<string>> WriteAsync(
        ModuleExportFormat format,
        string path,
        IReadOnlyList<ModuleExportResult> results,
        DoorsSessionInfo? session,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default,
        string? figuresFolder = null)
    {
        switch (format)
        {
            case ModuleExportFormat.Excel:
                return await Task.Run(() => WriteAtomically(path, temp =>
                    ModuleExcelExporter.Write(temp, results, session, exportedAt, cancellationToken)), cancellationToken)
                    .ConfigureAwait(false);
            case ModuleExportFormat.Html:
                var html = ModuleHtmlExporter.ToHtml(results, session, exportedAt);
                await Task.Run(() => WriteAtomically(path, temp =>
                {
                    File.WriteAllText(temp, html, new System.Text.UTF8Encoding(false));
                    return [];
                }), cancellationToken).ConfigureAwait(false);
                return [];
            default:
                await ModuleJsonExporter.WriteAsync(path, results, session, exportedAt, cancellationToken, figuresFolder)
                    .ConfigureAwait(false);
                return [];
        }
    }

    private static IReadOnlyList<string> WriteAtomically(string path, Func<string, IReadOnlyList<string>> write)
    {
        var full = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var warnings = write(temp);
            File.Move(temp, full, overwrite: true);
            return warnings;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
