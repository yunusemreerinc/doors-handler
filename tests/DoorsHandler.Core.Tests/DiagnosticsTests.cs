using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Dxl;

namespace DoorsHandler.Core.Tests;

public class DiagnosticsTests
{
    private const string Srs = "/Vehicle Project/01 Requirements/Software Requirements";
    private const string Syrs = "/Vehicle Project/01 Requirements/System Requirements";

    private sealed class FakeEnvironment : IEnvironmentInspector
    {
        public IReadOnlyList<DiagnosticResult> Inspect() =>
            [new(DiagnosticsRunner.EnvironmentArea, "This app", DiagnosticStatus.Passed, "DOORS Handler 0.06, 64-bit.", "OS: test")];
    }

    /// <summary>The demo client with hooks to change single answers.</summary>
    private sealed class HookedClient(DemoDoorsClient demo) : IDoorsClient, IDoorsDiagnostics
    {
        public Func<string, string>? Echo { get; init; }
        public Exception? ReadModuleError { get; init; }
        public Exception? BaselineError { get; init; }
        public DxlSupport? Support { get; init; }
        public Action? OnListFolder { get; init; }

        public bool IsConnected => demo.IsConnected;
        public int ExecutionCycleLimit => 1_000_000;

        public Task<DoorsSessionInfo> ConnectAsync(CancellationToken ct = default) => demo.ConnectAsync(ct);

        public Task<DoorsListing> ListItemsAsync(string rootPath, bool recursive, CancellationToken ct = default)
        {
            OnListFolder?.Invoke();
            return demo.ListItemsAsync(rootPath, recursive, ct);
        }

        public Task<DoorsModuleContent> ReadModuleAsync(string path, CancellationToken ct = default) =>
            ReadModuleError is null ? demo.ReadModuleAsync(path, ct) : Task.FromException<DoorsModuleContent>(ReadModuleError);

        public Task<DoorsFigureExport> ExportFiguresAsync(string path, string directory, CancellationToken ct = default) =>
            demo.ExportFiguresAsync(path, directory, ct);

        public Task<DoorsModuleLinks> ReadLinksAsync(string path, bool openLinked, CancellationToken ct = default) =>
            demo.ReadLinksAsync(path, openLinked, ct);

        public Task<DoorsBaselineList> ListBaselinesAsync(string path, CancellationToken ct = default) =>
            BaselineError is null ? demo.ListBaselinesAsync(path, ct) : Task.FromException<DoorsBaselineList>(BaselineError);

        public Task<DoorsModuleContent> ReadBaselineAsync(string path, DoorsBaseline baseline, CancellationToken ct = default) =>
            demo.ReadBaselineAsync(path, baseline, ct);

        public async Task<DoorsPing> PingAsync(string text, CancellationToken ct = default)
        {
            var ping = await demo.PingAsync(text, ct);
            return Echo is null ? ping : ping with { Echo = Echo(text) };
        }

        public Task<DxlSupport> CheckDxlSupportAsync(CancellationToken ct = default) =>
            Support is null ? demo.CheckDxlSupportAsync(ct) : Task.FromResult(Support);

        public void Dispose() => demo.Dispose();
    }

    private static async Task<HookedClient> Connected(Func<DemoDoorsClient, HookedClient>? make = null)
    {
        var demo = new DemoDoorsClient();
        await demo.ConnectAsync();
        return make?.Invoke(demo) ?? new HookedClient(demo);
    }

    private static DiagnosticResult Check(IReadOnlyList<DiagnosticResult> results, string name) => results.Single(r => r.Name == name);

    [Fact]
    public async Task NotConnected_RunsOnlyTheEnvironmentChecks()
    {
        var results = await DiagnosticsRunner.RunAsync(null, new FakeEnvironment(), new DiagnosticsOptions("/", null));

        Assert.Equal(DiagnosticStatus.Passed, results[0].Status);
        var doors = results.Where(r => r.Area == DiagnosticsRunner.DoorsArea).ToList();
        Assert.Equal(8, doors.Count);
        Assert.All(doors, r => Assert.Equal(DiagnosticStatus.Skipped, r.Status));
        Assert.Contains("not connected", doors[0].Summary);
    }

