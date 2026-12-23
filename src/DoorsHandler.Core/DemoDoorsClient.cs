using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core;

/// <summary>
/// Offline client with a small sample database, for trying the UI on machines without DOORS.
/// </summary>
public sealed class DemoDoorsClient : IDoorsClient, IDoorsDiagnostics, IDoorsWriter
{
    // What was written in this session; the sample database itself never changes.
    private readonly List<DoorsItem> _created = [];
    private readonly Dictionary<string, DoorsModuleContent> _written = new(StringComparer.Ordinal);

    private static readonly DoorsItem[] Database =
    [
        Item(DoorsItemType.Project, "/Vehicle Project", "Sample project"),
        Item(DoorsItemType.Folder, "/Vehicle Project/01 Requirements", ""),
        Item(DoorsItemType.Formal, "/Vehicle Project/01 Requirements/System Requirements", "SyRS"),
        Item(DoorsItemType.Formal, "/Vehicle Project/01 Requirements/Software Requirements", "SRS"),
        Item(DoorsItemType.Formal, "/Vehicle Project/01 Requirements/Hardware Requirements", "HRS"),
        Item(DoorsItemType.Folder, "/Vehicle Project/02 Design", ""),
        Item(DoorsItemType.Formal, "/Vehicle Project/02 Design/Software Architecture", "SAD"),
        Item(DoorsItemType.Descriptive, "/Vehicle Project/02 Design/Raw Notes", "Imported document"),
        Item(DoorsItemType.Folder, "/Vehicle Project/03 Test", ""),
        Item(DoorsItemType.Formal, "/Vehicle Project/03 Test/System Test Cases", "STP"),
        Item(DoorsItemType.Link, "/Vehicle Project/03 Test/Verification Links", "Test → Requirement"),
        Item(DoorsItemType.Link, "/Vehicle Project/Derivation Links", "Satisfies"),
        Item(DoorsItemType.Project, "/Satellite Project", ""),
        Item(DoorsItemType.Formal, "/Satellite Project/Mission Requirements", "MRD"),
        Item(DoorsItemType.Formal, "/Satellite Project/Interface Control Document", "ICD"),
        Item(DoorsItemType.Folder, "/Templates", "Company templates"),
        Item(DoorsItemType.Formal, "/Templates/Requirement Template", ""),
    ];

    public bool IsConnected { get; private set; }

    public int ExecutionCycleLimit => 0;

    public async Task<DoorsPing> PingAsync(string text, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        return new DoorsPing(new DoorsSessionInfo("demo", "Demo Database", "9.7 (demo)"), text, TimeSpan.FromMilliseconds(50));
    }

