using System.Text.Json;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Traceability;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace DoorsHandler.Core.Tests;

public class LinkScriptTests
{
    private const string AllSupported =
        "P\tTARGET_MODNAME\t\nP\tTARGET_VERSION\t\nP\tSOURCE_MODNAME\t\nP\tSOURCE_VERSION\t\n"
        + "P\tLINKMODULE_MODULE\t\nP\tLINKMODULE_MODNAME\t\nP\tSOURCE_MODULES\t\nOK\n";

    [Fact]
    public void Probe_ChecksEveryVariantWithCheckDxl()
    {
        var script = LinkScripts.Probe();

        foreach (var key in new[] { "TARGET_MODNAME", "TARGET_VERSION", "SOURCE_MODNAME", "SOURCE_VERSION", "LINKMODULE_MODULE", "LINKMODULE_MODNAME", "SOURCE_MODULES" })
        {
            Assert.Contains($"dhOut += \"P\\t{key}\"", script);
        }

        Assert.Contains("checkDXL", script);
        Assert.DoesNotContain("for o in entire", script); // nothing is run, only compiled
    }

    [Fact]
    public void ParseLinkProbe_PicksTheFirstVariantThatCompiles()
    {
        var support = DxlResultParser.ParseLinkProbe(
            "P\tTARGET_MODNAME\t-E- incorrect arguments for (target)\nP\tTARGET_VERSION\t\n"
            + "P\tSOURCE_MODNAME\t-W- unused\nP\tSOURCE_VERSION\t\n"
            + "P\tLINKMODULE_MODULE\t-E- x\nP\tLINKMODULE_MODNAME\t-E- y\nP\tSOURCE_MODULES\t-E- z\nOK\n");

        Assert.Contains("targetVersion", support.Target);
        Assert.Contains("ModName_ dhS = source(dhR)", support.Source);
        Assert.Equal(LinkScripts.NoLinkModule, support.LinkModule);
        Assert.False(support.SourceModules);
        Assert.True(support.Any);
        Assert.Contains("TARGET_MODNAME: -E- incorrect arguments", support.Details);
        Assert.DoesNotContain("SOURCE_MODNAME", support.Details); // a warning still compiles
    }

    [Fact]
    public void ReadLinks_EmbedsPathSafely_AndClosesOnlyModulesItOpened()
    {
        var support = DxlResultParser.ParseLinkProbe(AllSupported);
        var script = LinkScripts.ReadLinks("/P/\"Quoted\" SRS", support, openLinkedModules: true, maxLinkedModules: 7);

        Assert.Contains("string dhModPath = \"/P/\\\"Quoted\\\" SRS\"", script);
        Assert.Contains("bool dhOpenLinked = true", script);
        Assert.Contains("int dhMaxOpen = 7", script);
        Assert.Contains("read(p, false)", script);               // linked modules: read-only, hidden
        Assert.Contains("if (!was) {\n        put(dhToClose", script.Replace("\r", ""));
        Assert.Contains("for (dhK = dhCloseCount - 1; dhK >= 0; dhK--)", script); // closed in reverse order
        Assert.Contains("if (!dhWasOpen) {", script);
        Assert.Contains("for l in o -> \"*\" do", script);
        Assert.Contains("for r in o <- \"*\" do", script);
        Assert.Contains("void dhOpenSources(Object o) {\n    ModName_ s", script.Replace("\r", ""));
        Assert.DoesNotContain("save(", script);                   // never writes to DOORS
    }

    [Fact]
    public void ReadLinks_WithoutIncomingSupport_ReadsOnlyOutgoingLinks()
    {
        var support = DxlResultParser.ParseLinkProbe(AllSupported) with { Source = null };
        var script = LinkScripts.ReadLinks("/P/SRS", support, openLinkedModules: false);

        Assert.Contains("bool dhIncoming = false", script);
        Assert.Contains("bool dhOpenLinked = false", script);
        Assert.DoesNotContain("sourceAbsNo", script);
    }

