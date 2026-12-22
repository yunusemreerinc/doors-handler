using DoorsHandler.Core.Comparison;
using DoorsHandler.Core.Dxl;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace DoorsHandler.Core.Tests;

public class BaselineScriptTests
{
    [Fact]
    public void ReadModule_ForABaseline_LoadsItReadOnly_AndClosesOnlyWhatItOpened()
    {
        var script = DxlScripts.ReadModule("/P/\"SRS\"", new DoorsBaseline(2, 1, "RC\"1"));

        Assert.Contains("string dhSuffix = \"RC\\\"1\"", script);
        Assert.Contains("Baseline dhB = baseline(2, 1, dhSuffix)", script);
        Assert.Contains("ModuleVersion dhVer = moduleVersion(dhRef, dhB)", script);
        Assert.Contains("if (null dhVer || !baselineExists(dhVer))", script);
        Assert.Contains("dhMod = load(dhVer, false)", script);
        Assert.Contains("dhWasOpen = true", script);  // an already loaded baseline is left open
        Assert.Contains("ERR\\tBASELINE_NOT_FOUND", script);
        Assert.DoesNotContain("read(dhModPath", script); // not the current version
        Assert.DoesNotContain("save(", script);
    }

    [Fact]
    public void ReadModule_ForABaselineWithoutSuffix_PassesNull()
    {
        Assert.Contains("string dhSuffix = null", DxlScripts.ReadModule("/P/SRS", new DoorsBaseline(1, 0, "")));
        Assert.DoesNotContain("dhSuffix", DxlScripts.ReadModule("/P/SRS"));
    }

    [Fact]
    public void ListBaselines_IteratesTheModulesBaselines()
    {
        var script = DxlScripts.ListBaselines("/P/SRS");

        Assert.Contains("for b in dhMod do", script);
        Assert.Contains("dhMod = read(dhModPath, false)", script);
        Assert.Contains("close(dhMod, false)", script);
        Assert.Contains("annotation(b)", script);
    }

    [Fact]
    public void ParseBaselines_ReadsAndSortsOldestFirst()
    {
        var list = DxlResultParser.ParseBaselines(
            "M\t/P/SRS\n"
            + "B\t2\t0\tRC1\tRelease\\ncandidate\tanna\t01 October 2026\t1790841600\n"
            + "B\t1\t0\t\tInitial\tbob\t\t\n"
            + "OK\n");

        Assert.Equal("/P/SRS", list.ModuleFullName);
        Assert.Equal(["1.0", "2.0 RC1"], list.Baselines.Select(b => b.Version));
        var rc = list.Baselines[1];
        Assert.Equal("Release\ncandidate", rc.Annotation);
        Assert.Equal("anna", rc.CreatedBy);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1790841600), rc.CreatedOn);
        Assert.Null(list.Baselines[0].CreatedOn);
        Assert.True(rc.IsSameVersion(new DoorsBaseline(2, 0, "RC1")));
        Assert.False(rc.IsSameVersion(new DoorsBaseline(2, 0, "")));
    }

    [Fact]
    public void BaselineNotFound_IsReportedAsModuleNotAccessible()
    {
        var ex = Assert.Throws<DoorsException>(() => DxlResultParser.ParseModuleContent("ERR\tBASELINE_NOT_FOUND\t/P/SRS\t\n"));
        Assert.Equal(DoorsErrorKind.ModuleNotAccessible, ex.Kind);
        Assert.Contains("baseline of module '/P/SRS' was not found", ex.Message);
    }
}

