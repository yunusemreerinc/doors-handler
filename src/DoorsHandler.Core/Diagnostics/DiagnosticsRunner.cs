using System.Diagnostics;
using System.Globalization;
using System.Text;
using DoorsHandler.Core.Dxl;

namespace DoorsHandler.Core.Diagnostics;

public enum DiagnosticStatus
{
    Passed,
    Warning,
    Failed,
    Skipped,
}

/// <summary>The outcome of one diagnostic check.</summary>
/// <param name="Area">"Environment" or "DOORS".</param>
/// <param name="Summary">One line for the results list.</param>
/// <param name="Details">More lines for the report (error details, versions, …).</param>
public sealed record DiagnosticResult(
    string Area,
    string Name,
    DiagnosticStatus Status,
    string Summary,
    string Details = "",
    TimeSpan? Duration = null)
{
    public string StatusText => Status switch
    {
        DiagnosticStatus.Passed => "OK",
        DiagnosticStatus.Warning => "Warning",
        DiagnosticStatus.Failed => "Failed",
        _ => "Not run",
    };

    public string DurationText => Duration is { } d
        ? d.TotalSeconds >= 1 ? $"{d.TotalSeconds:0.0} s" : $"{d.TotalMilliseconds:0} ms"
        : string.Empty;
}

/// <summary>Checks of the Windows side (COM registration, DOORS processes); implemented by the desktop app.</summary>
public interface IEnvironmentInspector
{
    IReadOnlyList<DiagnosticResult> Inspect();
}

/// <param name="RootFolder">Folder whose contents are listed; "/" when empty.</param>
/// <param name="TestModule">Formal module to read; null to use the first formal module in the root folder.</param>
public sealed record DiagnosticsOptions(string? RootFolder, string? TestModule);

/// <summary>
/// Tries each DOORS operation the app uses once, read-only, and reports what works: the DXL round
/// trip, non-English characters, listing a folder, reading a module, which figure and link
/// functions this DOORS version supports, reading links, and listing and reading baselines.
/// </summary>
/// <remarks>
/// Every check runs on its own; a failure doesn't stop the next one, except that a lost connection
/// or cancelling skips the remaining DOORS checks. Nothing is written to DOORS.
/// </remarks>
public static class DiagnosticsRunner
{
    public const string EnvironmentArea = "Environment";
    public const string DoorsArea = "DOORS";

    /// <summary>Text sent to DOORS and back: Turkish, German and symbol characters next to plain ASCII.</summary>
    public const string EncodingSample = "ASCII 123 | Türkçe ğüşıöç İĞŞ | Deutsch äöüß | µ ° € §";

    public static async Task<IReadOnlyList<DiagnosticResult>> RunAsync(
        IDoorsClient? client,
        IEnvironmentInspector? environment,
        DiagnosticsOptions options,
        IProgress<DiagnosticResult>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<DiagnosticResult>();
        void Add(DiagnosticResult r)
        {
            results.Add(r);
            progress?.Report(r);
        }

        if (environment is not null)
        {
            IReadOnlyList<DiagnosticResult> found;
            try
            {
                found = environment.Inspect();
            }
            catch (Exception ex)
            {
                found = [new(EnvironmentArea, "Windows environment", DiagnosticStatus.Failed, "The environment could not be inspected.", ex.ToString())];
            }

            foreach (var r in found) Add(r);
        }

        var checks = new DoorsChecks(client, options);
        foreach (var (name, check) in checks.All())
        {
            if (checks.SkipReason is { } reason)
            {
                Add(new(DoorsArea, name, DiagnosticStatus.Skipped, reason));
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                checks.SkipReason = "Cancelled.";
                Add(new(DoorsArea, name, DiagnosticStatus.Skipped, checks.SkipReason));
                continue;
            }

            var watch = Stopwatch.StartNew();
            DiagnosticResult result;
            try
            {
                result = await check(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                checks.SkipReason = "Cancelled.";
                result = new(DoorsArea, name, DiagnosticStatus.Skipped, "Cancelled while running.");
            }
            catch (Exception ex)
            {
                if (ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost })
                {
                    checks.SkipReason = "Not run: the connection to DOORS was lost.";
                }

                var report = DoorsErrorReport.Create(name, ex);
                result = new(DoorsArea, name, DiagnosticStatus.Failed, report.Reason, report.Details);
            }

            watch.Stop();
            Add(result with { Name = name, Duration = result.Status == DiagnosticStatus.Skipped ? null : watch.Elapsed });
        }

        return results;
    }

