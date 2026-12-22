using System.Globalization;

namespace DoorsHandler.Core.Comparison;

public enum ObjectChangeKind
{
    Added,
    Deleted,
    Modified,
    Unchanged,
}

/// <summary>One changed value of an object.</summary>
/// <param name="Field">"Object Heading", "Object Text", "Position" or an attribute name.</param>
public sealed record FieldChange(string Field, string Before, string After);

/// <summary>One object and how it changed between two versions of a module.</summary>
/// <param name="Identifier">The identifier in the newer version, or in the older one for a deleted object.</param>
/// <param name="Summary">Heading or the start of the text, from the newer version (older for a deleted object).</param>
/// <param name="LastModifiedBy">"Last Modified By" in the newer version; empty for a deleted object.</param>
public sealed record ObjectChange(
    int AbsoluteNumber,
    string Identifier,
    ObjectChangeKind Kind,
    string Summary,
    IReadOnlyList<FieldChange> Changes,
    string LastModifiedBy,
    string LastModifiedOn,
    DoorsObject? Before,
    DoorsObject? After)
{
    /// <summary>The names of the changed fields, e.g. "Object Text, Priority".</summary>
    public string ChangedFields => string.Join(", ", Changes.Select(c => c.Field));

    public bool IsChange => Kind != ObjectChangeKind.Unchanged;
}

/// <summary>The differences between two versions of one formal module.</summary>
/// <param name="FromLabel">The older version, e.g. "Baseline 1.0".</param>
/// <param name="ToLabel">The newer version, e.g. "Current version".</param>
/// <param name="Notes">Limits of the comparison, e.g. attributes that exist in only one version.</param>
public sealed record ModuleComparison(
    string ModuleFullName,
    string FromLabel,
    string ToLabel,
    IReadOnlyList<ObjectChange> Objects,
    IReadOnlyList<string> Notes)
{
    public int Added => Count(ObjectChangeKind.Added);
    public int Deleted => Count(ObjectChangeKind.Deleted);
    public int Modified => Count(ObjectChangeKind.Modified);
    public int Unchanged => Count(ObjectChangeKind.Unchanged);

    public IEnumerable<ObjectChange> Changes => Objects.Where(o => o.IsChange);

    public string Summary => Added + Deleted + Modified == 0
        ? $"No differences between {FromLabel} and {ToLabel} ({Unchanged:N0} objects)."
        : $"{Added:N0} added, {Deleted:N0} deleted, {Modified:N0} modified, {Unchanged:N0} unchanged ({FromLabel} → {ToLabel}).";

    private int Count(ObjectChangeKind kind) => Objects.Count(o => o.Kind == kind);
}

/// <summary>
/// Compares two versions of a formal module object by object. Objects are matched by their
/// absolute number, which DOORS never reuses within a module.
/// </summary>
/// <remarks>
/// Compared: heading, text, position (parent and level) and the user-defined attributes that exist
/// in both versions. Line endings are normalised; everything else (case, spaces) counts as a change.
/// "Last Modified By/On" and other system attributes are not compared, and a change of order among
/// objects with the same parent is not reported.
/// </remarks>
public static class ModuleComparer
{
    public const string HeadingField = "Object Heading";
    public const string TextField = "Object Text";
    public const string PositionField = "Position";

