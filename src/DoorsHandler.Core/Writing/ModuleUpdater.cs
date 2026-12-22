using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Writing;

public enum UpdateStatus
{
    /// <summary>Can be written.</summary>
    Ready,

    /// <summary>Can be written, but the text loses its formatting, so the user has to choose it.</summary>
    NeedsConfirmation,

    /// <summary>DOORS already has the new value.</summary>
    Unchanged,

    /// <summary>The value was changed both in the workbook and in DOORS since the export.</summary>
    Conflict,

    /// <summary>Can't be written; <see cref="UpdateItem.Explanation"/> says why.</summary>
    Blocked,
}

/// <summary>One edited value, compared with DOORS.</summary>
/// <param name="CurrentValue">The value in DOORS now.</param>
public sealed record UpdateItem(
    string Module, int AbsoluteNumber, string Identifier, string Attribute,
    string CurrentValue, string NewValue, UpdateStatus Status, string Explanation)
{
    public bool CanWrite => Status is UpdateStatus.Ready or UpdateStatus.NeedsConfirmation;
}

/// <summary>What writing a workbook back would do. Nothing has been changed yet.</summary>
/// <param name="Notes">Edits that are ignored, and modules that can't be read.</param>
public sealed record UpdatePlan(IReadOnlyList<UpdateItem> Items, IReadOnlyList<string> Notes);

public enum UpdateOutcome
{
    /// <summary>Saved, and read back from DOORS.</summary>
    Written,

    /// <summary>Not written.</summary>
    NotWritten,

    /// <summary>Whether it was saved isn't known, or it reads back differently. Has to be checked in DOORS.</summary>
    Unconfirmed,
}

public sealed record UpdateResult(UpdateItem Item, UpdateOutcome Outcome, string Message);

/// <summary>Compares an edited workbook with DOORS and writes the chosen changes.</summary>
public static class ModuleUpdater
{
    /// <summary>
    /// Identifies what a passed write test counts for: this database, DOORS version and revision of the
    /// write scripts.
    /// </summary>
    public static string TargetKey(DoorsSessionInfo session) =>
        $"{session.DatabaseName}|{session.Version}|{WriteScripts.Revision}";

    /// <summary>Reads the edited modules from DOORS and decides for every edit whether it can be written.</summary>
    public static async Task<UpdatePlan> PlanAsync(
        IDoorsClient client, IDoorsWriter writer, UpdateWorkbook workbook, DoorsSessionInfo session,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (workbook.DatabaseName.Length > 0 && workbook.DatabaseName != session.DatabaseName)
        {
            throw new UpdateWorkbookException(
                $"This workbook was exported from the database '{workbook.DatabaseName}', but you are connected to '{session.DatabaseName}'.");
        }

        var items = new List<UpdateItem>();
        var notes = new List<string>(workbook.Notes);
        foreach (var module in workbook.Modules.Where(m => m.Edits.Count > 0))
        {
            progress?.Report($"Comparing {module.FullName} with DOORS…");
            DoorsModuleContent content;
            try
            {
                content = await client.ReadModuleAsync(module.FullName, cancellationToken).ConfigureAwait(false);
            }
            catch (DoorsException ex) when (ex.Kind == DoorsErrorKind.ModuleNotAccessible)
            {
                notes.Add($"{ex.Message} Its {module.Edits.Count} edit(s) are left out.");
                continue;
            }

            items.AddRange(await PlanModuleAsync(writer, module, content, cancellationToken).ConfigureAwait(false));
        }

        return new UpdatePlan(items, notes);
    }

