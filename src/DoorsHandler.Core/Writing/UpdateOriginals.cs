using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Writing;

/// <summary>
/// The hidden sheet of an Excel export: a short hash of every exported value. Comparing it with the
/// workbook shows which cells people edited; comparing it with DOORS shows which values changed
/// there since the export, so an old workbook never silently undoes someone else's work.
/// </summary>
internal sealed class UpdateOriginals(DoorsSessionInfo? session, DateTimeOffset exportedAt)
{
    public const string SheetName = "DOORS Handler data";
    public const string Format = "1";

    /// <summary>Characters per hash: 6 bytes as Base64.</summary>
    public const int HashLength = 8;

    private readonly List<(string Sheet, DoorsModuleContent Content, IReadOnlyList<string> Attributes)> _modules = [];

    public void AddModule(string sheet, DoorsModuleContent content, IReadOnlyList<string> attributes) =>
        _modules.Add((sheet, content, attributes));

    public void WriteTo(SpreadsheetWriter workbook, CancellationToken cancellationToken)
    {
        if (_modules.Count == 0) return;
        workbook.AddSheet(SheetName, ["Used by DOORS Handler to update DOORS from this workbook. Do not change.", "", "", ""],
            Rows(), hidden: true, cancellationToken: cancellationToken);
    }

    private IEnumerable<IReadOnlyList<object?>> Rows()
    {
        yield return ["F", Format, session?.DatabaseName, exportedAt.ToString("O", CultureInfo.InvariantCulture)];
        foreach (var (sheet, content, attributes) in _modules)
        {
            yield return ["M", sheet, content.FullName, JsonSerializer.Serialize(attributes)];
            var hashes = new StringBuilder();
            foreach (var o in content.Objects)
            {
                hashes.Clear().Append(Hash(o.Heading)).Append(Hash(o.Text));
                foreach (var a in attributes) hashes.Append(Hash(o.Attributes.GetValueOrDefault(a) ?? string.Empty));
                yield return ["O", o.AbsoluteNumber, hashes.ToString(), null];
            }
        }
    }

    /// <summary>The text as it looks after a round trip through Excel, whose line breaks are <c>\n</c> only.</summary>
    public static string Normalize(string value) => value.Replace("\r", string.Empty, StringComparison.Ordinal);

    public static string Hash(string value) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(value))), 0, 6);
}