    [Fact]
    public void ParseLinks_ReadsOutgoingAndIncomingLinks()
    {
        var links = DxlResultParser.ParseLinks(
            "M\t/P/SRS\n"
            + "L\tout\t3\t/P/Satisfies\t/P/SyRS\t12\tSYS-12\tThe car shall\\tstart\n"
            + "L\tin\t3\t\t/P/Tests\t\t\t\n"
            + "W\tLINKED_MODULE_LIMIT\t/P/Other\nOK\n");

        Assert.Equal("/P/SRS", links.ModuleFullName);
        Assert.Equal(2, links.Links.Count);
        Assert.Equal(new DoorsLink(DoorsLinkDirection.Outgoing, 3, "/P/Satisfies", "/P/SyRS", 12, "SYS-12", "The car shall\tstart"), links.Links[0]);
        Assert.Equal(new DoorsLink(DoorsLinkDirection.Incoming, 3, "", "/P/Tests", null, "", ""), links.Links[1]);
        Assert.Equal("Tests (object unknown)", links.Links[1].OtherText);
        Assert.Contains("'/P/Other' was not opened", Assert.Single(links.Warnings));
    }

    [Fact]
    public void ParseLinks_ReportsInaccessibleModule()
    {
        var ex = Assert.Throws<DoorsException>(() => DxlResultParser.ParseLinks("ERR\tMODULE_NOT_ACCESSIBLE\t/P/SRS\tlocked\n"));
        Assert.Equal(DoorsErrorKind.ModuleNotAccessible, ex.Kind);
    }

    [Fact]
    public async Task ReadLinks_ProbesOnce_AndThrowsWhenNothingCompiles()
    {
        var executor = new ScriptedExecutor(
            "OK\nS\tu\tdb\t9.7\n",
            "P\tTARGET_MODNAME\t\nP\tSOURCE_MODNAME\t-E- a\nP\tSOURCE_VERSION\t-E- b\nP\tLINKMODULE_MODULE\t\nP\tSOURCE_MODULES\t\nOK\n",
            "M\t/P/A\nL\tout\t1\t/P/L\t/P/B\t2\tB-2\tx\nOK\n",
            "M\t/P/B\nOK\n");
        using var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();

        var a = await client.ReadLinksAsync("/P/A", true);
        await client.ReadLinksAsync("/P/B", true);

        Assert.Equal(4, executor.Scripts.Count); // connect, probe, A, B
        Assert.Single(a.Links);
        Assert.Contains("only the other direction", Assert.Single(a.Warnings));

        var none = new ScriptedExecutor("OK\nS\tu\tdb\t9.7\n", "P\tTARGET_MODNAME\t-E- a\nP\tSOURCE_MODNAME\t-E- b\nOK\n");
        using var old = new DxlDoorsClient(none);
        await old.ConnectAsync();
        var ex = await Assert.ThrowsAsync<DoorsException>(() => old.ReadLinksAsync("/P/A", true));
        Assert.Equal(DoorsErrorKind.LinksNotSupported, ex.Kind);
        Assert.Contains("TARGET_MODNAME: -E- a", ex.Message);
    }

    private sealed class ScriptedExecutor(params string[] responses) : IDxlExecutor
    {
        private readonly Queue<string> _responses = new(responses);
        public List<string> Scripts { get; } = [];

        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default)
        {
            Scripts.Add(dxl);
            return Task.FromResult(_responses.Dequeue());
        }

        public void Dispose() { }
    }
}