    private static async Task<IReadOnlyList<UpdateItem>> PlanModuleAsync(
        IDoorsWriter writer, ModuleEdits module, DoorsModuleContent content, CancellationToken cancellationToken)
    {
        var objects = content.Objects.ToDictionary(o => o.AbsoluteNumber);
        var items = module.Edits.Select(edit =>
        {
            var o = objects.GetValueOrDefault(edit.AbsoluteNumber);
            var current = o is null ? null : Value(o, edit.Attribute);
            var (status, explanation) = Compare(edit, o, current);
            return new UpdateItem(module.FullName, edit.AbsoluteNumber, o?.Identifier ?? string.Empty, edit.Attribute,
                current ?? string.Empty, edit.NewValue, status, explanation);
        }).ToList();

        var candidates = Enumerable.Range(0, items.Count).Where(i => items[i].Status == UpdateStatus.Ready).ToList();
        foreach (var batch in Batches(candidates, i => items[i]))
        {
            var check = await writer.CheckChangesAsync(module.FullName,
                batch.Select(i => Change(items[i])).ToList(), cancellationToken).ConfigureAwait(false);
            for (var n = 0; n < batch.Count; n++)
            {
                var result = check.Checks[n];
                var (status, explanation) = result.Code switch
                {
                    _ when check.IsOpen => (UpdateStatus.Blocked, "The module is open in DOORS. Close it there and compare again."),
                    _ when check.IsLocked => (UpdateStatus.Blocked, "The module is being edited by someone else. Compare again later."),
                    ChangeCheckCode.Ready => (UpdateStatus.Ready, result.Explanation),
                    ChangeCheckCode.Formatted => (UpdateStatus.NeedsConfirmation, result.Explanation + " Tick it to write it anyway."),
                    ChangeCheckCode.ValueChanged => (UpdateStatus.Conflict, result.Explanation),
                    _ => (UpdateStatus.Blocked, result.Explanation),
                };
                items[batch[n]] = items[batch[n]] with { Status = status, Explanation = explanation };
            }
        }

        return items;
    }

    private static (UpdateStatus, string) Compare(CellEdit edit, DoorsObject? o, string? current)
    {
        if (edit.Problem is not null) return (UpdateStatus.Blocked, edit.Problem);
        if (o is null) return (UpdateStatus.Blocked, "The object no longer exists in DOORS, or you can't read it.");
        if (current is null) return (UpdateStatus.Blocked, "The module no longer has this attribute.");
        if (UpdateOriginals.Normalize(current) == edit.NewValue) return (UpdateStatus.Unchanged, "DOORS already has this value.");
        if (UpdateOriginals.Hash(current) != edit.OriginalHash)
        {
            return (UpdateStatus.Conflict, "This value was also changed in DOORS since the export. Export again, or make the change in DOORS.");
        }

        if (SpreadsheetWriter.CellText(current).Length > SpreadsheetWriter.MaxCellCharacters)
        {
            return (UpdateStatus.Blocked, "The value in DOORS is longer than an Excel cell can hold, so the workbook doesn't have all of it.");
        }

        return edit.NewValue.Any(char.IsSurrogate)
            ? (UpdateStatus.Blocked, "The new value contains characters DOORS can't store reliably (such as emoji).")
            : (UpdateStatus.Ready, string.Empty);
    }

    /// <summary>
    /// Writes the chosen items, module by module, and reads each module back. Each step of up to
    /// <see cref="WriteScripts.MaxChanges"/> changes is saved completely or not at all. Stops at the
    /// first step whose outcome isn't known.
    /// </summary>
    /// <param name="verifiedTargets">The <see cref="TargetKey"/>s for which the write test has passed.</param>
    public static async Task<IReadOnlyList<UpdateResult>> ApplyAsync(
        IDoorsClient client, IDoorsWriter writer, DoorsSessionInfo session, IReadOnlyCollection<string> verifiedTargets,
        IReadOnlyList<UpdateItem> items, IProgress<string>? progress = null)
    {
        if (!verifiedTargets.Contains(TargetKey(session)))
        {
            throw new InvalidOperationException("Writing is locked until the write test has passed on this DOORS.");
        }

        if (items.Any(i => !i.CanWrite)) throw new ArgumentException("Only items that can be written may be passed.", nameof(items));

        var results = new List<UpdateResult>();
        var stop = false;
        foreach (var module in items.GroupBy(i => i.Module))
        {
            if (stop)
            {
                results.AddRange(module.Select(i => new UpdateResult(i, UpdateOutcome.NotWritten, "Not tried, because of the problem before it.")));
                continue;
            }

            progress?.Report($"Writing {module.Count()} change(s) to {module.Key}… Please don't close DOORS.");
            var saved = new List<(UpdateItem Item, string Stored, AttributeKind Kind)>();
            var skip = false;
            foreach (var batch in Batches(module.ToList(), i => i))
            {
                if (stop || skip)
                {
                    results.AddRange(batch.Select(i => new UpdateResult(i, UpdateOutcome.NotWritten, "Not tried, because of the problem before it.")));
                    continue;
                }

                try
                {
                    var result = await writer.ApplyChangesAsync(module.Key, batch.Select(Change).ToList()).ConfigureAwait(false);
                    if (result.Outcome == WriteOutcome.Saved)
                    {
                        saved.AddRange(batch.Select((item, n) => (item, result.StoredValues[n], result.Checks[n].Kind)));
                    }
                    else
                    {
                        skip = true;
                        results.AddRange(batch.Select((item, n) => new UpdateResult(item, UpdateOutcome.NotWritten, NotWritten(result, n))));
                    }
                }
                catch (DoorsException ex) when (ex.Kind is DoorsErrorKind.ModuleNotAccessible or DoorsErrorKind.Busy or DoorsErrorKind.WritingNotSupported)
                {
                    skip = true;
                    results.AddRange(batch.Select(i => new UpdateResult(i, UpdateOutcome.NotWritten, ex.Message)));
                }
                catch (DoorsException ex)
                {
                    stop = true;
                    results.AddRange(batch.Select(i => new UpdateResult(i, UpdateOutcome.Unconfirmed, ex.Message)));
                }
            }

            if (saved.Count > 0)
            {
                progress?.Report($"Reading {module.Key} back from DOORS…");
                results.AddRange(await VerifyAsync(client, module.Key, saved).ConfigureAwait(false));
            }
        }

        return results;
    }