public class ModuleComparerTests : IDisposable
{
    private const string Syrs = "/Vehicle Project/01 Requirements/System Requirements";
    private readonly string _dir = Directory.CreateTempSubdirectory("dh-compare-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DoorsObject Obj(int abs, int? parent, string text, string status = "Draft", string heading = "") =>
        new(abs, $"R-{abs}", parent is null ? 1 : 2, parent, heading, text, "", "", "u", "d", new Dictionary<string, string> { ["Status"] = status });

    private static DoorsModuleContent Module(DoorsObject[] objects, params string[] attributes) =>
        new("M", "/P/M", "", (attributes.Length == 0 ? ["Status"] : attributes).Select(a => new DoorsAttributeDefinition(a, "String")).ToList(), objects, []);

    [Fact]
    public void Compare_FindsAddedDeletedModifiedAndUnchangedObjects()
    {
        var before = Module([Obj(1, null, "", heading: "Intro"), Obj(2, 1, "a"), Obj(3, 1, "b"), Obj(4, 1, "line1\r\nline2")]);
        var after = Module([Obj(1, null, "", heading: "Intro"), Obj(2, 1, "a2", "Approved"), Obj(4, 1, "line1\nline2"), Obj(5, 1, "new")]);

        var comparison = ModuleComparer.Compare(before, after, "Baseline 1.0", "Current version");

        Assert.Equal([1, 2, 3, 4, 5], comparison.Objects.Select(o => o.AbsoluteNumber)); // deleted 3 stays in place
        Assert.Equal((1, 1, 1, 2), (comparison.Added, comparison.Deleted, comparison.Modified, comparison.Unchanged));
        var two = comparison.Objects[1];
        Assert.Equal(ObjectChangeKind.Modified, two.Kind);
        Assert.Equal("Object Text, Status", two.ChangedFields);
        Assert.Equal(new FieldChange("Status", "Draft", "Approved"), two.Changes[1]);
        Assert.Equal(ObjectChangeKind.Unchanged, comparison.Objects[3].Kind); // only line endings differ
        Assert.Equal("1 added, 1 deleted, 1 modified, 2 unchanged (Baseline 1.0 → Current version).", comparison.Summary);
    }

    [Fact]
    public void Compare_ReportsMovesAndAttributesInOnlyOneVersion()
    {
        var before = Module([Obj(1, null, "", heading: "A"), Obj(2, null, "", heading: "B"), Obj(3, 1, "x")], "Status", "Old");
        var after = Module([Obj(1, null, "", heading: "A"), Obj(2, null, "", heading: "B"), Obj(3, 2, "x")], "Status", "New");

        var comparison = ModuleComparer.Compare(before, after, "Baseline 1.0", "Baseline 2.0");

        var moved = comparison.Objects.Single(o => o.AbsoluteNumber == 3);
        var position = Assert.Single(moved.Changes);
        Assert.Equal(ModuleComparer.PositionField, position.Field);
        Assert.Equal("level 2, under R-1 A", position.Before);
        Assert.Equal("level 2, under R-2 B", position.After);
        Assert.Contains("Attributes only in Baseline 1.0, not compared: Old.", comparison.Notes);
        Assert.Contains("Attributes only in Baseline 2.0, not compared: New.", comparison.Notes);
    }

    [Fact]
    public void Compare_SameVersions_HasNoChanges()
    {
        var module = Module([Obj(1, null, "a"), Obj(2, 1, "b")]);
        var comparison = ModuleComparer.Compare(module, module, "Baseline 1.0", "Baseline 1.0");

        Assert.Empty(comparison.Changes);
        Assert.StartsWith("No differences", comparison.Summary);
    }

    [Fact]
    public void ChangeImpact_ListsObjectsLinkedToAddedAndModifiedObjects()
    {
        var before = Module([Obj(2, null, "a"), Obj(3, null, "b"), Obj(9, null, "gone")]);
        var after = Module([Obj(2, null, "a2"), Obj(3, null, "b2"), Obj(4, null, "new")]);
        var comparison = ModuleComparer.Compare(before, after, "Baseline 1.0", "Baseline 2.0");
        var links = new DoorsModuleLinks("/P/M",
        [
            new(DoorsLinkDirection.Incoming, 2, "", "/P/Tests", 7, "T-7", "test"),
            new(DoorsLinkDirection.Incoming, 2, "", "/P/Tests", 7, "T-7", "test"),   // duplicate counts once
            new(DoorsLinkDirection.Outgoing, 4, "/P/Satisfies", "/P/SyRS", 1, "S-1", "sys"),
        ], ["A linked module was not opened."]);

        var impact = ChangeImpactAnalyzer.Analyze(comparison, links, toIsCurrent: false);

        Assert.Equal(2, impact.Rows.Count);
        Assert.Equal("← linked from", impact.Rows[0].DirectionText);
        Assert.Equal("Satisfies", impact.Rows[1].LinkModuleName);
        Assert.Equal(3, Assert.Single(impact.WithoutLinks).AbsoluteNumber);
        Assert.Equal("2 linked object(s) in 2 module(s) may need review.", impact.Summary);
        Assert.Contains(impact.Notes, n => n.StartsWith("Deleted objects are not listed"));
        Assert.Contains("Links are those of the current version, not of Baseline 2.0.", impact.Notes);
        Assert.Contains("A linked module was not opened.", impact.Notes);
    }

    [Fact]
    public async Task Demo_BaselineHistory_ProducesEveryKindOfChange()
    {
        using var client = new DemoDoorsClient();
        await client.ConnectAsync();

        var list = await client.ListBaselinesAsync(Syrs);
        Assert.Equal(["1.0", "1.1", "2.0 RC1"], list.Baselines.Select(b => b.Version));
        Assert.Empty((await client.ListBaselinesAsync("/Vehicle Project/02 Design/Software Architecture")).Baselines);

        var oldest = await client.ReadBaselineAsync(Syrs, list.Baselines[0]);
        var current = await client.ReadModuleAsync(Syrs);
        var comparison = ModuleComparer.Compare(oldest, current, ModuleComparer.Label(list.Baselines[0]), ModuleComparer.Label(null));

        Assert.Equal("Current version", comparison.ToLabel);
        Assert.Equal([10, 15], comparison.Changes.Where(c => c.Kind == ObjectChangeKind.Added).Select(c => c.AbsoluteNumber));
        Assert.Equal(16, Assert.Single(comparison.Changes, c => c.Kind == ObjectChangeKind.Deleted).AbsoluteNumber);
        Assert.Equal([4, 7, 8, 12], comparison.Changes.Where(c => c.Kind == ObjectChangeKind.Modified).Select(c => c.AbsoluteNumber));
        Assert.Contains("Position", comparison.Changes.Single(c => c.AbsoluteNumber == 12).ChangedFields);

        var rc = await client.ReadBaselineAsync(Syrs, list.Baselines[2]);
        var recent = ModuleComparer.Compare(rc, current, "Baseline 2.0 RC1", "Current version");
        Assert.Equal((1, 1, 0), (recent.Added, recent.Deleted, recent.Modified));

        var links = await client.ReadLinksAsync(Syrs, openLinkedModules: true);
        var impact = ChangeImpactAnalyzer.Analyze(comparison, links, toIsCurrent: true);
        Assert.NotEmpty(impact.Rows);
        Assert.All(impact.Rows, r => Assert.NotEqual(ObjectChangeKind.Deleted, r.Change.Kind));

        await Assert.ThrowsAsync<DoorsException>(() => client.ReadBaselineAsync(Syrs, new DoorsBaseline(9, 9, "")));
    }

    [Fact]
    public async Task ReportWriters_WriteValidFiles()
    {
        using var client = new DemoDoorsClient();
        await client.ConnectAsync();
        var list = await client.ListBaselinesAsync(Syrs);
        var comparison = ModuleComparer.Compare(await client.ReadBaselineAsync(Syrs, list.Baselines[0]),
            await client.ReadModuleAsync(Syrs), "Baseline 1.0", "Current version");
        var impact = ChangeImpactAnalyzer.Analyze(comparison, await client.ReadLinksAsync(Syrs, true), toIsCurrent: true);

        var xlsx = Path.Combine(_dir, "c.xlsx");
        ComparisonReportWriter.WriteExcel(xlsx, comparison, impact, DateTimeOffset.Now);
        using (var doc = SpreadsheetDocument.Open(xlsx, false))
        {
            Assert.Equal(["Summary", "Changes", "Field changes", "Impact"],
                doc.WorkbookPart!.Workbook!.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>().Select(s => s.Name!.Value!));
            Assert.Empty(new OpenXmlValidator().Validate(doc));
        }

        var csv = Path.Combine(_dir, "c.csv");
        ComparisonReportWriter.WriteCsv(csv, comparison, ';');
        var lines = File.ReadAllLines(csv);
        Assert.Equal("Absolute Number;Identifier;Change;Field;Before;After", lines[0].TrimStart('\uFEFF'));
        Assert.Contains(lines, l => l.StartsWith("7;SyRS-7;Modified;Object Text;", StringComparison.Ordinal) && l.Contains("200 ms"));
        Assert.Contains(lines, l => l.StartsWith("16;SyRS-16;Deleted;;", StringComparison.Ordinal));
    }
}