    public static ModuleComparison Compare(DoorsModuleContent from, DoorsModuleContent to, string fromLabel, string toLabel)
    {
        var notes = new List<string>();
        var fromAttributes = from.AttributeDefinitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var toAttributes = to.AttributeDefinitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var common = to.AttributeDefinitions.Select(d => d.Name).Where(fromAttributes.Contains).ToList();
        var onlyFrom = from.AttributeDefinitions.Select(d => d.Name).Where(n => !toAttributes.Contains(n)).ToList();
        var onlyTo = to.AttributeDefinitions.Select(d => d.Name).Where(n => !fromAttributes.Contains(n)).ToList();
        if (onlyFrom.Count > 0) notes.Add($"Attributes only in {fromLabel}, not compared: {string.Join(", ", onlyFrom)}.");
        if (onlyTo.Count > 0) notes.Add($"Attributes only in {toLabel}, not compared: {string.Join(", ", onlyTo)}.");

        var before = Index(from.Objects, fromLabel, notes);
        var after = Index(to.Objects, toLabel, notes);
        var result = new List<ObjectChange>(to.Objects.Count + 8);

        foreach (var o in to.Objects)
        {
            if (!before.TryGetValue(o.AbsoluteNumber, out var old))
            {
                result.Add(Change(o, ObjectChangeKind.Added, [], null, o));
                continue;
            }

            var changes = new List<FieldChange>();
            AddIfDifferent(changes, HeadingField, old.Heading, o.Heading);
            AddIfDifferent(changes, TextField, old.Text, o.Text);
            if (old.ParentAbsoluteNumber != o.ParentAbsoluteNumber || old.Level != o.Level)
            {
                changes.Add(new FieldChange(PositionField, Position(old, before), Position(o, after)));
            }

            foreach (var name in common)
            {
                AddIfDifferent(changes, name, Value(old, name), Value(o, name));
            }

            result.Add(Change(o, changes.Count > 0 ? ObjectChangeKind.Modified : ObjectChangeKind.Unchanged, changes, old, o));
        }

        // Deleted objects go after the object that preceded them in the older version.
        var deleted = from.Objects.Where(o => !after.ContainsKey(o.AbsoluteNumber)).ToList();
        foreach (var o in deleted)
        {
            var index = from.Objects.ToList().IndexOf(o);
            var predecessor = from.Objects.Take(index).Reverse().FirstOrDefault(p => after.ContainsKey(p.AbsoluteNumber) || deleted.Contains(p));
            var at = predecessor is null ? 0 : result.FindIndex(r => r.AbsoluteNumber == predecessor.AbsoluteNumber) + 1;
            result.Insert(at, Change(o, ObjectChangeKind.Deleted, [], o, null));
        }

        return new ModuleComparison(to.FullName.Length > 0 ? to.FullName : from.FullName, fromLabel, toLabel, result, notes);
    }

    /// <summary>A label for a version: "Baseline 1.2" or "Current version".</summary>
    public static string Label(DoorsBaseline? baseline) => baseline is null ? "Current version" : $"Baseline {baseline.Version}";

    private static Dictionary<int, DoorsObject> Index(IReadOnlyList<DoorsObject> objects, string label, List<string> notes)
    {
        var index = new Dictionary<int, DoorsObject>(objects.Count);
        foreach (var o in objects)
        {
            if (!index.TryAdd(o.AbsoluteNumber, o))
            {
                notes.Add($"Absolute number {o.AbsoluteNumber} appears more than once in {label}; only the first object was compared.");
            }
        }

        return index;
    }

    private static ObjectChange Change(DoorsObject o, ObjectChangeKind kind, IReadOnlyList<FieldChange> changes, DoorsObject? before, DoorsObject? after) =>
        new(o.AbsoluteNumber, o.Identifier, kind, Summary(o), changes,
            after?.LastModifiedBy ?? string.Empty, after?.LastModifiedOn ?? string.Empty, before, after);

    private static void AddIfDifferent(List<FieldChange> changes, string field, string before, string after)
    {
        if (!string.Equals(Normalize(before), Normalize(after), StringComparison.Ordinal))
        {
            changes.Add(new FieldChange(field, before, after));
        }
    }

    private static string Normalize(string value) => value.ReplaceLineEndings("\n");

    private static string Value(DoorsObject o, string attribute) =>
        o.Attributes.TryGetValue(attribute, out var value) ? value : string.Empty;

    private static string Position(DoorsObject o, Dictionary<int, DoorsObject> objects)
    {
        var level = string.Create(CultureInfo.InvariantCulture, $"level {o.Level}");
        if (o.ParentAbsoluteNumber is not { } parent || parent == 0) return $"top {level}";
        return objects.TryGetValue(parent, out var p)
            ? $"{level}, under {(p.Identifier.Length > 0 ? p.Identifier : "#" + parent.ToString(CultureInfo.InvariantCulture))} {Summary(p)}".TrimEnd()
            : string.Create(CultureInfo.InvariantCulture, $"{level}, under #{parent}");
    }

    internal static string Summary(DoorsObject o)
    {
        var text = (o.Heading.Length > 0 ? o.Heading : o.Text).ReplaceLineEndings(" ").Trim();
        return text.Length <= 80 ? text : text[..77] + "…";
    }
}
