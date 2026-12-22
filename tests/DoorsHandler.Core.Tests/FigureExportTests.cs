using System.Text.Json;
using DoorsHandler.Core;
using DoorsHandler.Core.Dxl;

namespace DoorsHandler.Core.Tests;

public class FigureScriptTests
{
    public static TheoryData<OleFigureApi, bool> Variants => new()
    {
        { OleFigureApi.ExportPicturePng, true },
        { OleFigureApi.OleSaveBitmap, true },
        { OleFigureApi.ExportPicturePng, false },
        { OleFigureApi.None, true },
    };

    [Theory]
    [MemberData(nameof(Variants))]
    public void ExportFigures_IsAsciiAndBalanced_ForEveryVariant(OleFigureApi ole, bool pictures)
    {
        var script = FigureScripts.ExportFigures("/P/SRS", @"C:\Exports\out_figures\SRS", new FigureApiSupport(ole, pictures, ""));

        AssertBalancedAscii(script);
    }

    [Fact]
    public void ExportFigures_UsesOnlyTheSupportedFunctions()
    {
        var png = FigureScripts.ExportFigures("/P/SRS", @"C:\x", new FigureApiSupport(OleFigureApi.ExportPicturePng, false, ""));
        var bmp = FigureScripts.ExportFigures("/P/SRS", @"C:\x", new FigureApiSupport(OleFigureApi.OleSaveBitmap, true, ""));

        Assert.Contains("formatPNG", png);
        Assert.DoesNotContain("oleSaveBitmap", png);
        Assert.DoesNotContain("getPictName", png);
        Assert.Contains("oleSaveBitmap", bmp);
        Assert.Contains("getPictName", bmp);
        Assert.DoesNotContain("formatPNG", bmp);
    }

    [Fact]
    public void ExportFigures_EmbedsWindowsDirectoryWithTrailingSeparator()
    {
        var script = FigureScripts.ExportFigures("P/SRS/", @"C:\Exports\out_figures\SRS", new FigureApiSupport(OleFigureApi.ExportPicturePng, true, ""));

        Assert.Contains("dhModPath = \"/P/SRS\"", script);
        Assert.Contains(@"dhDir = ""C:\\Exports\\out_figures\\SRS\\""", script);
    }

    [Fact]
    public void Probe_ChecksEveryVariantWithoutRunningIt()
    {
        var script = FigureScripts.Probe();

        Assert.Contains("checkDXL(code)", script);
        foreach (var key in new[] { FigureScripts.ProbeOlePng, FigureScripts.ProbeOleBitmap, FigureScripts.ProbePicture })
        {
            Assert.Contains($"\"P\\t{key}\"", script);
        }

        AssertBalancedAscii(script);
    }

    private static void AssertBalancedAscii(string script)
    {
        Assert.All(script, c => Assert.True(c < 128, $"Non-ASCII character '{c}' in DXL script"));
        var code = StripLiterals(script);
        Assert.Equal(code.Count(c => c == '{'), code.Count(c => c == '}'));
        Assert.Equal(code.Count(c => c == '('), code.Count(c => c == ')'));
    }

    private static string StripLiterals(string code)
    {
        var sb = new System.Text.StringBuilder();
        char? quote = null;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (quote is null)
            {
                if (c is '"' or '\'') quote = c;
                else sb.Append(c);
            }
            else if (c == '\\') i++;
            else if (c == quote) quote = null;
        }

        return sb.ToString();
    }
}

public class FigureParserTests
{
    [Fact]
    public void ParseFigureProbe_PrefersPng_AndAcceptsWarningsOnly()
    {
        var support = DxlResultParser.ParseFigureProbe(
            "P\tOLE_PNG\t\nP\tOLE_BMP\t\nP\tPICTURE\t-W- DXL: <Line:9> unused variable\nOK\n");

        Assert.Equal(OleFigureApi.ExportPicturePng, support.Ole);
        Assert.True(support.Pictures);
        Assert.Equal("", support.Details);
    }

