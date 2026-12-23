using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DoorsHandler.Core.Export;

namespace DoorsHandler.Core.Tests;

public sealed class ExcelHtmlExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dh-export-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DoorsObject Obj(int number, int level, string heading, string text, string priority = "") =>
        new(number, $"SRS-{number}", level, level == 1 ? null : 1, heading, text, "jdoe", "01.10.2026", "amy", "02.10.2026",
            new Dictionary<string, string> { ["Priority"] = priority });

    private static ModuleExportResult Module(string name, params DoorsObject[] objects) =>
        new(new DoorsItem(DoorsItemType.Formal, name, $"/P/{name}", "00000001", ""),
            new DoorsModuleContent(name, $"/P/{name}", "Software requirements", [new("Priority", "Enum")], objects, []),
            null);

    private static readonly ModuleExportResult Failed =
        new(new DoorsItem(DoorsItemType.Formal, "Locked", "/P/Locked", "2", ""), null,
            new DoorsException(DoorsErrorKind.ModuleNotAccessible, "locked exclusively"));

    private static readonly DoorsSessionInfo Session = new("jdoe", "db", "9.7");
    private static readonly DateTimeOffset At = new(2026, 12, 22, 10, 30, 0, TimeSpan.Zero);

    private static List<List<string>> ReadSheet(string path, string sheetName)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        var workbook = doc.WorkbookPart!;
        var sheet = workbook.Workbook!.Descendants<Sheet>().Single(s => s.Name == sheetName);
        var part = (WorksheetPart)workbook.GetPartById(sheet.Id!);
        return part.Worksheet!.Descendants<Row>()
            .Select(r => r.Elements<Cell>().Select(c => c.InlineString?.InnerText ?? c.CellValue?.Text ?? string.Empty).ToList())
            .ToList();
    }

    private static List<string> SheetNames(string path)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        return doc.WorkbookPart!.Workbook!.Descendants<Sheet>().Where(s => s.State is null).Select(s => s.Name!.Value!).ToList();
    }

    [Fact]
    public void Excel_HasSummaryAndOneSheetPerModuleWithObjectsAndAttributes()
    {
        var path = Path.Combine(_dir, "out.xlsx");
        var srs = Module("SRS", Obj(1, 1, "1 Intro", ""), Obj(2, 2, "", "The system shall start.", "High"))
            with { Figures = [new ExportedFigure(2, 1, "ole", "out_figures/SRS/2_1.png")] };

        var warnings = ModuleExcelExporter.Write(path, [srs, Failed], Session, At);

        Assert.Empty(warnings);
        Assert.Equal(["Modules", "SRS"], SheetNames(path));

        var summary = ReadSheet(path, "Modules");
        Assert.Equal("Module", summary[0][0]);
        Assert.Equal(["SRS", "/P/SRS", "2", "1", "Exported"], summary[1].Take(5));
        Assert.StartsWith("Not exported: locked exclusively", summary[2][4]);

        var rows = ReadSheet(path, "SRS");
        Assert.Equal([.. ModuleExcelExporter.StandardColumns, "Priority", "Figures"], rows[0]);
        Assert.Equal(["2", "SRS-2", "2", "1", "", "The system shall start."], rows[2].Take(6));
        Assert.Equal("High", rows[2][10]);
        Assert.Equal("out_figures/SRS/2_1.png", rows[2][11]);
    }

    [Fact]
    public void Excel_ShortensValuesLongerThanACellAndSaysSo()
    {
        var path = Path.Combine(_dir, "long.xlsx");
        var warnings = ModuleExcelExporter.Write(path, [Module("SRS", Obj(1, 1, "", new string('x', 40_000)))], Session, At);

        Assert.Contains("shortened", Assert.Single(warnings));
        var text = ReadSheet(path, "SRS")[1][5];
        Assert.Equal(SpreadsheetWriter.MaxCellCharacters, text.Length);
        Assert.EndsWith("[shortened]", text);
    }

    [Fact]
    public void Excel_SheetNamesFollowExcelRules()
    {
        var path = Path.Combine(_dir, "names.xlsx");
        ModuleExcelExporter.Write(path,
            [Module("A/B:C*?[x]", Obj(1, 1, "h", "")), Module("Modules", Obj(1, 1, "h", "")), Module(new string('n', 40), Obj(1, 1, "h", ""))],
            Session, At);

        Assert.Equal(["Modules", "A_B_C___x_", "Modules (2)", new string('n', 31)], SheetNames(path));
    }

    [Fact]
    public void Excel_IsValidOpenXml()
    {
        var path = Path.Combine(_dir, "valid.xlsx");
        var srs = Module("SRS", Obj(1, 1, "1 Intro", ""), Obj(2, 2, "", "Text", "High"))
            with { Figures = [new ExportedFigure(2, 1, "ole", "f/2_1.png")] };
        ModuleExcelExporter.Write(path, [srs, Failed], Session, At);

        using var doc = SpreadsheetDocument.Open(path, false);
        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc)
            .Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a\u0001b", "a_x0001_b")]
    [InlineData("keep _x0041_ literal", "keep _x005F_x0041_ literal")]
    [InlineData("line\r\nbreak", "line\nbreak")]
    public void Excel_CellTextEscapesWhatExcelWouldMisread(string value, string expected) =>
        Assert.Equal(expected, SpreadsheetWriter.CellText(value));

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void Excel_ColumnNames(int index, string name) => Assert.Equal(name, SpreadsheetWriter.ColumnName(index));

    [Fact]
    public void Html_ShowsModulesEscapedAndLinksFigures()
    {
        var srs = Module("SRS <1>", Obj(1, 1, "1 Intro", ""), Obj(2, 2, "", "Use <script>alert(1)</script> & more", "High"))
            with { Figures = [new ExportedFigure(2, 1, "ole", "out figures/SRS #1/2_1.png")] };

        var html = ModuleHtmlExporter.ToHtml([srs, Failed], Session, At);

        Assert.Contains("Content-Security-Policy", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Use &lt;script&gt;alert(1)&lt;/script&gt; &amp; more", html);
        Assert.Contains("SRS &lt;1&gt;", html);
        Assert.Contains("<b>Priority:</b> High", html);
        Assert.Contains("src=\"out%20figures/SRS%20%231/2_1.png\"", html);
        Assert.Contains("could not be exported: locked exclusively", html);
        Assert.Contains("href=\"#m2\"", html); // contents list for several modules
        Assert.Contains("padding-left:28px", html); // level 2 is indented
    }

    [Theory]
    [InlineData("a.json", ModuleExportFormat.Json)]
    [InlineData("a.XLSX", ModuleExportFormat.Excel)]
    [InlineData("a.htm", ModuleExportFormat.Html)]
    [InlineData("a.html", ModuleExportFormat.Html)]
    [InlineData("a.txt", null)]
    [InlineData("a", null)]
    public void Format_FromPath(string path, ModuleExportFormat? expected) =>
        Assert.Equal(expected, ModuleExportFormats.FromPath(path));

    [Theory]
    [InlineData(ModuleExportFormat.Json)]
    [InlineData(ModuleExportFormat.Excel)]
    [InlineData(ModuleExportFormat.Html)]
    public async Task Write_ReplacesAnExistingFileAndLeavesNoTemporaryFiles(ModuleExportFormat format)
    {
        var path = Path.Combine(_dir, "export" + format.Extension());
        await File.WriteAllTextAsync(path, "old");

        await ModuleExportFormats.WriteAsync(format, path, [Module("SRS", Obj(1, 1, "h", "t"))], Session, At);

        Assert.NotEqual("old", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(_dir));
    }
}