    [Fact]
    public async Task Demo_EveryCheckPasses_AndTheSelectedModuleIsUsed()
    {
        using var client = await Connected();
        var progress = new List<DiagnosticResult>();

        var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/Vehicle Project/01 Requirements", Syrs),
            new SynchronousProgress(progress.Add));

        Assert.All(results, r => Assert.True(r.Status == DiagnosticStatus.Passed, $"{r.Name}: {r.Status} {r.Summary}"));
        Assert.Equal(results.Count, progress.Count);
        Assert.Contains("DOORS 9.7 (demo) answered as demo on Demo Database", Check(results, "DXL round trip").Summary);
        Assert.Contains("DXL run limit: 1,000,000 cycles", Check(results, "DXL round trip").Details);
        Assert.Contains("3 Formal", Check(results, "List folder").Summary);
        Assert.Contains(Syrs, Check(results, "Read module").Summary);
        Assert.Contains("newest 2.0 RC1", Check(results, "List baselines").Summary);
        Assert.Contains("Read baseline 2.0 RC1", Check(results, "Read baseline").Summary);
        Assert.All(results, r => Assert.NotNull(r.Duration));
    }

    [Fact]
    public async Task WithoutSelection_TheFirstFormalModuleIsUsed_AndMissingBaselinesSkipReading()
    {
        using var client = await Connected();

        var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/Vehicle Project/02 Design", null));

        Assert.Contains("Software Architecture", Check(results, "Read module").Summary);
        Assert.Contains("has no baselines", Check(results, "List baselines").Summary);
        Assert.Equal(DiagnosticStatus.Skipped, Check(results, "Read baseline").Status);

        var noModule = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/Vehicle Project", null));
        Assert.Equal(DiagnosticStatus.Skipped, Check(noModule, "Read module").Status); // only folders and link modules there
        Assert.Contains("No formal module to read", Check(noModule, "Read module").Summary);
    }

    [Fact]
    public async Task ChangedCharacters_AreAWarningThatShowsTheCodes()
    {
        using var client = await Connected(d => new HookedClient(d) { Echo = t => t.Replace('ğ', '?').Replace('€', '?') });

        var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/", null));

        var encoding = Check(results, "Non-English characters");
        Assert.Equal(DiagnosticStatus.Warning, encoding.Status);
        Assert.Contains("First differing characters: ğ€", encoding.Details);
        Assert.Contains("011F", encoding.Details);
    }

    [Fact]
    public async Task AFailedCheck_DoesNotStopTheOthers_ButALostConnectionDoes()
    {
        using (var client = await Connected(d => new HookedClient(d) { BaselineError = new DoorsException(DoorsErrorKind.ScriptFailed, "boom") }))
        {
            var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/Vehicle Project/01 Requirements", Syrs));
            var failed = Check(results, "List baselines");
            Assert.Equal(DiagnosticStatus.Failed, failed.Status);
            Assert.Contains("ScriptFailed", failed.Details);
            Assert.Equal(DiagnosticStatus.Passed, Check(results, "Read links").Status);
        }

        using var lost = await Connected(d => new HookedClient(d) { ReadModuleError = new DoorsException(DoorsErrorKind.ConnectionLost, "gone") });
        var after = await DiagnosticsRunner.RunAsync(lost, null, new DiagnosticsOptions("/Vehicle Project/01 Requirements", Syrs));
        Assert.Equal(DiagnosticStatus.Failed, Check(after, "Read module").Status);
        Assert.Contains("closed or crashed", Check(after, "Read module").Summary);
        Assert.All(after.SkipWhile(r => r.Name != "Read module").Skip(1), r =>
        {
            Assert.Equal(DiagnosticStatus.Skipped, r.Status);
            Assert.Contains("connection to DOORS was lost", r.Summary);
        });
    }

    [Fact]
    public async Task Cancelling_SkipsTheRemainingChecks()
    {
        using var cts = new CancellationTokenSource();
        using var client = await Connected(d => new HookedClient(d) { OnListFolder = cts.Cancel });

        var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/", Srs), cancellationToken: cts.Token);

        Assert.Equal(DiagnosticStatus.Passed, Check(results, "DXL round trip").Status);
        Assert.Equal(DiagnosticStatus.Skipped, Check(results, "List folder").Status);
        Assert.All(results.SkipWhile(r => r.Name != "List folder"), r => Assert.Equal(DiagnosticStatus.Skipped, r.Status));
    }

    [Fact]
    public async Task MissingDxlFunctions_AreAWarningWithDoorsMessages()
    {
        var support = new DxlSupport(
            new FigureApiSupport(OleFigureApi.None, false, "OLE_PNG: -E- undeclared (exportPicture)"),
            new LinkApiSupport(LinkScripts.TargetVariants[0].Code, null, LinkScripts.NoLinkModule, false, "SOURCE_MODNAME: -E- x"));
        using var client = await Connected(d => new HookedClient(d) { Support = support });

        var results = await DiagnosticsRunner.RunAsync(client, null, new DiagnosticsOptions("/", Srs));

        var check = Check(results, "Figure and link functions");
        Assert.Equal(DiagnosticStatus.Warning, check.Status);
        Assert.Contains("figures, one link direction, some link details", check.Summary);
        Assert.Contains("incoming links: not supported", check.Details);
        Assert.Contains("-E- undeclared (exportPicture)", check.Details);
    }

    [Fact]
    public async Task Report_ListsFactsAreasAndDetails()
    {
        using var client = await Connected();
        var results = await DiagnosticsRunner.RunAsync(client, new FakeEnvironment(), new DiagnosticsOptions("/", Srs));

        var text = DiagnosticsRunner.ToText(results, [new("App version", "0.06")], new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));

        Assert.StartsWith("DOORS Handler diagnostics\r\nCreated: 2026-12-22 12:00:00 +00:00\r\nApp version: 0.06\r\nResult: 9 OK, 0 warning(s), 0 failed, 0 not run\r\n", text);
        Assert.Contains("\r\n== Environment ==\r\n[OK] This app\r\n    DOORS Handler 0.06, 64-bit.\r\n      OS: test\r\n", text);
        Assert.Contains("== DOORS ==", text);
        Assert.Contains("[OK] Read module (", text);
    }

    [Fact]
    public async Task Ping_SendsTheTextAndParsesTheAnswer()
    {
        var script = DxlScripts.Ping("Größe \"x\"");
        Assert.Contains("string dhEcho = \"Größe \\\"x\\\"\"", script);

        var (session, echo) = DxlResultParser.ParsePing("OK\nS\tu\tdb\t9.7\nE\tGr\u00f6\u00dfe \"x\"\n");
        Assert.Equal(new DoorsSessionInfo("u", "db", "9.7"), session);
        Assert.Equal("Größe \"x\"", echo);
        Assert.Throws<DoorsException>(() => DxlResultParser.ParsePing("OK\nS\tu\tdb\t9.7\n"));

        var executor = new Executor("OK\nS\tu\tdb\t9.7\n", "OK\nS\tu\tdb\t9.7\nE\tabc\n");
        using var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();
        var ping = await client.PingAsync("abc");
        Assert.Equal("abc", ping.Echo);
        Assert.StartsWith("pragma runLim", executor.Scripts[1]);
    }

    private sealed class Executor(params string[] responses) : IDxlExecutor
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

    private sealed class SynchronousProgress(Action<DiagnosticResult> report) : IProgress<DiagnosticResult>
    {
        public void Report(DiagnosticResult value) => report(value);
    }
}