    [Fact]
    public void ParseFigureProbe_FallsBackToBitmap_AndKeepsCompileErrors()
    {
        var support = DxlResultParser.ParseFigureProbe(
            "P\tOLE_PNG\t-E- DXL: <Line:31> undeclared variable (formatPNG)\nP\tOLE_BMP\t\nP\tPICTURE\t-E- DXL: <Line:30> incorrect arguments for function (exportPicture)\nOK\n");

        Assert.Equal(OleFigureApi.OleSaveBitmap, support.Ole);
        Assert.False(support.Pictures);
        Assert.True(support.Any);
        Assert.Contains("formatPNG", support.Details);
        Assert.Contains("exportPicture", support.Details);
    }

    [Fact]
    public void ParseFigureProbe_NothingCompiles_MeansNotSupported()
    {
        var support = DxlResultParser.ParseFigureProbe(
            "P\tOLE_PNG\t-E- a\nP\tOLE_BMP\t-E- b\nP\tPICTURE\t-E- c\nOK\n");

        Assert.False(support.Any);
    }

    [Fact]
    public void ParseFigures_ReadsFiguresAndFailures()
    {
        var export = DxlResultParser.ParseFigures(
            "F\t12\t1\tole\t12_1.png\nF\t15\t0\tpicture\t15_picture.bmp\nW\tFIGURE_FAILED\t14: no picture data\nOK\n");

        Assert.Equal([new DoorsFigure(12, 1, "ole", "12_1.png"), new DoorsFigure(15, 0, "picture", "15_picture.bmp")], export.Figures);
        Assert.Equal("A figure in object 14: no picture data could not be saved.", Assert.Single(export.Warnings));
    }
}

public class DxlDoorsClientFigureTests
{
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

    [Fact]
    public async Task ExportFigures_ProbesOnce_ThenUsesTheSupportedVariant()
    {
        var executor = new ScriptedExecutor(
            "OK\nS\tu\tdb\t9.7\n",
            "P\tOLE_PNG\t-E- undeclared (formatPNG)\nP\tOLE_BMP\t\nP\tPICTURE\t-E- x\nOK\n",
            "F\t3\t1\tole\t3_1.bmp\nOK\n",
            "OK\n");
        using var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();

        var first = await client.ExportFiguresAsync("/P/A", @"C:\out\A");
        var second = await client.ExportFiguresAsync("/P/B", @"C:\out\B");

        Assert.Equal(4, executor.Scripts.Count); // connect, probe, A, B: the probe ran once
        Assert.Contains("checkDXL", executor.Scripts[1]);
        Assert.Contains("oleSaveBitmap", executor.Scripts[2]);
        Assert.DoesNotContain("getPictName", executor.Scripts[2]);
        Assert.Equal("3_1.bmp", Assert.Single(first.Figures).FileName);
        Assert.Empty(second.Figures);
    }

    [Fact]
    public async Task ExportFigures_WhenNothingCompiles_ThrowsFiguresNotSupportedWithDoorsMessages()
    {
        var executor = new ScriptedExecutor(
            "OK\nS\tu\tdb\t9.7\n",
            "P\tOLE_PNG\t-E- undeclared (formatPNG)\nP\tOLE_BMP\t-E- undeclared (oleSaveBitmap)\nP\tPICTURE\t-E- undeclared (getPictName)\nOK\n");
        using var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ExportFiguresAsync("/P/A", @"C:\out\A"));

        Assert.Equal(DoorsErrorKind.FiguresNotSupported, ex.Kind);
        Assert.Contains("oleSaveBitmap", ex.Message);
        Assert.Equal(2, executor.Scripts.Count); // no export script was sent
    }
}