    /// <summary>The DOORS checks, in order; later checks use what earlier ones found.</summary>
    private sealed class DoorsChecks(IDoorsClient? client, DiagnosticsOptions options)
    {
        private readonly IDoorsDiagnostics? _diagnostics = client as IDoorsDiagnostics;
        private string? _module;
        private DoorsBaseline? _newestBaseline;

        public string? SkipReason { get; set; } = client is null || !client.IsConnected
            ? "Not run: not connected. Click Connect, then run the diagnostics again."
            : null;

        private IDoorsClient Client => client!;

        public IEnumerable<(string Name, Func<CancellationToken, Task<DiagnosticResult>> Check)> All()
        {
            yield return ("DXL round trip", Ping);
            yield return ("Non-English characters", Encoding);
            yield return ("List folder", ListFolder);
            yield return ("Read module", ReadModule);
            yield return ("Figure and link functions", Support);
            yield return ("Read links", ReadLinks);
            yield return ("List baselines", ListBaselines);
            yield return ("Read baseline", ReadBaseline);
        }

        private string? _echo;

        private async Task<DiagnosticResult> Ping(CancellationToken ct)
        {
            if (_diagnostics is null) return Skip("This connection type doesn't support the round-trip check.");
            var ping = await _diagnostics.PingAsync(EncodingSample, ct).ConfigureAwait(false);
            _echo = ping.Echo;
            var limit = _diagnostics.ExecutionCycleLimit == 0
                ? "no limit"
                : _diagnostics.ExecutionCycleLimit.ToString("N0", CultureInfo.InvariantCulture) + " cycles";
            var details = $"User: {ping.Session.UserName}\nDatabase: {ping.Session.DatabaseName}\nDOORS version: {ping.Session.Version}\nDXL run limit: {limit}";
            return ping.Elapsed > TimeSpan.FromSeconds(5)
                ? Result(DiagnosticStatus.Warning, $"DOORS answered, but slowly ({ping.Elapsed.TotalSeconds:0.0} s). DOORS may be busy, or a dialog may be open in DOORS.", details)
                : Result(DiagnosticStatus.Passed, $"DOORS {ping.Session.Version} answered as {ping.Session.UserName} on {ping.Session.DatabaseName}.", details);
        }

        private Task<DiagnosticResult> Encoding(CancellationToken ct)
        {
            if (_echo is null) return Task.FromResult(Skip("Needs the DXL round trip."));
            if (_echo == EncodingSample)
            {
                return Task.FromResult(Result(DiagnosticStatus.Passed, "Non-English characters come back unchanged.", $"Sent and received: {EncodingSample}"));
            }

            var wrong = EncodingSample.Where((c, i) => c > 127 && (i >= _echo.Length || _echo[i] != c)).Distinct().ToArray();
            return Task.FromResult(Result(DiagnosticStatus.Warning,
                "Some non-English characters change on the way to DOORS and back, so such characters in DOORS text may be exported wrongly.",
                $"Sent:     {EncodingSample}\nReceived: {_echo}\nFirst differing characters: {new string(wrong.Take(10).ToArray())}\nCodes sent:     {Codes(EncodingSample)}\nCodes received: {Codes(_echo)}"));
        }