    public async Task<DxlSupport> CheckDxlSupportAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        return new DxlSupport(
            new FigureApiSupport(OleFigureApi.ExportPicturePng, Pictures: true, Details: string.Empty),
            new LinkApiSupport(LinkScripts.TargetVariants[0].Code, LinkScripts.SourceVariants[0].Code,
                LinkScripts.LinkModuleVariants[0].Code, SourceModules: true, Details: string.Empty));
    }

    public async Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        IsConnected = true;
        return new DoorsSessionInfo("demo", "Demo Database", "9.7 (demo)");
    }

    public async Task<DoorsListing> ListItemsAsync(string rootPath, bool recursive, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);

        var root = DxlScripts.NormalizePath(rootPath);
        if (root != "/" && !Database.Any(i => i.FullName == root && !i.IsModule))
        {
            throw new DoorsException(DoorsErrorKind.RootNotFound, $"Folder or project '{root}' was not found in DOORS, or you do not have access to it.");
        }

        var prefix = root == "/" ? "/" : root + "/";
        var items = Database.Concat(_created)
            .Where(i => i.FullName.StartsWith(prefix, StringComparison.Ordinal))
            .Where(i => recursive || i.ParentPath == root)
            .ToList();
        return new DoorsListing(items, []);
    }

    public async Task<DoorsModuleContent> ReadModuleAsync(string moduleFullName, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        return Current(moduleFullName);
    }

    /// <summary>The module with the changes written in this session.</summary>
    private DoorsModuleContent Current(string moduleFullName) =>
        _written.TryGetValue(DxlScripts.NormalizePath(moduleFullName), out var content) ? content : Content(FindModule(moduleFullName));

    public async Task<WriteApiSupport> CheckWriteSupportAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        return new WriteApiSupport(WriteScripts.EditVariants[0].Code, Check: true, CreateTestModule: true, Details: string.Empty);
    }

    public async Task<string> CreateTestModuleAsync(string folder, string name, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        var parent = DxlScripts.NormalizePath(folder);
        if (parent != "/" && !Database.Any(i => i.FullName == parent && !i.IsModule))
        {
            throw new DoorsException(DoorsErrorKind.RootNotFound, $"Folder or project '{parent}' was not found in DOORS, or you do not have access to it.");
        }

        var item = Item(DoorsItemType.Formal, parent == "/" ? $"/{name}" : $"{parent}/{name}", WriteTestModule.Description);
        DoorsAttributeDefinition[] definitions =
        [
            new(WriteTestModule.TextAttribute, "Text"), new(WriteTestModule.NumberAttribute, "Integer"), new(WriteTestModule.ChoiceAttribute, "Boolean"),
        ];
        _created.Add(item);
        _written[item.FullName] = new DoorsModuleContent(name, item.FullName, item.Description, definitions,
        [
            DemoObject("DHT", 1, 1, null, WriteTestModule.Heading, "", definitions, "", "", ""),
            DemoObject("DHT", 2, 1, null, "", WriteTestModule.PlainText, definitions, WriteTestModule.PlainText, WriteTestModule.Number, WriteTestModule.Choice),
            DemoObject("DHT", 3, 1, null, "", WriteTestModule.FormattedText, definitions, "", "", ""),
        ], []);
        return item.FullName;
    }

    public async Task<ModuleChangeCheck> CheckChangesAsync(
        string moduleFullName, IReadOnlyList<ValueChange> changes, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        var content = Current(moduleFullName);
        return new ModuleChangeCheck(content.FullName, IsOpen: false, IsLocked: false, changes.Select(c => CheckChange(content, c)).ToList());
    }

    public async Task<ModuleWriteResult> ApplyChangesAsync(string moduleFullName, IReadOnlyList<ValueChange> changes)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(200).ConfigureAwait(false);
        var content = Current(moduleFullName);
        var checks = changes.Select(c => CheckChange(content, c)).ToList();
        if (checks.Any(c => c.Code != ChangeCheckCode.Ready)) return new ModuleWriteResult(WriteOutcome.Refused, checks, [], string.Empty);

        var objects = content.Objects.ToList();
        foreach (var c in changes)
        {
            var i = objects.FindIndex(o => o.AbsoluteNumber == c.AbsoluteNumber);
            objects[i] = c.Attribute switch
            {
                "Object Heading" => objects[i] with { Heading = c.NewValue },
                "Object Text" => objects[i] with { Text = c.NewValue },
                _ => objects[i] with { Attributes = new Dictionary<string, string>(objects[i].Attributes) { [c.Attribute] = c.NewValue } },
            };
        }

        _written[content.FullName] = content with { Objects = objects };
        return new ModuleWriteResult(WriteOutcome.Saved, checks, changes.Select(c => c.NewValue).ToList(), string.Empty);
    }

    /// <summary>
    /// The demo rules: the attributes accept fixed lists of values, object 3 has formatted text, and the
    /// objects with a sample figure hold it in their text.
    /// </summary>
    private static ChangeCheck CheckChange(DoorsModuleContent content, ValueChange change)
    {
        var o = content.Objects.FirstOrDefault(x => x.AbsoluteNumber == change.AbsoluteNumber);
        if (o is null) return new(ChangeCheckCode.ObjectMissing, AttributeKind.Other);
        var type = change.Attribute is "Object Heading" or "Object Text"
            ? "Text"
            : content.AttributeDefinitions.FirstOrDefault(a => a.Name == change.Attribute)?.Type;
        if (type is null)
        {
            var system = Export.ModuleExcelExporter.StandardColumns.Contains(change.Attribute);
            return new(system ? ChangeCheckCode.AttributeReadOnly : ChangeCheckCode.AttributeMissing, AttributeKind.Other);
        }

        string[]? choices = type switch
        {
            "Priority" => ["High", "Medium", "Low"],
            "Status" => ["Draft", "In review", "Approved", "Rejected"],
            "Verification" => ["Test", "Analysis", "Inspection", "Demonstration"],
            "Boolean" => ["False", "True"],
            _ => null,
        };
        var kind = choices is not null ? AttributeKind.Enumeration : type == "Text" ? AttributeKind.Text : AttributeKind.Other;
        var valid = change.NewValue.Length == 0 || (choices?.Contains(change.NewValue) ?? (type != "Integer" || int.TryParse(change.NewValue, out _)));
        var code = (ModuleUpdater.Value(o, change.Attribute) ?? string.Empty) != change.ExpectedValue ? ChangeCheckCode.ValueChanged
            : !valid ? ChangeCheckCode.InvalidValue
            : change.Attribute == "Object Text" && HasDemoFigure(o) ? ChangeCheckCode.ContainsOle
            : change.Attribute == "Object Text" && o.AbsoluteNumber == 3 && !change.AllowFormattingLoss
                && o.Text is WriteTestModule.FormattedText or "The system shall perform function 1.2 within 100 ms." ? ChangeCheckCode.Formatted
            : ChangeCheckCode.Ready;
        return new(code, kind);
    }

    private static bool HasDemoFigure(DoorsObject o) => o.Level == 2 && o.AbsoluteNumber % 5 == 2;

    private static DoorsItem FindModule(string moduleFullName, IEnumerable<DoorsItem>? created = null)
    {
        var path = DxlScripts.NormalizePath(moduleFullName);
        return Database.Concat(created ?? []).FirstOrDefault(i => i.FullName == path && i.Type == DoorsItemType.Formal)
            ?? throw new DoorsException(DoorsErrorKind.ModuleNotAccessible,
                $"Module '{path}' could not be opened (not found, or no read access).");
    }

    private static DoorsModuleContent Content(DoorsItem module)
    {
        DoorsAttributeDefinition[] definitions =
        [
            new("Priority", "Priority"),
            new("Status", "Status"),
            new("Verification Method", "Verification"),
        ];
        var prefix = string.IsNullOrEmpty(module.Description) ? "REQ" : module.Description;
        var objects = new List<DoorsObject>();
        var number = 0;
        for (var section = 1; section <= 3; section++)
        {
            var headingNo = ++number;
            objects.Add(DemoObject(prefix, headingNo, 1, null, $"{section} Chapter {section}", string.Empty, definitions, "", "", ""));
            for (var req = 1; req <= 4; req++)
            {
                var n = ++number;
                objects.Add(DemoObject(prefix, n, 2, headingNo, string.Empty,
                    DemoText(section, req),
                    definitions,
                    req % 3 == 0 ? "Low" : "High",
                    req % 2 == 0 ? "Approved" : "Draft",
                    "Test"));
            }
        }

        return new DoorsModuleContent(module.Name, module.FullName, module.Description, definitions, objects, []);
    }

    /// <summary>Sample baselines: three for the system requirements, one for the software requirements.</summary>
    private static IReadOnlyList<DoorsBaseline> DemoBaselines(string fullName) => fullName switch
    {
        SystemRequirements =>
        [
            new(1, 0, "", "Initial release", "demo", new DateTimeOffset(2026, 3, 2, 9, 30, 0, TimeSpan.Zero)),
            new(1, 1, "", "After customer review", "demo", new DateTimeOffset(2026, 6, 15, 14, 5, 0, TimeSpan.Zero)),
            new(2, 0, "RC1", "Release candidate", "demo", new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero)),
        ],
        Project + "/01 Requirements/Software Requirements" =>
        [
            new(1, 0, "", "First issue", "demo", new DateTimeOffset(2026, 4, 20, 11, 0, 0, TimeSpan.Zero)),
        ],
        _ => [],
    };

    public async Task<DoorsBaselineList> ListBaselinesAsync(string moduleFullName, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        var module = FindModule(moduleFullName, _created);
        return new DoorsBaselineList(module.FullName, DemoBaselines(module.FullName), []);
    }

    /// <summary>
    /// The demo history, going back from the current version: after 2.0 RC1 object 15 was added
    /// and object 16 deleted; after 1.1 the text of object 7 and the priority of object 4 changed;
    /// after 1.0 object 10 was added, the text of object 8 changed and object 12 moved to chapter 3.
    /// </summary>
    public async Task<DoorsModuleContent> ReadBaselineAsync(string moduleFullName, DoorsBaseline baseline, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        var module = FindModule(moduleFullName, _created);
        var baselines = DemoBaselines(module.FullName);
        var stage = baselines.ToList().FindIndex(b => b.IsSameVersion(baseline));
        if (stage < 0)
        {
            throw new DoorsException(DoorsErrorKind.ModuleNotAccessible,
                $"The selected baseline of module '{module.FullName}' was not found, or you do not have access to it.");
        }

        var current = Content(module);
        var objects = current.Objects.Where(o => o.AbsoluteNumber != 15 && !(stage == 0 && o.AbsoluteNumber == 10)).ToList();
        DoorsObject Change(DoorsObject o) => o.AbsoluteNumber switch
        {
            7 when stage <= 1 => o with { Text = o.Text.Replace("100 ms", "200 ms", StringComparison.Ordinal) },
            4 when stage <= 1 => o with { Attributes = new Dictionary<string, string>(o.Attributes) { ["Priority"] = "High" } },
            8 when stage == 0 => o with { Text = "The system should log errors." },
            12 when stage == 0 => o with { ParentAbsoluteNumber = 6 },
            _ => o,
        };
        objects = objects.Select(Change).ToList();
        var prefix = string.IsNullOrEmpty(module.Description) ? "REQ" : module.Description;
        var deleted = new DoorsObject(16, $"{prefix}-16", 2, 11, string.Empty, "The system shall support diagnostics over CAN.",
            "demo", "01.10.2026", "demo", "01.10.2026",
            new Dictionary<string, string> { ["Priority"] = "Low", ["Status"] = "Draft", ["Verification Method"] = "Test" });
        objects.Add(deleted);
        if (stage == 0)
        {
            // Object 12 was in chapter 2 then, after object 10's place.
            var twelve = objects.Single(o => o.AbsoluteNumber == 12);
            objects.Remove(twelve);
            objects.Insert(objects.FindIndex(o => o.AbsoluteNumber == 11), twelve);
        }

        return current with { Objects = objects };
    }

    private const string Project = "/Vehicle Project";
    private const string SystemRequirements = Project + "/01 Requirements/System Requirements";
    private const string DerivationLinks = Project + "/Derivation Links";
    private const string VerificationLinks = Project + "/03 Test/Verification Links";

    /// <summary>
    /// Sample traceability: software requirements are derived from the system requirement with the
    /// same number, and system test cases verify it. A few objects are left unlinked, so the
    /// coverage check has gaps to show.
    /// </summary>
    private static IEnumerable<(string Source, int SourceAbs, string LinkModule, string Target, int TargetAbs)> AllLinks()
    {
        (string Module, string LinkModule, int[] Unlinked)[] sources =
        [
            (Project + "/01 Requirements/Software Requirements", DerivationLinks, [5, 14]),
            (Project + "/03 Test/System Test Cases", VerificationLinks, [5, 9, 13]),
        ];
        foreach (var (module, linkModule, unlinked) in sources)
        {
            foreach (var o in Content(FindModule(module)).Objects.Where(o => o.Level == 2 && !unlinked.Contains(o.AbsoluteNumber)))
            {
                yield return (module, o.AbsoluteNumber, linkModule, SystemRequirements, o.AbsoluteNumber);
            }
        }
    }

    /// <summary>
    /// Demo links behave like DOORS: without <paramref name="openLinkedModules"/>, the objects at the
    /// other end are only known by number, and incoming links only by their source module.
    /// </summary>
    public async Task<DoorsModuleLinks> ReadLinksAsync(string moduleFullName, bool openLinkedModules, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to DOORS first.");
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        var module = FindModule(moduleFullName, _created);
        var contents = new Dictionary<string, DoorsModuleContent>(StringComparer.Ordinal);
        DoorsObject? Find(string path, int abs)
        {
            if (!contents.TryGetValue(path, out var content)) contents[path] = content = Content(FindModule(path));
            return content.Objects.FirstOrDefault(o => o.AbsoluteNumber == abs);
        }

        string Summary(DoorsObject o) => o.Heading.Length > 0 ? o.Heading : o.Text;

        var links = new List<DoorsLink>();
        foreach (var l in AllLinks())
        {
            if (l.Source == module.FullName)
            {
                var other = openLinkedModules ? Find(l.Target, l.TargetAbs) : null;
                links.Add(new DoorsLink(DoorsLinkDirection.Outgoing, l.SourceAbs, l.LinkModule, l.Target, l.TargetAbs,
                    other?.Identifier ?? string.Empty, other is null ? string.Empty : Summary(other)));
            }

            if (l.Target == module.FullName)
            {
                var other = openLinkedModules ? Find(l.Source, l.SourceAbs) : null;
                links.Add(openLinkedModules
                    ? new DoorsLink(DoorsLinkDirection.Incoming, l.TargetAbs, string.Empty, l.Source, l.SourceAbs,
                        other?.Identifier ?? string.Empty, other is null ? string.Empty : Summary(other))
                    : new DoorsLink(DoorsLinkDirection.Incoming, l.TargetAbs, string.Empty, l.Source, null, string.Empty, string.Empty));
            }
        }

        // Without the source module open, DOORS reports each source module once per object.
        var distinct = links.Distinct().OrderBy(l => l.AbsoluteNumber).ThenBy(l => l.Direction).ToList();
        return new DoorsModuleLinks(module.FullName, distinct, []);
    }

    /// <summary>Requirement text, with a few typical review findings for the quality check to show.</summary>
    private static string DemoText(int section, int req) => (section, req) switch
    {
        (1, 3) => "The system shall store every measurement and shall send it to the server.",
        (2, 2) => "The system should log errors where appropriate.",
        (3, 4) => "Response time: TBD",
        _ => $"The system shall perform function {section}.{req} within 100 ms.",
    };

    private static DoorsObject DemoObject(
        string prefix, int number, int level, int? parent, string heading, string text,
        DoorsAttributeDefinition[] definitions, params string[] values) =>
        new(number, $"{prefix}-{number}", level, parent, heading, text,
            "demo", "01.10.2026", "demo", "05.11.2026",
            definitions.Select((d, i) => (d.Name, Value: values[i])).ToDictionary(x => x.Name, x => x.Value));

    /// <summary>
    /// Writes a sample diagram for a few requirements of each formal module, as if DOORS had
    /// exported embedded OLE figures.
    /// </summary>
    public async Task<DoorsFigureExport> ExportFiguresAsync(string moduleFullName, string directory, CancellationToken cancellationToken = default)
    {
        var content = await ReadModuleAsync(moduleFullName, cancellationToken).ConfigureAwait(false);
        var image = Convert.FromBase64String(SampleFigurePng);
        var figures = new List<DoorsFigure>();
        foreach (var obj in content.Objects.Where(HasDemoFigure))
        {
            var fileName = $"{obj.AbsoluteNumber}_1.png";
            await File.WriteAllBytesAsync(Path.Combine(directory, fileName), image, cancellationToken).ConfigureAwait(false);
            figures.Add(new DoorsFigure(obj.AbsoluteNumber, 1, "ole", fileName));
        }

        return new DoorsFigureExport(figures, []);
    }

    // 240x120 PNG: "Sensor --CAN--> ECU" block diagram.
    private const string SampleFigurePng =
        "iVBORw0KGgoAAAANSUhEUgAAAPAAAAB4CAMAAAD7aI8VAAAAKlBMVEX+/v6itMtfe50pZrAfX62zx+Bti6/V5fnK1+eWoK1SWWM7QUg3PEMmKzHsda/oAAACgklEQVR42u2aCZLiMAxFkWJHXu9/3ZGy0MMUq4NDT/ivKNyYRujZijEkpxMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAfBTiwTUwMP2XefmmqEts30+3V17eudFLE350rptxt7wGR21hDXKDdBLemtetuOTG9rgio+t0HHfLa3CNdTPjHT+RffBhaqY7K4nHZdEtr8FtiStyu3bOCEeKUdukdyfWTEJ8QrhTXm5rYPcw97hUF5GNuto/I9wtrx2E+dxGXTs58NGF09yopYmyzvTBhXleoiLHmMTmm/2xhW3B0hWa9b+JTJj42MI2t0zTrAqf5oXr2MItQPiQwuPPDmwn4TGXxJ8TdsN5B3xV2CeD7I+ctaVkvYleyesicMwUKH5Q+Oeb7HXhSkrQlr2PWfO13hJfyesicFpfGqdx1B1w4qCtDqtfO32kFPsJ67dguSO85JnWCdoozDmGqU0UC8lYWV0lVN38k8QS9SZUE/mewnNd3xD2ikilNwkHrjWTGgabTxnTNKhUwhpXO6n+G7j9l5g7v9DcEM6KD9W/SdhicvVUizILi/qlakVs72L6+ZPC87y8bYZlfv16qJhwqHNknoSpXBHer6TX6sr89+O6YZW2FUrFso2ZX4VDsKN6Win0M6u78J1FaxWONdrxZ6uLPijSLMy1ZIvhU8laKIsw1Zyyl5C0zENv4bsfS1SNSbKWylZxCrULq5+/bJdjJ8yd4YXATcIPNh7XEg3Xn8fW8lcK75EXhCEMYQhDGMK/SHiHk2lNdMtrl9OlTcKd8vq6E+LS69KC7VPcKa+vu6jl6y5bOh3xwrRelxYBAAAAAAAAAAAAAAAAAAAAAAAAAAAAwHP8Aa7Wkq/33tmdAAAAAElFTkSuQmCC";

    public void Dispose() => IsConnected = false;

    private static DoorsItem Item(DoorsItemType type, string path, string description) =>
        new(type, path[(path.LastIndexOf('/') + 1)..], path, Id(path), description);

    private static string Id(string path) => ((uint)StableHash(path)).ToString("x8");

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 17;
            foreach (var c in s) h = h * 31 + c;
            return h;
        }
    }
}
