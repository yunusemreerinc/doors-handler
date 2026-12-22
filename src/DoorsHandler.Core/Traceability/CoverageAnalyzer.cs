namespace DoorsHandler.Core.Traceability;

/// <summary>Which links make an object count as covered.</summary>
public enum CoverageDirection
{
    /// <summary>Links from the object (e.g. a software requirement derived from a system requirement).</summary>
    Outgoing,

    /// <summary>Links to the object (e.g. a requirement verified by a test case).</summary>
    Incoming,

    /// <summary>Links in either direction.</summary>
    Either,
}

/// <summary>Which objects are checked.</summary>
public enum CoverageScope
{
    /// <summary>Objects with object text; pure headings are left out.</summary>
    Requirements,

    AllObjects,
}

/// <param name="OtherModule">Only links to/from this module count; null for any module.</param>
/// <param name="MinimumLinks">How many linked objects an object needs to count as covered.</param>
public sealed record CoverageSettings(
    CoverageDirection Direction = CoverageDirection.Outgoing,
    CoverageScope Scope = CoverageScope.Requirements,
    string? OtherModule = null,
    int MinimumLinks = 1);

/// <summary>One checked object.</summary>
/// <param name="Links">The counted links of the object (direction, other module, other object).</param>
public sealed record CoverageRow(
    string ModuleFullName,
    int AbsoluteNumber,
    string Identifier,
    string Summary,
    int OutgoingLinks,
    int IncomingLinks,
    int CountedLinks,
    bool Covered,
    IReadOnlyList<DoorsLink> Links)
{
    /// <summary>The counted links' other ends, one per line, with an arrow for the direction.</summary>
    public string LinkedTo => string.Join("\n", Links.Select(l =>
        (l.Direction == DoorsLinkDirection.Outgoing ? "→ " : "← ") + l.OtherText));

    public string CoveredText => Covered ? "Yes" : "No";
}

public sealed record ModuleCoverage(string ModuleFullName, int Checked, int Covered)
{
    public int NotCovered => Checked - Covered;

    /// <summary>Covered objects in percent; 100 when nothing was checked.</summary>
    public double Percent => Checked == 0 ? 100 : 100.0 * Covered / Checked;

    public string PercentText => $"{Percent:0.#} %";
}

public sealed record CoverageReport(
    CoverageSettings Settings,
    DateTimeOffset CheckedAt,
    IReadOnlyList<ModuleCoverage> Modules,
    IReadOnlyList<CoverageRow> Rows)
{
    public int Checked => Modules.Sum(m => m.Checked);

    public int Covered => Modules.Sum(m => m.Covered);

    public double Percent => Checked == 0 ? 100 : 100.0 * Covered / Checked;

    /// <summary>Describes the settings in words, e.g. "requirements with at least 1 outgoing link to any module".</summary>
    public string RuleText
    {
        get
        {
            var objects = Settings.Scope == CoverageScope.Requirements ? "Requirements (objects with text)" : "Objects";
            var direction = Settings.Direction switch
            {
                CoverageDirection.Outgoing => "outgoing",
                CoverageDirection.Incoming => "incoming",
                _ => "outgoing or incoming",
            };
            var links = Settings.MinimumLinks == 1 ? "link" : "links";
            var preposition = Settings.Direction switch
            {
                CoverageDirection.Outgoing => "to",
                CoverageDirection.Incoming => "from",
                _ => "to or from",
            };
            var other = Settings.OtherModule ?? "any module";
            return $"{objects} with at least {Settings.MinimumLinks} {direction} {links} {preposition} {other}";
        }
    }

    public string Summary =>
        $"{Covered:N0} of {Checked:N0} covered ({Percent:0.#} %), {Checked - Covered:N0} not covered, in {Modules.Count} module(s).";
}

/// <summary>
/// Traceability coverage: which objects of the checked modules have the required links. Runs
/// locally on module contents and links already read from DOORS.
/// </summary>
public static class CoverageAnalyzer
{
    public static CoverageReport Analyze(
        IReadOnlyList<(DoorsModuleContent Content, DoorsModuleLinks Links)> modules,
        CoverageSettings settings,
        DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.MinimumLinks, 1);
        var rows = new List<CoverageRow>();
        var summaries = new List<ModuleCoverage>();

        foreach (var (content, moduleLinks) in modules)
        {
            var byObject = moduleLinks.Links.ToLookup(l => l.AbsoluteNumber);
            int checkedCount = 0, coveredCount = 0;
            foreach (var o in content.Objects)
            {
                if (settings.Scope == CoverageScope.Requirements && string.IsNullOrWhiteSpace(o.Text)) continue;

                var links = byObject[o.AbsoluteNumber].ToList();
                var counted = Distinct(links.Where(l => Counts(l, settings))).ToList();
                var covered = counted.Count >= settings.MinimumLinks;
                checkedCount++;
                if (covered) coveredCount++;

                rows.Add(new CoverageRow(
                    content.FullName,
                    o.AbsoluteNumber,
                    o.Identifier,
                    Summary(o),
                    Distinct(links.Where(l => l.Direction == DoorsLinkDirection.Outgoing)).Count(),
                    Distinct(links.Where(l => l.Direction == DoorsLinkDirection.Incoming)).Count(),
                    counted.Count,
                    covered,
                    counted));
            }

            summaries.Add(new ModuleCoverage(content.FullName, checkedCount, coveredCount));
        }

        return new CoverageReport(settings, now, summaries, rows);
    }

    /// <summary>The modules at the other end of the links, for choosing <see cref="CoverageSettings.OtherModule"/>.</summary>
    public static IReadOnlyList<string> LinkedModules(IEnumerable<DoorsModuleLinks> modules) =>
        modules.SelectMany(m => m.Links).Select(l => l.OtherModule).Where(m => m.Length > 0)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToList();

    private static bool Counts(DoorsLink link, CoverageSettings settings) =>
        (settings.Direction == CoverageDirection.Either
            || (settings.Direction == CoverageDirection.Outgoing) == (link.Direction == DoorsLinkDirection.Outgoing))
        && (settings.OtherModule is null || string.Equals(link.OtherModule, settings.OtherModule, StringComparison.Ordinal));

    /// <summary>
    /// The same other object linked twice (e.g. through two link modules) counts once. An incoming link
    /// known only by its source module counts as one linked object.
    /// </summary>
    private static IEnumerable<DoorsLink> Distinct(IEnumerable<DoorsLink> links) =>
        links.DistinctBy(l => (l.Direction, l.OtherModule, l.OtherAbsoluteNumber));

    private static string Summary(DoorsObject o)
    {
        var text = (o.Heading.Length > 0 ? o.Heading : o.Text).ReplaceLineEndings(" ").Trim();
        return text.Length <= 80 ? text : text[..77] + "…";
    }
}
