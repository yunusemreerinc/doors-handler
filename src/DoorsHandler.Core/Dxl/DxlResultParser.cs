using System.Text;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core.Dxl;

/// <summary>Parses the line protocol produced by the scripts in <see cref="DxlScripts"/>.</summary>
public static class DxlResultParser
{
    public static DoorsSessionInfo ParseSessionInfo(string? raw)
    {
        var lines = ReadLines(raw);
        foreach (var fields in lines)
        {
            if (fields[0] == "S")
            {
                return new DoorsSessionInfo(Field(fields, 1), Field(fields, 2), Field(fields, 3));
            }
        }

        throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return session information.");
    }

    /// <summary>Parses the result of <see cref="DxlScripts.Ping"/>: the session and the echoed text.</summary>
    public static (DoorsSessionInfo Session, string Echo) ParsePing(string? raw)
    {
        DoorsSessionInfo? session = null;
        string? echo = null;
        foreach (var fields in ReadLines(raw))
        {
            if (fields[0] == "S") session = new DoorsSessionInfo(Field(fields, 1), Field(fields, 2), Field(fields, 3));
            else if (fields[0] == "E") echo = Field(fields, 1);
        }

        if (session is null || echo is null)
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return the expected test answer.");
        }

        return (session, echo);
    }

    public static DoorsListing ParseListing(string? raw)
    {
        var items = new List<DoorsItem>();
        var warnings = new List<string>();

        foreach (var fields in ReadLines(raw))
        {
            switch (fields[0])
            {
                case "I":
                    items.Add(new DoorsItem(
                        DoorsItem.ParseType(Field(fields, 1)),
                        Field(fields, 2),
                        Field(fields, 3),
                        Field(fields, 4),
                        Field(fields, 5)));
                    break;
                case "W":
                    warnings.Add(DescribeWarning(Field(fields, 1), Field(fields, 2)));
                    break;
            }
        }

        return new DoorsListing(items, warnings);
    }

    public static DoorsModuleContent ParseModuleContent(string? raw)
    {
        string name = string.Empty, fullName = string.Empty, description = string.Empty;
        var hasHeader = false;
        var definitions = new List<DoorsAttributeDefinition>();
        var objects = new List<DoorsObject>();
        var warnings = new List<string>();

        foreach (var fields in ReadLines(raw))
        {
            switch (fields[0])
            {
                case "M":
                    hasHeader = true;
                    name = Field(fields, 1);
                    fullName = Field(fields, 2);
                    description = Field(fields, 3);
                    break;
                case "A":
                    definitions.Add(new DoorsAttributeDefinition(Field(fields, 1), Field(fields, 2)));
                    break;
                case "O":
                    objects.Add(ParseObject(fields, definitions));
                    break;
                case "W":
                    warnings.Add(DescribeWarning(Field(fields, 1), Field(fields, 2)));
                    break;
            }
        }

        if (!hasHeader)
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return module information.");
        }

        return new DoorsModuleContent(name, fullName, description, definitions, objects, warnings);
    }

    /// <summary>
    /// Parses the result of <see cref="FigureScripts.Probe"/>: which figure variants compile in this DOORS.
    /// </summary>
    public static FigureApiSupport ParseFigureProbe(string? raw)
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fields in ReadLines(raw))
        {
            if (fields[0] == "P") results[Field(fields, 1)] = Field(fields, 2);
        }

        bool Supported(string key) => results.TryGetValue(key, out var messages) && CompiledCleanly(messages);

        var ole = Supported(FigureScripts.ProbeOlePng) ? OleFigureApi.ExportPicturePng
            : Supported(FigureScripts.ProbeOleBitmap) ? OleFigureApi.OleSaveBitmap
            : OleFigureApi.None;
        var details = string.Join(Environment.NewLine, results
            .Where(r => !CompiledCleanly(r.Value))
            .Select(r => $"{r.Key}: {r.Value.Trim()}"));
        return new FigureApiSupport(ole, Supported(FigureScripts.ProbePicture), details);
    }

    /// <summary>
    /// Parses the result of <see cref="LinkScripts.Probe"/>: the first compiling variant of each
    /// link function.
    /// </summary>
    public static LinkApiSupport ParseLinkProbe(string? raw)
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fields in ReadLines(raw))
        {
            if (fields[0] == "P") results[Field(fields, 1)] = Field(fields, 2);
        }

        bool Supported(string key) => results.TryGetValue(key, out var messages) && CompiledCleanly(messages);
        string? First((string Key, string Code)[] variants) => variants.FirstOrDefault(v => Supported(v.Key)).Code;

        var target = First(LinkScripts.TargetVariants);
        var source = First(LinkScripts.SourceVariants);
        var linkModule = First(LinkScripts.LinkModuleVariants);
        var details = string.Join(Environment.NewLine, results
            .Where(r => !CompiledCleanly(r.Value))
            .Select(r => $"{r.Key}: {r.Value.Trim()}"));
        return new LinkApiSupport(target, source,
            linkModule ?? LinkScripts.NoLinkModule,
            Supported(LinkScripts.SourceModulesKey), details);
    }

    /// <summary>Parses the result of <see cref="LinkScripts.ReadLinks"/>.</summary>
    public static DoorsModuleLinks ParseLinks(string? raw)
    {
        string? fullName = null;
        var links = new List<DoorsLink>();
        var warnings = new List<string>();
        foreach (var fields in ReadLines(raw))
        {
            switch (fields[0])
            {
                case "M":
                    fullName = Field(fields, 1);
                    break;
                case "L":
                    var otherAbs = Field(fields, 5).Trim();
                    links.Add(new DoorsLink(
                        Field(fields, 1) == "in" ? DoorsLinkDirection.Incoming : DoorsLinkDirection.Outgoing,
                        Int(Field(fields, 2)),
                        Field(fields, 3),
                        Field(fields, 4),
                        otherAbs.Length == 0 ? null : Int(otherAbs),
                        Field(fields, 6),
                        Field(fields, 7)));
                    break;
                case "W":
                    warnings.Add(DescribeWarning(Field(fields, 1), Field(fields, 2)));
                    break;
            }
        }

        if (fullName is null)
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return module information.");
        }

        return new DoorsModuleLinks(fullName, links, warnings);
    }

    /// <summary>Parses the result of <see cref="DxlScripts.ListBaselines"/>; baselines are returned oldest first.</summary>
    public static DoorsBaselineList ParseBaselines(string? raw)
    {
        string? fullName = null;
        var baselines = new List<DoorsBaseline>();
        var warnings = new List<string>();
        foreach (var fields in ReadLines(raw))
        {
            switch (fields[0])
            {
                case "M":
                    fullName = Field(fields, 1);
                    break;
                case "B":
                    var epoch = Field(fields, 7).Trim();
                    DateTimeOffset? created = long.TryParse(epoch, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                        : null;
                    baselines.Add(new DoorsBaseline(Int(Field(fields, 1)), Int(Field(fields, 2)), Field(fields, 3),
                        Field(fields, 4), Field(fields, 5), created, Field(fields, 6)));
                    break;
                case "W":
                    warnings.Add(DescribeWarning(Field(fields, 1), Field(fields, 2)));
                    break;
            }
        }

        if (fullName is null)
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return module information.");
        }

        var ordered = baselines.OrderBy(b => b.Major).ThenBy(b => b.Minor).ThenBy(b => b.Suffix, StringComparer.Ordinal).ToList();
        return new DoorsBaselineList(fullName, ordered, warnings);
    }

    /// <summary>Parses the result of <see cref="WriteScripts.Probe"/>.</summary>
    public static WriteApiSupport ParseWriteProbe(string? raw)
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fields in ReadLines(raw))
        {
            if (fields[0] == "P") results[Field(fields, 1)] = Field(fields, 2);
        }

        bool Supported(string key) => results.TryGetValue(key, out var messages) && CompiledCleanly(messages);

        var details = string.Join(Environment.NewLine, results
            .Where(r => !CompiledCleanly(r.Value))
            .Select(r => $"{r.Key}: {r.Value.Trim()}"));
        return new WriteApiSupport(
            WriteScripts.EditVariants.FirstOrDefault(v => Supported(v.Key)).Code,
            Supported(WriteScripts.CheckKey), Supported(WriteScripts.CreateKey), details);
    }

    /// <summary>Parses the result of <see cref="WriteScripts.CreateTestModule"/>: the module's full path.</summary>
    public static string ParseCreatedModule(string? raw) =>
        ReadLines(raw).Where(f => f[0] == "M").Select(f => Field(f, 1)).FirstOrDefault()
        ?? throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not return the new module.");

    /// <summary>Parses the result of <see cref="WriteScripts.CheckChanges"/> for <paramref name="count"/> changes.</summary>
    public static ModuleChangeCheck ParseChangeChecks(string? raw, string fullName, int count)
    {
        var lines = ReadLines(raw);
        return new ModuleChangeCheck(
            fullName,
            lines.Any(f => f[0] == "K" && Field(f, 1) == "OPEN"),
            lines.Any(f => f[0] == "K" && Field(f, 1) == "LOCKED"),
            ReadChecks(lines, count));
    }

    /// <summary>Parses the result of <see cref="WriteScripts.ApplyChanges"/> for <paramref name="count"/> changes.</summary>
    public static ModuleWriteResult ParseWriteResult(string? raw, int count)
    {
        var lines = ReadLines(raw);
        var end = lines.LastOrDefault(f => f[0] == "T");
        WriteOutcome? outcome = end is null ? null : Field(end, 1) switch
        {
            "SAVED" => WriteOutcome.Saved,
            "REFUSED" => WriteOutcome.Refused,
            "NOT_SAVED" => WriteOutcome.NotSaved,
            _ => null,
        };
        var stored = lines.Where(f => f[0] == "R").Select(f => Field(f, 2)).ToList();
        if (outcome is null || (outcome == WriteOutcome.Saved && stored.Count != count))
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS did not report how writing ended.");
        }

        return new ModuleWriteResult(outcome.Value, ReadChecks(lines, count),
            outcome == WriteOutcome.Saved ? stored : [], Field(end!, 2).Trim());
    }

    /// <summary>The <c>C</c> lines by index; a change DOORS said nothing about counts as not checked.</summary>
    private static List<ChangeCheck> ReadChecks(List<string[]> lines, int count)
    {
        var checks = Enumerable.Repeat(new ChangeCheck(ChangeCheckCode.Unknown, AttributeKind.Other), count).ToList();
        foreach (var fields in lines.Where(f => f[0] == "C"))
        {
            if (!int.TryParse(Field(fields, 1).Trim(), out var index) || index < 0 || index >= count) continue;
            checks[index] = new ChangeCheck(
                Field(fields, 2) switch
                {
                    "READY" => ChangeCheckCode.Ready,
                    "OBJECT_MISSING" => ChangeCheckCode.ObjectMissing,
                    "CHANGED" => ChangeCheckCode.ValueChanged,
                    "ATTR_MISSING" => ChangeCheckCode.AttributeMissing,
                    "ATTR_READONLY" => ChangeCheckCode.AttributeReadOnly,
                    "NOT_WRITABLE" => ChangeCheckCode.NotWritable,
                    "INVALID" => ChangeCheckCode.InvalidValue,
                    "OLE" => ChangeCheckCode.ContainsOle,
                    "FORMATTED" => ChangeCheckCode.Formatted,
                    _ => ChangeCheckCode.Unknown,
                },
                Field(fields, 3) switch
                {
                    "text" => AttributeKind.Text,
                    "enum" => AttributeKind.Enumeration,
                    _ => AttributeKind.Other,
                });
        }

        return checks;
    }

    /// <summary><c>checkDXL</c> returns nothing, or only warnings (<c>-W-</c>), for code that compiles.</summary>
    private static bool CompiledCleanly(string messages) =>
        string.IsNullOrWhiteSpace(messages) || (messages.Contains("-W-") && !messages.Contains("-E-"));

    /// <summary>Parses the result of <see cref="FigureScripts.ExportFigures"/>.</summary>
    public static DoorsFigureExport ParseFigures(string? raw)
    {
        var figures = new List<DoorsFigure>();
        var warnings = new List<string>();
        foreach (var fields in ReadLines(raw))
        {
            switch (fields[0])
            {
                case "F":
                    figures.Add(new DoorsFigure(Int(Field(fields, 1)), Int(Field(fields, 2)), Field(fields, 3), Field(fields, 4)));
                    break;
                case "W":
                    warnings.Add(DescribeWarning(Field(fields, 1), Field(fields, 2)));
                    break;
            }
        }

        return new DoorsFigureExport(figures, warnings);
    }

    private const int FirstAttributeField = 11;

    private static DoorsObject ParseObject(string[] fields, List<DoorsAttributeDefinition> definitions)
    {
        var attributes = new Dictionary<string, string>(definitions.Count, StringComparer.Ordinal);
        for (var i = 0; i < definitions.Count; i++)
        {
            attributes[definitions[i].Name] = Field(fields, FirstAttributeField + i);
        }

        var parent = Int(Field(fields, 4));
        return new DoorsObject(
            AbsoluteNumber: Int(Field(fields, 1)),
            Identifier: Field(fields, 2),
            Level: Int(Field(fields, 3)),
            ParentAbsoluteNumber: parent > 0 ? parent : null,
            Heading: Field(fields, 5),
            Text: Field(fields, 6),
            CreatedBy: Field(fields, 7),
            CreatedOn: Field(fields, 8),
            LastModifiedBy: Field(fields, 9),
            LastModifiedOn: Field(fields, 10),
            Attributes: attributes);
    }

    private static int Int(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>
    /// Splits the raw result into lines of unescaped fields, throwing for <c>ERR</c> lines
    /// and when the <c>OK</c> marker is missing (e.g. the script aborted halfway).
    /// </summary>
    private static List<string[]> ReadLines(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "DOORS returned an empty response. The DXL script may not have run.");
        }

        var result = new List<string[]>();
        var ok = false;
        foreach (var line in raw.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0) continue;

            var fields = trimmed.Split('\t').Select(Unescape).ToArray();
            switch (fields[0])
            {
                case "OK":
                    ok = true;
                    break;
                case "ERR":
                    var code = Field(fields, 1);
                    throw new DoorsException(
                        code switch
                        {
                            "ROOT_NOT_FOUND" => DoorsErrorKind.RootNotFound,
                            "MODULE_NOT_ACCESSIBLE" => DoorsErrorKind.ModuleNotAccessible,
                            "BASELINE_NOT_FOUND" => DoorsErrorKind.ModuleNotAccessible,
                            "MODULE_OPEN" or "MODULE_LOCKED" => DoorsErrorKind.ModuleNotAccessible,
                            _ => DoorsErrorKind.ScriptFailed,
                        },
                        DescribeError(code, Field(fields, 2), Field(fields, 3)));
                default:
                    result.Add(fields);
                    break;
            }
        }

        if (!ok)
        {
            throw new DoorsException(DoorsErrorKind.ScriptFailed, "The DOORS response is incomplete; the DXL script stopped before finishing.");
        }

        return result;
    }

    private static string Field(string[] fields, int index) => index < fields.Length ? fields[index] : string.Empty;

    private static string DescribeError(string code, string detail, string doorsMessage) => code switch
    {
        "ROOT_NOT_FOUND" => $"Folder or project '{detail}' was not found in DOORS, or you do not have access to it.",
        "MODULE_NOT_ACCESSIBLE" => string.IsNullOrWhiteSpace(doorsMessage)
            ? $"Module '{detail}' could not be opened (not found, or no read access)."
            : $"Module '{detail}' could not be opened: {doorsMessage.Trim()}",
        "BASELINE_NOT_FOUND" => $"The selected baseline of module '{detail}' was not found, or you do not have access to it.",
        "MODULE_OPEN" => $"Module '{detail}' is open in DOORS. Close it there, so no unsaved work is affected, and try again.",
        "MODULE_LOCKED" => $"Module '{detail}' could not be opened for editing (someone else may be editing it, or you may not have the right to change it)."
            + (string.IsNullOrWhiteSpace(doorsMessage) ? "" : $" DOORS reported: {doorsMessage.Trim()}"),
        "CANNOT_CREATE" => $"You don't have the right to create modules in '{detail}'.",
        "NAME_TAKEN" => $"There already is an item called '{detail}'.",
        "CREATE_FAILED" => $"The test module '{detail}' could not be created completely. DOORS reported: {doorsMessage.Trim()}",
        _ => string.IsNullOrEmpty(detail) ? $"DOORS error: {code}" : $"DOORS error ({code}): {detail}",
    };

    private static string DescribeWarning(string code, string detail) => code switch
    {
        "FOLDER_INACCESSIBLE" => $"Could not read the contents of '{detail}' (you may not have access).",
        "DXL" => $"DOORS warning: {detail.Trim()}",
        "FIGURE_FAILED" => $"A figure in object {detail.Trim()} could not be saved.",
        "LINKED_MODULE_LIMIT" => $"Linked module '{detail}' was not opened (at most {LinkScripts.DefaultMaxLinkedModules} linked modules are opened per module), so its objects are shown without identifier or text.",
        _ => string.IsNullOrEmpty(detail) ? code : $"{code}: {detail}",
    };

    /// <summary>Reverses the escaping done by <c>dhEsc</c> in the DXL prelude.</summary>
    internal static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0) return value;

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\' || i == value.Length - 1)
            {
                sb.Append(c);
                continue;
            }

            var next = value[++i];
            sb.Append(next switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                '\\' => '\\',
                _ => next,
            });
        }

        return sb.ToString();
    }
}
