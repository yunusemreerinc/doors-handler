namespace DoorsHandler.Core.Comparison;

/// <summary>An object linked to a changed object, which may need review because of the change.</summary>
public sealed record ImpactRow(ObjectChange Change, DoorsLink Link)
{
    public string DirectionText => Link.Direction == DoorsLinkDirection.Outgoing ? "→ links to" : "← linked from";

    public string LinkModuleName => Link.LinkModule.Length == 0 ? string.Empty : Link.LinkModule[(Link.LinkModule.LastIndexOf('/') + 1)..];
}

/// <summary>
/// Direct change impact: for each added or modified object, the objects linked to it in the
/// current version of the module.
/// </summary>
/// <param name="WithoutLinks">Changed objects that have no links, so nothing linked needs review.</param>
/// <param name="Notes">Limits, e.g. that deleted objects' links are no longer known.</param>
public sealed record ChangeImpactReport(
    IReadOnlyList<ImpactRow> Rows,
    IReadOnlyList<ObjectChange> WithoutLinks,
    IReadOnlyList<string> Notes)
{
    /// <summary>Distinct objects (module and absolute number) that may need review.</summary>
    public int ImpactedObjects => Rows.Select(r => (r.Link.OtherModule, r.Link.OtherAbsoluteNumber)).Distinct().Count();

    public int ImpactedModules => Rows.Select(r => r.Link.OtherModule).Distinct(StringComparer.Ordinal).Count();

    public string Summary => Rows.Count == 0
        ? "No linked objects are affected by the changes."
        : $"{ImpactedObjects:N0} linked object(s) in {ImpactedModules:N0} module(s) may need review.";
}

public static class ChangeImpactAnalyzer
{
    /// <param name="currentLinks">The links of the module's current version.</param>
    /// <param name="toIsCurrent">Whether the newer side of the comparison is the current version.</param>
    public static ChangeImpactReport Analyze(ModuleComparison comparison, DoorsModuleLinks currentLinks, bool toIsCurrent)
    {
        var links = currentLinks.Links.ToLookup(l => l.AbsoluteNumber);
        var rows = new List<ImpactRow>();
        var withoutLinks = new List<ObjectChange>();
        foreach (var change in comparison.Changes.Where(c => c.Kind != ObjectChangeKind.Deleted))
        {
            var linked = links[change.AbsoluteNumber]
                .DistinctBy(l => (l.Direction, l.OtherModule, l.OtherAbsoluteNumber))
                .ToList();
            if (linked.Count == 0) withoutLinks.Add(change);
            rows.AddRange(linked.Select(l => new ImpactRow(change, l)));
        }

        var notes = new List<string>();
        if (comparison.Deleted > 0)
        {
            notes.Add("Deleted objects are not listed: their links no longer exist in the current version. Check what was linked to them in the older version.");
        }

        if (!toIsCurrent)
        {
            notes.Add($"Links are those of the current version, not of {comparison.ToLabel}.");
        }

        notes.AddRange(currentLinks.Warnings);
        return new ChangeImpactReport(rows, withoutLinks, notes);
    }
}