    private static string NotWritten(ModuleWriteResult result, int index)
    {
        if (result.Outcome == WriteOutcome.NotSaved) return $"Nothing was saved in this step. DOORS reported a problem with {result.Message}";
        var check = result.Checks[index];
        return check.Code == ChangeCheckCode.Ready
            ? "Not written, because another change in this step couldn't be made."
            : check.Explanation;
    }

    /// <summary>Reads the module again, independently of the script that wrote it, and compares every value.</summary>
    private static async Task<IReadOnlyList<UpdateResult>> VerifyAsync(
        IDoorsClient client, string module, List<(UpdateItem Item, string Stored, AttributeKind Kind)> saved)
    {
        Dictionary<int, DoorsObject> objects;
        try
        {
            var content = await client.ReadModuleAsync(module, CancellationToken.None).ConfigureAwait(false);
            objects = content.Objects.ToDictionary(o => o.AbsoluteNumber);
        }
        catch (DoorsException ex)
        {
            return saved.Select(s => new UpdateResult(s.Item, UpdateOutcome.Unconfirmed,
                $"DOORS reported it as saved, but it could not be read back: {ex.Message}")).ToList();
        }

        return saved.Select(s =>
        {
            var now = objects.TryGetValue(s.Item.AbsoluteNumber, out var o) ? Value(o, s.Item.Attribute) : null;
            if (now is not null && UpdateOriginals.Normalize(now) == s.Item.NewValue) return new UpdateResult(s.Item, UpdateOutcome.Written, "Written and read back.");

            // Dates, numbers and lists of values may be stored in DOORS' own notation.
            return now is not null && now == s.Stored && s.Kind != AttributeKind.Text
                ? new UpdateResult(s.Item, UpdateOutcome.Written, $"Written and read back; DOORS shows it as '{now.Replace("\n", ", ", StringComparison.Ordinal)}'.")
                : new UpdateResult(s.Item, UpdateOutcome.Unconfirmed, "DOORS reported it as saved, but it reads back differently. Check it in DOORS.");
        }).ToList();
    }

    private static ValueChange Change(UpdateItem item) =>
        new(item.AbsoluteNumber, item.Attribute, item.CurrentValue, item.NewValue, item.Status == UpdateStatus.NeedsConfirmation);

    /// <summary>An object's value by attribute name; null if the module has no such attribute.</summary>
    internal static string? Value(DoorsObject o, string attribute) => attribute switch
    {
        "Object Heading" => o.Heading,
        "Object Text" => o.Text,
        _ => o.Attributes.GetValueOrDefault(attribute),
    };

    /// <summary>Splits changes into steps that fit into one script.</summary>
    private static IEnumerable<List<T>> Batches<T>(IReadOnlyList<T> source, Func<T, UpdateItem> item)
    {
        var batch = new List<T>();
        var characters = 0;
        foreach (var entry in source)
        {
            var size = item(entry).CurrentValue.Length + item(entry).NewValue.Length;
            if (batch.Count > 0 && (batch.Count == WriteScripts.MaxChanges || characters + size > WriteScripts.MaxCharacters))
            {
                yield return batch;
                batch = [];
                characters = 0;
            }

            batch.Add(entry);
            characters += size;
        }

        if (batch.Count > 0) yield return batch;
    }
}