public class TraceabilityTests : IDisposable
{
    private const string Syrs = "/Vehicle Project/01 Requirements/System Requirements";
    private const string Srs = "/Vehicle Project/01 Requirements/Software Requirements";
    private const string Tests = "/Vehicle Project/03 Test/System Test Cases";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("dh-trace-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DoorsObject Obj(int abs, string heading, string text) =>
        new(abs, $"R-{abs}", heading.Length > 0 ? 1 : 2, null, heading, text, "", "", "", "", new Dictionary<string, string>());

    private static DoorsLink Out(int abs, string module, int other) =>
        new(DoorsLinkDirection.Outgoing, abs, "/P/Links", module, other, $"X-{other}", "");

    private static (DoorsModuleContent, DoorsModuleLinks) Module(DoorsObject[] objects, params DoorsLink[] links) =>
        (new DoorsModuleContent("SRS", "/P/SRS", "", [], objects, []), new DoorsModuleLinks("/P/SRS", links, []));

    [Fact]
    public void Analyze_CountsRequirementsWithLinks_AndSkipsHeadings()
    {
        var module = Module(
            [Obj(1, "Intro", ""), Obj(2, "", "shall a"), Obj(3, "", "shall b"), Obj(4, "", "shall c")],
            Out(2, "/P/SyRS", 7), Out(2, "/P/SyRS", 7), Out(3, "/P/Other", 1),
            new DoorsLink(DoorsLinkDirection.Incoming, 4, "", "/P/Tests", null, "", ""));

        var report = CoverageAnalyzer.Analyze([module], new CoverageSettings(), Now);

        Assert.Equal(3, report.Checked);           // the heading is not a requirement
        Assert.Equal(2, report.Covered);           // 2 and 3 have outgoing links; 4 only incoming
        var two = report.Rows.Single(r => r.AbsoluteNumber == 2);
        Assert.Equal(1, two.CountedLinks);         // the same object linked twice counts once
        Assert.Equal("→ X-7", two.LinkedTo);
        Assert.False(report.Rows.Single(r => r.AbsoluteNumber == 4).Covered);
        Assert.Equal("66.7 %", report.Modules[0].PercentText);
    }

    [Fact]
    public void Analyze_FiltersByModuleDirectionAndMinimum()
    {
        var module = Module(
            [Obj(2, "", "a"), Obj(3, "", "b"), Obj(4, "", "c")],
            Out(2, "/P/SyRS", 7), Out(2, "/P/SyRS", 8), Out(3, "/P/Other", 1),
            new DoorsLink(DoorsLinkDirection.Incoming, 4, "", "/P/Tests", null, "", ""));

        Assert.Equal(1, CoverageAnalyzer.Analyze([module], new CoverageSettings(OtherModule: "/P/SyRS"), Now).Covered);
        Assert.Equal(1, CoverageAnalyzer.Analyze([module], new CoverageSettings(MinimumLinks: 2), Now).Covered);
        Assert.Equal(1, CoverageAnalyzer.Analyze([module], new CoverageSettings(CoverageDirection.Incoming), Now).Covered);
        Assert.Equal(3, CoverageAnalyzer.Analyze([module], new CoverageSettings(CoverageDirection.Either), Now).Covered);
        Assert.Equal(["/P/Other", "/P/SyRS", "/P/Tests"], CoverageAnalyzer.LinkedModules([module.Item2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => CoverageAnalyzer.Analyze([module], new CoverageSettings(MinimumLinks: 0), Now));
    }

    [Fact]
    public void RuleText_DescribesTheSettings()
    {
        var report = CoverageAnalyzer.Analyze([], new CoverageSettings(CoverageDirection.Incoming, OtherModule: "/P/Tests", MinimumLinks: 2), Now);
        Assert.Equal("Requirements (objects with text) with at least 2 incoming links from /P/Tests", report.RuleText);
        Assert.Equal(100, report.Percent);
    }

    [Fact]
    public async Task Demo_HasLinksBothWays_AndUncoveredRequirements()
    {
        using var client = new DemoDoorsClient();
        await client.ConnectAsync();

        var srs = await client.ReadLinksAsync(Srs, openLinkedModules: true);
        var syrs = await client.ReadLinksAsync(Syrs, openLinkedModules: true);
        var syrsClosed = await client.ReadLinksAsync(Syrs, openLinkedModules: false);

        Assert.All(srs.Links, l => Assert.Equal(DoorsLinkDirection.Outgoing, l.Direction));
        Assert.All(srs.Links, l => Assert.NotEmpty(l.OtherIdentifier));
        Assert.Contains(syrs.Links, l => l.Direction == DoorsLinkDirection.Incoming && l.OtherModule == Tests && l.OtherIdentifier.Length > 0);
        Assert.All(syrsClosed.Links, l => Assert.Null(l.OtherAbsoluteNumber)); // like DOORS without the source module open

        var content = await client.ReadModuleAsync(Srs);
        var report = CoverageAnalyzer.Analyze([(content, srs)], new CoverageSettings(), Now);
        Assert.InRange(report.Covered, 1, report.Checked - 1);

        var syrsContent = await client.ReadModuleAsync(Syrs);
        var tested = CoverageAnalyzer.Analyze([(syrsContent, syrs)],
            new CoverageSettings(CoverageDirection.Incoming, OtherModule: Tests), Now);
        Assert.InRange(tested.Covered, 1, tested.Checked - 1);
    }

    [Fact]
    public async Task Export_WithLinks_AddsThemToJsonExcelAndHtml()
    {
        using var client = new DemoDoorsClient();
        var session = await client.ConnectAsync();
        var item = (await client.ListItemsAsync("/Vehicle Project", true)).Items.Single(i => i.FullName == Srs);

        var results = await ModuleJsonExporter.ReadModulesAsync(client, [item], includeLinks: true);
        var links = Assert.Single(results).Links;
        Assert.NotNull(links);
        Assert.NotEmpty(links);

        using var json = JsonDocument.Parse(ModuleJsonExporter.ToJson(results, session, Now));
        var linked = json.RootElement.GetProperty("modules")[0].GetProperty("objects").EnumerateArray()
            .First(o => o.TryGetProperty("links", out _)).GetProperty("links")[0];
        Assert.Equal("out", linked.GetProperty("direction").GetString());
        Assert.Equal(Syrs, linked.GetProperty("module").GetString());
        Assert.True(linked.TryGetProperty("identifier", out _));

        var xlsx = Path.Combine(_dir, "m.xlsx");
        await ModuleExportFormats.WriteAsync(ModuleExportFormat.Excel, xlsx, results, session, Now, default, null);
        using (var doc = SpreadsheetDocument.Open(xlsx, false))
        {
            Assert.Contains(doc.WorkbookPart!.Workbook!.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>(), s => s.Name == "Links");
            Assert.Empty(new OpenXmlValidator().Validate(doc));
        }

        var html = ModuleHtmlExporter.ToHtml(results, session, Now);
        Assert.Contains("class=\"links\"", html);
        Assert.Contains("<span class=\"dir\">→</span> Derivation Links:", html);

        var without = await ModuleJsonExporter.ReadModulesAsync(client, [item]);
        Assert.Null(without[0].Links);
        Assert.DoesNotContain("\"links\"", ModuleJsonExporter.ToJson(without, session, Now));
    }

    [Fact]
    public void ReportWriters_WriteValidFiles()
    {
        var module = Module([Obj(2, "", "=cmd|' /C calc'!A0"), Obj(3, "", "b")], Out(2, "/P/SyRS", 7));
        var report = CoverageAnalyzer.Analyze([module], new CoverageSettings(), Now);

        var xlsx = Path.Combine(_dir, "t.xlsx");
        CoverageReportWriter.WriteExcel(xlsx, report);
        using (var doc = SpreadsheetDocument.Open(xlsx, false))
        {
            Assert.Equal(["Coverage", "Objects", "Settings"],
                doc.WorkbookPart!.Workbook!.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>().Select(s => s.Name!.Value!));
            Assert.Empty(new OpenXmlValidator().Validate(doc));
        }

        var csv = Path.Combine(_dir, "t.csv");
        CoverageReportWriter.WriteCsv(csv, report, ';');
        var lines = File.ReadAllLines(csv);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Module;Absolute Number;Identifier", lines[0].TrimStart('\uFEFF'));
        Assert.Contains("\t=cmd", lines[1]); // formula defused
        Assert.EndsWith("No;0;0;0;", lines[2]);
    }
}