public sealed class FigureExportOptionsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("doors-figures-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void ForJsonFile_CreatesMarkedFolderNextToJson()
    {
        var options = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "export.json"));

        Assert.Equal("export_figures", options.RelativeRoot);
        Assert.True(File.Exists(Path.Combine(_dir, "export_figures", FigureExportOptions.MarkerFileName)));
    }

    [Fact]
    public void ForJsonFile_ReplacesItsOwnEarlierFolder()
    {
        var first = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "export.json"));
        File.WriteAllText(Path.Combine(first.RootDirectory, "old.png"), "x");

        var second = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "export.json"));

        Assert.Equal(first.RootDirectory, second.RootDirectory);
        Assert.False(File.Exists(Path.Combine(second.RootDirectory, "old.png")));
    }

    [Fact]
    public void ForJsonFile_LeavesForeignFolderAlone()
    {
        var foreign = Directory.CreateDirectory(Path.Combine(_dir, "export_figures")).FullName;
        File.WriteAllText(Path.Combine(foreign, "mine.txt"), "keep me");

        var options = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "export.json"));
        options.DeleteFolder();

        Assert.Equal("export_figures (2)", options.RelativeRoot);
        Assert.True(File.Exists(Path.Combine(foreign, "mine.txt")));
        Assert.False(Directory.Exists(options.RootDirectory));
    }
}