        private async Task<DiagnosticResult> ListFolder(CancellationToken ct)
        {
            var root = string.IsNullOrWhiteSpace(options.RootFolder) ? "/" : options.RootFolder!;
            var listing = await Client.ListItemsAsync(root, recursive: false, ct).ConfigureAwait(false);
            _module = options.TestModule
                ?? listing.Items.FirstOrDefault(i => i.Type == DoorsItemType.Formal)?.FullName;
            var counts = string.Join(", ", listing.Items.GroupBy(i => i.Type).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"));
            var summary = $"Listed {DxlScripts.NormalizePath(root)}: {listing.Items.Count} item(s)" + (counts.Length > 0 ? $" ({counts})." : ".");
            return listing.Warnings.Count > 0
                ? Result(DiagnosticStatus.Warning, summary + $" {listing.Warnings.Count} warning(s).", string.Join("\n", listing.Warnings))
                : Result(DiagnosticStatus.Passed, summary);
        }

        private async Task<DiagnosticResult> ReadModule(CancellationToken ct)
        {
            if (_module is null) return Skip("No formal module to read: select one in the list, or list a folder that contains one, and run again.");
            var content = await Client.ReadModuleAsync(_module, ct).ConfigureAwait(false);
            var summary = $"Read {content.FullName}: {content.Objects.Count:N0} object(s), {content.AttributeDefinitions.Count} user-defined attribute(s).";
            return content.Warnings.Count > 0
                ? Result(DiagnosticStatus.Warning, summary + $" {content.Warnings.Count} warning(s).", string.Join("\n", content.Warnings))
                : Result(DiagnosticStatus.Passed, summary);
        }

        private async Task<DiagnosticResult> Support(CancellationToken ct)
        {
            if (_diagnostics is null) return Skip("This connection type doesn't support the check.");
            var support = await _diagnostics.CheckDxlSupportAsync(ct).ConfigureAwait(false);
            var figures = support.Figures.Ole switch
            {
                OleFigureApi.ExportPicturePng => "OLE objects as PNG (exportPicture)",
                OleFigureApi.OleSaveBitmap => "OLE objects as BMP (oleSaveBitmap)",
                _ => "OLE objects: not supported",
            } + (support.Figures.Pictures ? "; picture objects" : "; picture objects: not supported");
            var links = support.Links;
            var linkText = string.Join("; ",
                links.Target is null ? "outgoing links: not supported" : links.Target.Contains("targetVersion", StringComparison.Ordinal) ? "outgoing links (targetVersion)" : "outgoing links (target)",
                links.Source is null ? "incoming links: not supported" : links.Source.Contains("sourceVersion", StringComparison.Ordinal) ? "incoming links (sourceVersion)" : "incoming links (source)",
                links.LinkModule == LinkScripts.NoLinkModule ? "link module names: not supported" : "link module names",
                links.SourceModules ? "opening source modules" : "opening source modules: not supported");
            var details = $"Figures: {figures}\nLinks: {linkText}";
            var doorsMessages = string.Join("\n", new[] { support.Figures.Details, links.Details }.Where(d => !string.IsNullOrWhiteSpace(d)));
            if (doorsMessages.Length > 0) details += "\n\nDOORS messages for the functions that did not compile:\n" + doorsMessages;

            var missing = new List<string>();
            if (!support.Figures.Any) missing.Add("figures");
            if (support.Figures.Any && (support.Figures.Ole == OleFigureApi.None || !support.Figures.Pictures)) missing.Add("some figure types");
            if (!links.Any) missing.Add("links");
            else if (links.Target is null || links.Source is null) missing.Add("one link direction");
            if (links.Any && (links.LinkModule == LinkScripts.NoLinkModule || !links.SourceModules)) missing.Add("some link details");
            return missing.Count == 0
                ? Result(DiagnosticStatus.Passed, "All figure and link functions the app uses are available.", details)
                : Result(DiagnosticStatus.Warning, $"Not available in this DOORS version: {string.Join(", ", missing)}. Send this report to your support team.", details);
        }

        private async Task<DiagnosticResult> ReadLinks(CancellationToken ct)
        {
            if (_module is null) return Skip("Needs a formal module (see Read module).");
            var links = await Client.ReadLinksAsync(_module, openLinkedModules: false, ct).ConfigureAwait(false);
            var outgoing = links.Links.Count(l => l.Direction == DoorsLinkDirection.Outgoing);
            var summary = $"Read {outgoing:N0} outgoing and {links.Links.Count - outgoing:N0} incoming link(s) of {links.ModuleFullName} (linked modules were not opened).";
            return links.Warnings.Count > 0
                ? Result(DiagnosticStatus.Warning, summary + $" {links.Warnings.Count} warning(s).", string.Join("\n", links.Warnings))
                : Result(DiagnosticStatus.Passed, summary);
        }

        private async Task<DiagnosticResult> ListBaselines(CancellationToken ct)
        {
            if (_module is null) return Skip("Needs a formal module (see Read module).");
            var list = await Client.ListBaselinesAsync(_module, ct).ConfigureAwait(false);
            _newestBaseline = list.Baselines.LastOrDefault();
            var summary = list.Baselines.Count == 0
                ? $"{list.ModuleFullName} has no baselines."
                : $"{list.ModuleFullName} has {list.Baselines.Count} baseline(s); newest {_newestBaseline!.Version} ({_newestBaseline.CreatedOnDisplay}).";
            return list.Warnings.Count > 0
                ? Result(DiagnosticStatus.Warning, summary + $" {list.Warnings.Count} warning(s).", string.Join("\n", list.Warnings))
                : Result(DiagnosticStatus.Passed, summary);
        }

        private async Task<DiagnosticResult> ReadBaseline(CancellationToken ct)
        {
            if (_module is null) return Skip("Needs a formal module (see Read module).");
            if (_newestBaseline is null) return Skip("The module has no baseline to read; select a module with baselines to test this.");
            var content = await Client.ReadBaselineAsync(_module, _newestBaseline, ct).ConfigureAwait(false);
            var summary = $"Read baseline {_newestBaseline.Version}: {content.Objects.Count:N0} object(s).";
            return content.Warnings.Count > 0
                ? Result(DiagnosticStatus.Warning, summary + $" {content.Warnings.Count} warning(s).", string.Join("\n", content.Warnings))
                : Result(DiagnosticStatus.Passed, summary);
        }

        private static DiagnosticResult Result(DiagnosticStatus status, string summary, string details = "") =>
            new(DoorsArea, string.Empty, status, summary, details);

        private static DiagnosticResult Skip(string reason) => Result(DiagnosticStatus.Skipped, reason);

        private static string Codes(string s) => string.Join(" ", s.Where(c => c > 127).Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));
    }

    /// <summary>The results as plain text, for the clipboard or a file.</summary>
    /// <param name="facts">"name: value" lines for the header (app version, connection mode, …).</param>
    public static string ToText(IReadOnlyList<DiagnosticResult> results, IEnumerable<KeyValuePair<string, string>> facts, DateTimeOffset createdAt)
    {
        var text = new StringBuilder();
        text.Append("DOORS Handler diagnostics\r\n");
        text.Append("Created: ").Append(createdAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)).Append("\r\n");
        foreach (var (name, value) in facts) text.Append(name).Append(": ").Append(value).Append("\r\n");
        text.Append("Result: ").Append(Overall(results)).Append("\r\n");

        foreach (var area in results.GroupBy(r => r.Area))
        {
            text.Append("\r\n== ").Append(area.Key).Append(" ==\r\n");
            foreach (var r in area)
            {
                text.Append('[').Append(r.StatusText).Append("] ").Append(r.Name);
                if (r.Duration is not null) text.Append(" (").Append(r.DurationText).Append(')');
                text.Append("\r\n    ").Append(r.Summary).Append("\r\n");
                foreach (var line in r.Details.ReplaceLineEndings("\n").Split('\n'))
                {
                    if (line.Length > 0) text.Append("      ").Append(line).Append("\r\n");
                }
            }
        }

        return text.ToString();
    }

    /// <summary>One line summing up the results, e.g. "7 OK, 1 warning, 0 failed, 2 not run".</summary>
    public static string Overall(IReadOnlyList<DiagnosticResult> results)
    {
        int Count(DiagnosticStatus s) => results.Count(r => r.Status == s);
        return $"{Count(DiagnosticStatus.Passed)} OK, {Count(DiagnosticStatus.Warning)} warning(s), {Count(DiagnosticStatus.Failed)} failed, {Count(DiagnosticStatus.Skipped)} not run";
    }
}