public sealed class ModuleFigureExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("doors-export-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DoorsItem Formal(string path) =>
        new(DoorsItemType.Formal, path[(path.LastIndexOf('/') + 1)..], path, "id", "");

    private static DoorsModuleContent Content(string path, params int[] objects) => new(
        path[(path.LastIndexOf('/') + 1)..], path, "", [],
        objects.Select(n => new DoorsObject(n, $"R-{n}", 1, null, "", $"text {n}", "a", "1", "b", "2",
            new Dictionary<string, string>())).ToList(),
        []);

    /// <summary>Fake DOORS: writes the files it reports, except those listed as missing.</summary>
    private sealed class FigureClient : IDoorsClient
    {
        public Func<string, string, DoorsFigureExport>? Figures { get; init; }
        public Exception? FigureError { get; init; }
        public int FigureCalls { get; private set; }
        public bool IsConnected => true;

        public Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DoorsSessionInfo("u", "db", "9.7"));

        public Task<DoorsListing> ListItemsAsync(string rootPath, bool recursive, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DoorsModuleContent> ReadModuleAsync(string moduleFullName, CancellationToken cancellationToken = default) =>
            Task.FromResult(Content(moduleFullName, 1, 2, 3));

        public Task<DoorsFigureExport> ExportFiguresAsync(string moduleFullName, string directory, CancellationToken cancellationToken = default)
        {
            FigureCalls++;
            if (FigureError is not null) throw FigureError;
            return Task.FromResult(Figures!(moduleFullName, directory));
        }

        public Task<DoorsModuleLinks> ReadLinksAsync(string moduleFullName, bool openLinkedModules, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DoorsBaselineList> ListBaselinesAsync(string moduleFullName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DoorsModuleContent> ReadBaselineAsync(string moduleFullName, DoorsBaseline baseline, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }

    private static DoorsFigureExport Write(string directory, params (int Obj, string File)[] figures)
    {
        foreach (var (_, file) in figures) File.WriteAllBytes(Path.Combine(directory, file), [1, 2, 3]);
        return new DoorsFigureExport(figures.Select(f => new DoorsFigure(f.Obj, 1, "ole", f.File)).ToList(), []);
    }

    [Fact]
    public async Task Figures_AreLinkedToTheirObjectsInTheJson()
    {
        var options = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "out.json"));
        var client = new FigureClient { Figures = (_, dir) => Write(dir, (2, "2_1.png"), (2, "2_2.png"), (3, "3_1.png")) };

        var results = await ModuleJsonExporter.ReadModulesAsync(client, [Formal("/P/Software Requirements")], figures: options);
        var json = ModuleJsonExporter.ToJson(results, null, DateTimeOffset.UnixEpoch, options.RelativeRoot);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("out_figures", doc.RootElement.GetProperty("figuresFolder").GetString());
        var objects = doc.RootElement.GetProperty("modules")[0].GetProperty("objects");
        Assert.False(objects[0].TryGetProperty("figures", out _));
        var figures = objects[1].GetProperty("figures");
        Assert.Equal(2, figures.GetArrayLength());
        Assert.Equal("out_figures/Software Requirements/2_1.png", figures[0].GetProperty("file").GetString());
        Assert.Equal("ole", figures[0].GetProperty("kind").GetString());
        Assert.True(File.Exists(Path.Combine(_dir, "out_figures", "Software Requirements", "3_1.png")));
    }

    [Fact]
    public async Task MissingFiles_AreWarnedAbout_NotLinked()
    {
        var options = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "out.json"));
        var client = new FigureClient
        {
            Figures = (_, dir) => new DoorsFigureExport(
                [new DoorsFigure(1, 1, "ole", "1_1.png")], // reported, but never written
                ["A figure in object 2: boom could not be saved."]),
        };

        var result = Assert.Single(await ModuleJsonExporter.ReadModulesAsync(client, [Formal("/P/A")], figures: options));

        Assert.Empty(result.Figures);
        Assert.Equal(2, result.FigureWarnings.Count);
        Assert.Contains(result.FigureWarnings, w => w.Contains("missing or empty"));
        Assert.False(Directory.Exists(Path.Combine(options.RootDirectory, "A"))); // empty module folder removed
    }

    [Fact]
    public async Task BitmapFigures_AreConverted()
    {
        var converted = new List<string>();
        var options = new FigureExportOptions(Path.Combine(_dir, "figs"), "figs", bmp =>
        {
            converted.Add(Path.GetFileName(bmp));
            var png = Path.ChangeExtension(bmp, ".png");
            File.Move(bmp, png);
            return png;
        });
        var client = new FigureClient { Figures = (_, dir) => Write(dir, (1, "1_1.bmp"), (2, "2_1.png")) };

        var result = Assert.Single(await ModuleJsonExporter.ReadModulesAsync(client, [Formal("/P/A")], figures: options));

        Assert.Equal(["1_1.bmp"], converted);
        Assert.Equal(["figs/A/1_1.png", "figs/A/2_1.png"], result.Figures.Select(f => f.Path));
    }

    [Fact]
    public async Task UnsupportedFigures_AreReportedOnce_AndTextStillExported()
    {
        var options = FigureExportOptions.ForJsonFile(Path.Combine(_dir, "out.json"));
        var client = new FigureClient { FigureError = new DoorsException(DoorsErrorKind.FiguresNotSupported, "no DXL") };

        var results = await ModuleJsonExporter.ReadModulesAsync(client, [Formal("/P/A"), Formal("/P/B")], figures: options);

        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Equal(1, client.FigureCalls);
        Assert.Contains("no DXL", Assert.Single(results[0].FigureWarnings));
        Assert.Empty(results[1].FigureWarnings);
    }

    [Fact]
    public async Task ModulesWithTheSameName_GetSeparateFolders()
    {
        var options = new FigureExportOptions(Path.Combine(_dir, "figs"), "figs");
        var client = new FigureClient { Figures = (_, dir) => Write(dir, (1, "1_1.png")) };

        var results = await ModuleJsonExporter.ReadModulesAsync(client, [Formal("/X/Reqs"), Formal("/Y/Reqs")], figures: options);

        Assert.Equal("figs/Reqs/1_1.png", Assert.Single(results[0].Figures).Path);
        Assert.Equal("figs/Reqs (2)/1_1.png", Assert.Single(results[1].Figures).Path);
    }

    [Fact]
    public async Task DemoClient_WritesPngFigures()
    {
        using var client = new DemoDoorsClient();
        await client.ConnectAsync();

        var export = await client.ExportFiguresAsync("/Vehicle Project/01 Requirements/Software Requirements", _dir);

        Assert.Equal(3, export.Figures.Count);
        var bytes = File.ReadAllBytes(Path.Combine(_dir, export.Figures[0].FileName));
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, bytes[..4]);
    }
}
