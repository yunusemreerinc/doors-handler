using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core.Tests;

public sealed class WritingTests : IDisposable
{
    private const string Syrs = "/Vehicle Project/01 Requirements/System Requirements";
    private static readonly DateTimeOffset At = new(2026, 12, 22, 10, 30, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("dh-write-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---- Scripts ----

    /// <summary>What dhDec does in DXL.</summary>
    private static string Decode(string s)
    {
        var sb = new StringBuilder();
        for (var k = 0; k < s.Length;)
        {
            if (s[k] == '~')
            {
                var v = 0;
                for (var j = 1; j <= 4; j++)
                {
                    int d = s[k + j];
                    v = v * 16 + (d <= 57 ? d - 48 : d - 87);
                }

                sb.Append((char)v);
                k += 5;
            }
            else
            {
                sb.Append(s[k++]);
            }
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain ~ tilde ~00e9")]
    [InlineData(WriteTest.SampleText)]
    [InlineData("\r\n\u007f\u0001\uFFFD")]
    public void Encode_IsPrintableAscii_AndDecodesToTheSameText(string text)
    {
        var literal = WriteScripts.Encode(text);

        Assert.All(literal, c => Assert.InRange(c, ' ', '~'));
        var inner = literal[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        Assert.Equal(text, Decode(inner));
    }

    [Fact]
    public void Apply_ChecksEverythingBeforeTheFirstChange_AndSavesOnlyWithoutFailure()
    {
        var script = WriteScripts.ApplyChanges("/P/SRS", [new(7, "Object Text", "old", "new")], WriteScripts.EditVariants[0].Code);

        Assert.Contains("dhChange(7, \"Object Text\", \"old\", \"new\", 0)", script);
        var main = script[script.IndexOf("noError()\nModule dhPrevious", StringComparison.Ordinal)..];
        var open = main.IndexOf("if (!null dhRef && !dhWasOpen) {", StringComparison.Ordinal);
        var edit = main.IndexOf("edit(dhModPath, false, true, true)", StringComparison.Ordinal);
        var check = main.IndexOf("dhCheckAll(true)", StringComparison.Ordinal);
        var apply = main.IndexOf("dhApplyAll()", StringComparison.Ordinal);
        var guard = main.IndexOf("if (dhFailure == \"\") {", StringComparison.Ordinal);
        var save = main.IndexOf("save(dhMod)", StringComparison.Ordinal);
        Assert.True(open >= 0 && open < edit && edit < check && check < apply && apply < guard && guard < save);
        Assert.Equal(save, main.LastIndexOf("save(dhMod)", StringComparison.Ordinal));
        Assert.DoesNotContain("save(", WriteScripts.CheckChanges("/P/SRS", [new(7, "Object Text", "old", "new")]));
    }

    [Fact]
    public void Scripts_RejectMoreChangesThanFit() =>
        Assert.Throws<ArgumentException>(() => WriteScripts.CheckChanges("/P",
            Enumerable.Range(1, WriteScripts.MaxChanges + 1).Select(i => new ValueChange(i, "A", "", "x")).ToList()));

    // ---- Client ----

    private sealed class Executor(params object[] responses) : IDxlExecutor
    {
        private readonly Queue<object> _responses = new(responses);
        public List<string> Scripts { get; } = [];

        public Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default)
        {
            Scripts.Add(dxl);
            return _responses.Dequeue() is var r && r is Exception ex ? Task.FromException<string>(ex) : Task.FromResult((string)r);
        }

        public void Dispose() { }
    }

    private const string SessionReply = "OK\nS\tjdoe\tProd\t9.7.2\n";
    private const string ProbeReply = "P\tWRITE_CHECK\t\nP\tWRITE_CREATE\t\nP\tWRITE_EDIT4\t-E- DXL: <Line:1> incorrect arguments\nP\tWRITE_EDIT3\t\nP\tWRITE_EDIT2\t\nOK\n";
    private static readonly ValueChange[] Two = [new(7, "Object Text", "a", "b"), new(8, "Priority", "Low", "High")];

    private static async Task<(DxlDoorsClient Client, Executor Executor)> Connected(params object[] responses)
    {
        var executor = new Executor([SessionReply, .. responses]);
        var client = new DxlDoorsClient(executor);
        await client.ConnectAsync();
        return (client, executor);
    }

    [Fact]
    public async Task Apply_UsesTheCompilingEditVariant_WithoutRunLimit_AndProbesOnce()
    {
        const string saved = "C\t0\tREADY\ttext\nC\t1\tREADY\tenum\nR\t0\tb\nR\t1\tHigh\nT\tSAVED\t\nOK\n";
        var (client, executor) = await Connected(ProbeReply, saved, saved);
        client.ExecutionCycleLimit = 1000;

        var result = await client.ApplyChangesAsync("/P/SRS", Two);
        await client.ApplyChangesAsync("/P/SRS", Two);

        Assert.Equal(WriteOutcome.Saved, result.Outcome);
        Assert.Equal(["b", "High"], result.StoredValues);
        Assert.Equal([AttributeKind.Text, AttributeKind.Enumeration], result.Checks.Select(c => c.Kind));
        Assert.Equal(4, executor.Scripts.Count);
        Assert.StartsWith("pragma runLim, 1000\n", executor.Scripts[1]);
        Assert.StartsWith("pragma runLim, 0\n", executor.Scripts[2]);
        Assert.Contains("dhMod = edit(dhModPath, false, true)\n", executor.Scripts[2]);
    }

    [Fact]
    public async Task Apply_NeverRuns_WhenTheScriptsDontCompile()
    {
        var (client, executor) = await Connected("P\tWRITE_CHECK\t-E- unknown: attributeValue\nP\tWRITE_CREATE\t\nP\tWRITE_EDIT4\t\nOK\n");

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ApplyChangesAsync("/P/SRS", Two));

        Assert.Equal(DoorsErrorKind.WritingNotSupported, ex.Kind);
        Assert.Contains("attributeValue", ex.Message);
        Assert.Equal(2, executor.Scripts.Count);
    }

    [Theory]
    [InlineData("C\t0\tREADY\ttext\nR\t0\tb\n")] // stopped halfway
    [InlineData("")]
    [InlineData("C\t0\tREADY\ttext\nR\t0\tb\nT\tSAVED\t\nOK\n")] // one of two values reported
    public async Task Apply_IncompleteAnswer_IsUnconfirmed(string reply)
    {
        var (client, _) = await Connected(ProbeReply, reply);

        var ex = await Assert.ThrowsAsync<DoorsException>(() => client.ApplyChangesAsync("/P/SRS", Two));

        Assert.Equal(DoorsErrorKind.WriteUnconfirmed, ex.Kind);
    }

    [Fact]
    public async Task Apply_LostConnection_IsUnconfirmed_ButOpenModuleAndBusyAreNot()
    {
        var (client, _) = await Connected(ProbeReply,
            "ERR\tMODULE_OPEN\t/P/SRS\t\n",
            new DoorsException(DoorsErrorKind.Busy, "busy"),
            new DoorsException(DoorsErrorKind.ConnectionLost, "gone"));

        var open = await Assert.ThrowsAsync<DoorsException>(() => client.ApplyChangesAsync("/P/SRS", Two));
        var busy = await Assert.ThrowsAsync<DoorsException>(() => client.ApplyChangesAsync("/P/SRS", Two));
        var lost = await Assert.ThrowsAsync<DoorsException>(() => client.ApplyChangesAsync("/P/SRS", Two));

        Assert.Equal(DoorsErrorKind.ModuleNotAccessible, open.Kind);
        Assert.Contains("is open in DOORS", open.Message);
        Assert.Equal(DoorsErrorKind.Busy, busy.Kind);
        Assert.Equal(DoorsErrorKind.WriteUnconfirmed, lost.Kind);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public void Checks_DoorsDidNotReport_AreNotReady()
    {
        var check = DxlResultParser.ParseChangeChecks("K\tLOCKED\nC\t1\tREADY\ttext\nOK\n", "/P/SRS", 2);

        Assert.True(check.IsLocked);
        Assert.False(check.IsOpen);
        Assert.Equal([ChangeCheckCode.Unknown, ChangeCheckCode.Ready], check.Checks.Select(c => c.Code));
    }

    // ---- Workbook ----

    private static async Task<(DemoDoorsClient Client, DoorsSessionInfo Session)> Demo()
    {
        var client = new DemoDoorsClient();
        return (client, await client.ConnectAsync());
    }

    private async Task<string> ExportAsync(DemoDoorsClient client, DoorsSessionInfo session, string module = Syrs, string file = "out.xlsx")
    {
        var path = Path.Combine(_dir, file);
        var content = await client.ReadModuleAsync(module);
        var item = new DoorsItem(DoorsItemType.Formal, content.Name, content.FullName, "1", "");
        Assert.Empty(ModuleExcelExporter.Write(path, [new ModuleExportResult(item, content, null)], session, At));
        return path;
    }

    /// <summary>Changes cells the way Excel saves them: shared strings, references and new cells.</summary>
    private static void Edit(string path, string sheetName, Action<Sheet, SheetData, Func<string, Cell>, WorkbookPart> edit)
    {
        using var doc = SpreadsheetDocument.Open(path, true);
        var workbook = doc.WorkbookPart!;
        var sheet = workbook.Workbook!.Descendants<Sheet>().Single(s => s.Name == sheetName);
        var part = (WorksheetPart)workbook.GetPartById(sheet.Id!);
        var data = part.Worksheet!.GetFirstChild<SheetData>()!;
        var strings = workbook.SharedStringTablePart ?? workbook.AddNewPart<SharedStringTablePart>();
        strings.SharedStringTable ??= new SharedStringTable();
        Cell Shared(string text)
        {
            strings.SharedStringTable.AppendChild(new SharedStringItem(
                new Run(new RunProperties(new Bold()), new Text(text[..(text.Length / 2)]) { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new Text(text[(text.Length / 2)..]) { Space = SpaceProcessingModeValues.Preserve })));
            return new Cell(new CellValue((strings.SharedStringTable.Count() - 1).ToString(CultureInfo.InvariantCulture))) { DataType = CellValues.SharedString };
        }

        edit(sheet, data, Shared, workbook);
        strings.SharedStringTable.Save();
        part.Worksheet.Save();
        workbook.Workbook.Save();
    }

    // Columns: 4 = heading, 5 = text, 10 = Priority, 11 = Status, 12 = Verification Method.
    private static void Set(SheetData data, int absNo, int column, Cell cell)
    {
        var row = data.Elements<Row>().Skip(1).Single(r => r.Elements<Cell>().First().CellValue!.Text == absNo.ToString(CultureInfo.InvariantCulture));
        row.ReplaceChild(cell, row.Elements<Cell>().ElementAt(column));
    }

    [Fact]
    public async Task UneditedExport_HasNoEdits_AndIsAValidWorkbook()
    {
        var (client, session) = await Demo();
        var path = await ExportAsync(client, session);

        var workbook = UpdateWorkbook.Read(path);

        Assert.Equal("Demo Database", workbook.DatabaseName);
        Assert.Equal(At, workbook.ExportedAt);
        Assert.Equal(Syrs, Assert.Single(workbook.Modules).FullName);
        Assert.Empty(workbook.Modules[0].Edits);
        Assert.Empty(workbook.Notes);
        using var doc = SpreadsheetDocument.Open(path, false);
        Assert.Empty(new OpenXmlValidator(FileFormatVersions.Office2019).Validate(doc));
    }

    [Fact]
    public void AwkwardValues_AreNotMistakenForEdits()
    {
        var path = Path.Combine(_dir, "awkward.xlsx");
        string[] texts = ["a\r\nb\rc", " leading and trailing ", "\u0001 _x0041_ _x005F_", "tab\tend", "", "=1+1", "1.0", new string('x', 40_000), "İğ ≥ 😀"];
        var objects = texts.Select((t, i) => new DoorsObject(i + 1, $"R-{i + 1}", 1, null, t.Length > 100 ? "" : t, t, "u", "d", "u", "d",
            new Dictionary<string, string> { ["Note"] = t })).ToList();
        var content = new DoorsModuleContent("Odd / name?", "/P/Odd", "", [new("Note", "Text")], objects, []);
        ModuleExcelExporter.Write(path, [new ModuleExportResult(new DoorsItem(DoorsItemType.Formal, "Odd", "/P/Odd", "1", ""), content, null)], new("u", "db", "9.7"), At);

        var workbook = UpdateWorkbook.Read(path);

        Assert.Empty(workbook.Modules.Single().Edits);
        Assert.Contains("2 value(s) that were too long", Assert.Single(workbook.Notes));
    }

    [Fact]
    public async Task Edits_AreFoundByObjectAndColumnTitle_WhateverTheOrder()
    {
        var (client, session) = await Demo();
        var path = await ExportAsync(client, session);
        Edit(path, "System Requirements", (_, data, shared, _) =>
        {
            Set(data, 4, 5, shared("New text\nin two lines"));
            Set(data, 5, 10, shared("Low"));
            Set(data, 9, 5, new Cell());
            // Sorted differently, and the Level column (index 2) deleted.
            var rows = data.Elements<Row>().ToList();
            foreach (var r in rows) r.Elements<Cell>().ElementAt(2).Remove();
            foreach (var r in rows.Skip(1)) r.Remove();
            foreach (var r in rows.Skip(1).Reverse()) { r.RowIndex = null; data.AppendChild(r); }
        });

        var edits = UpdateWorkbook.Read(path).Modules.Single().Edits.OrderBy(e => e.AbsoluteNumber).ToList();

        Assert.Equal([(4, "Object Text", "New text\nin two lines"), (5, "Priority", "Low"), (9, "Object Text", "")],
            edits.Select(e => (e.AbsoluteNumber, e.Attribute, e.NewValue)));
        Assert.All(edits, e => Assert.Null(e.Problem));
    }

    [Fact]
    public async Task DatesErrorsNewRowsAndDuplicates_AreReported()
    {
        var (client, session) = await Demo();
        var path = await ExportAsync(client, session);
        Edit(path, "System Requirements", (_, data, shared, workbook) =>
        {
            var formats = workbook.WorkbookStylesPart!.Stylesheet!.CellFormats!;
            formats.AppendChild(new CellFormat { NumberFormatId = 14U, ApplyNumberFormat = true });
            Set(data, 4, 11, new Cell(new CellValue("45992")) { StyleIndex = (uint)formats.Count() - 1 });
            Set(data, 5, 5, new Cell(new CellValue("#REF!")) { DataType = CellValues.Error });
            Set(data, 7, 4, new Cell(new CellValue("0.10000000000000001")));
            data.AppendChild((Row)data.Elements<Row>().ElementAt(3).CloneNode(true)); // object 3 again
            data.AppendChild(new Row(new Cell(), new Cell(), new Cell(), new Cell(), new Cell(), shared("A new requirement")));
            Set2(data, shared);
        });

        static void Set2(SheetData data, Func<string, Cell> shared)
        {
            var row = data.Elements<Row>().ElementAt(3);
            row.ReplaceChild(shared("Edited in one of two rows"), row.Elements<Cell>().ElementAt(5));
        }

        var workbook = UpdateWorkbook.Read(path);

        var edits = workbook.Modules.Single().Edits;
        Assert.Contains("date", edits.Single(e => e.AbsoluteNumber == 4).Problem);
        Assert.Contains("#REF!", edits.Single(e => e.AbsoluteNumber == 5).Problem);
        Assert.Equal("0.1", edits.Single(e => e.AbsoluteNumber == 7).NewValue);
        Assert.DoesNotContain(edits, e => e.AbsoluteNumber == 3);
        Assert.Contains(workbook.Notes, n => n.Contains("more than one row for object(s) 3"));
        Assert.Contains(workbook.Notes, n => n.Contains("1 row(s) that were not exported"));
    }

    [Fact]
    public async Task OtherFiles_AreRefusedWithAReason()
    {
        var text = Path.Combine(_dir, "text.xlsx");
        await File.WriteAllTextAsync(text, "not a workbook");
        Assert.Contains("not a readable", Assert.Throws<UpdateWorkbookException>(() => UpdateWorkbook.Read(text)).Message);

        var foreign = Path.Combine(_dir, "foreign.xlsx");
        using (var w = new SpreadsheetWriter(foreign)) w.AddSheet("Sheet1", ["Absolute Number"], []);
        Assert.Contains("no record of the exported values", Assert.Throws<UpdateWorkbookException>(() => UpdateWorkbook.Read(foreign)).Message);

        var (client, session) = await Demo();
        var renamed = await ExportAsync(client, session);
        Edit(renamed, "System Requirements", (sheet, _, _, _) => sheet.Name = "Mine");
        var workbook = UpdateWorkbook.Read(renamed);
        Assert.Empty(workbook.Modules);
        Assert.Contains("renamed or removed", Assert.Single(workbook.Notes));

        var other = await ExportAsync(client, session with { DatabaseName = "Production" }, file: "other.xlsx");
        var ex = await Assert.ThrowsAsync<UpdateWorkbookException>(() => ModuleUpdater.PlanAsync(client, client, UpdateWorkbook.Read(other), session));
        Assert.Contains("'Production'", ex.Message);
    }

    // ---- Plan and apply ----

    [Fact]
    public async Task Plan_ComparesEditsWithDoors_AndApplyWritesOnlyTheChosenOnes()
    {
        var (client, session) = await Demo();
        var path = await ExportAsync(client, session);
        Edit(path, "System Requirements", (_, data, shared, _) =>
        {
            Set(data, 4, 5, shared("Replaced text"));                 // plain text
            Set(data, 3, 5, shared("Formatted before"));              // formatted text
            Set(data, 2, 5, shared("Had a figure"));                  // OLE
            Set(data, 5, 10, shared("Urgent"));                       // not in the list of values
            Set(data, 9, 5, shared("Mine"));                          // changed in DOORS too
            Set(data, 10, 10, shared("Low"));                         // same change made in DOORS
            Set(data, 13, 5, shared("Smile 😀"));
        });
        var before = await client.ReadModuleAsync(Syrs);
        DoorsObject Get(DoorsModuleContent c, int n) => c.Objects.Single(o => o.AbsoluteNumber == n);
        await client.ApplyChangesAsync(Syrs,
        [
            new(9, "Object Text", Get(before, 9).Text, "Theirs"),
            new(10, "Priority", Get(before, 10).Attributes["Priority"], "Low"),
            new(8, "Status", Get(before, 8).Attributes["Status"], "Rejected"), // not edited in Excel: must survive
        ]);

        var plan = await ModuleUpdater.PlanAsync(client, client, UpdateWorkbook.Read(path), session);

        UpdateItem Item(int n) => plan.Items.Single(i => i.AbsoluteNumber == n);
        Assert.Equal(UpdateStatus.Ready, Item(4).Status);
        Assert.Equal(UpdateStatus.NeedsConfirmation, Item(3).Status);
        Assert.Equal(UpdateStatus.Blocked, Item(2).Status);
        Assert.Contains("embedded picture", Item(2).Explanation);
        Assert.Equal(UpdateStatus.Blocked, Item(5).Status);
        Assert.Equal(UpdateStatus.Conflict, Item(9).Status);
        Assert.Equal("Theirs", Item(9).CurrentValue);
        Assert.Equal(UpdateStatus.Unchanged, Item(10).Status);
        Assert.Contains("emoji", Item(13).Explanation);
        Assert.Equal(7, plan.Items.Count);

        var chosen = plan.Items.Where(i => i.CanWrite).ToList();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ModuleUpdater.ApplyAsync(client, client, session, [], chosen));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ModuleUpdater.ApplyAsync(client, client, session,
            [ModuleUpdater.TargetKey(session with { DatabaseName = "Test" })], chosen));
        await Assert.ThrowsAsync<ArgumentException>(() => ModuleUpdater.ApplyAsync(client, client, session, [ModuleUpdater.TargetKey(session)], [Item(9)]));

        var results = await ModuleUpdater.ApplyAsync(client, client, session, [ModuleUpdater.TargetKey(session)], chosen);

        Assert.All(results, r => Assert.Equal(UpdateOutcome.Written, r.Outcome));
        var after = await client.ReadModuleAsync(Syrs);
        Assert.Equal("Replaced text", Get(after, 4).Text);
        Assert.Equal("Formatted before", Get(after, 3).Text);
        Assert.Equal("Theirs", Get(after, 9).Text);
        Assert.Equal("Rejected", Get(after, 8).Attributes["Status"]);
        Assert.Equal(Get(before, 5).Attributes["Priority"], Get(after, 5).Attributes["Priority"]);
    }

    /// <summary>The demo client with hooks on the write side.</summary>
    private sealed class HookedWriter(DemoDoorsClient demo) : IDoorsWriter
    {
        public Func<string, IReadOnlyList<ValueChange>, Task<ModuleWriteResult>>? OnApply { get; init; }
        public Func<ModuleChangeCheck, ModuleChangeCheck>? OnCheck { get; init; }
        public WriteApiSupport? Support { get; init; }
        public List<int> Batches { get; } = [];

        public Task<WriteApiSupport> CheckWriteSupportAsync(CancellationToken ct = default) =>
            Support is null ? demo.CheckWriteSupportAsync(ct) : Task.FromResult(Support);

        public Task<string> CreateTestModuleAsync(string folder, string name, CancellationToken ct = default) => demo.CreateTestModuleAsync(folder, name, ct);

        public async Task<ModuleChangeCheck> CheckChangesAsync(string module, IReadOnlyList<ValueChange> changes, CancellationToken ct = default)
        {
            var check = await demo.CheckChangesAsync(module, changes, ct);
            return OnCheck?.Invoke(check) ?? check;
        }

        public Task<ModuleWriteResult> ApplyChangesAsync(string module, IReadOnlyList<ValueChange> changes)
        {
            Batches.Add(changes.Count);
            return OnApply?.Invoke(module, changes) ?? demo.ApplyChangesAsync(module, changes);
        }
    }

    private static UpdateItem Ready(string module, int n, string attribute, string current, string value) =>
        new(module, n, $"X-{n}", attribute, current, value, UpdateStatus.Ready, "");

    [Fact]
    public async Task Apply_StopsWhenAnOutcomeIsUnknown_ButGoesOnAfterARefusedModule()
    {
        var (demo, session) = await Demo();
        const string srs = "/Vehicle Project/01 Requirements/Software Requirements";
        const string hrs = "/Vehicle Project/01 Requirements/Hardware Requirements";
        var writer = new HookedWriter(demo)
        {
            OnApply = (module, changes) => module switch
            {
                Syrs => throw new DoorsException(DoorsErrorKind.ModuleNotAccessible, "is open in DOORS"),
                srs => throw new DoorsException(DoorsErrorKind.WriteUnconfirmed, "no answer"),
                _ => throw new InvalidOperationException("must not be reached"),
            },
        };

        var results = await ModuleUpdater.ApplyAsync(demo, writer, session, [ModuleUpdater.TargetKey(session)],
            [Ready(Syrs, 5, "Priority", "High", "Low"), Ready(srs, 5, "Priority", "High", "Low"), Ready(hrs, 5, "Priority", "High", "Low")]);

        Assert.Equal([UpdateOutcome.NotWritten, UpdateOutcome.Unconfirmed, UpdateOutcome.NotWritten], results.Select(r => r.Outcome));
        Assert.Equal(2, writer.Batches.Count);
    }

    [Fact]
    public async Task Apply_ReportsSavedValuesThatReadBackDifferently()
    {
        var (demo, session) = await Demo();
        var writer = new HookedWriter(demo)
        {
            OnApply = (_, changes) => Task.FromResult(new ModuleWriteResult(WriteOutcome.Saved,
                changes.Select(_ => new ChangeCheck(ChangeCheckCode.Ready, AttributeKind.Enumeration)).ToList(), changes.Select(c => c.NewValue).ToList(), "")),
        };

        var results = await ModuleUpdater.ApplyAsync(demo, writer, session, [ModuleUpdater.TargetKey(session)], [Ready(Syrs, 5, "Priority", "High", "Low")]);

        Assert.Equal(UpdateOutcome.Unconfirmed, Assert.Single(results).Outcome);
    }

    [Fact]
    public async Task Apply_SplitsLargeUpdates_AndSkipsTheRestOfAModuleAfterAFailure()
    {
        var (demo, session) = await Demo();
        var items = Enumerable.Range(1, 1100).Select(n => Ready(Syrs, n, "Priority", "", "Low")).ToList();
        var writer = new HookedWriter(demo);

        var results = await ModuleUpdater.ApplyAsync(demo, writer, session, [ModuleUpdater.TargetKey(session)], items);

        Assert.Equal([500], writer.Batches); // most objects don't exist, so the first step is refused
        Assert.Equal(1100, results.Count);
        Assert.All(results, r => Assert.Equal(UpdateOutcome.NotWritten, r.Outcome));
    }

    [Fact]
    public async Task Plan_BlocksModulesThatAreOpenInDoors()
    {
        var (demo, session) = await Demo();
        var path = await ExportAsync(demo, session);
        Edit(path, "System Requirements", (_, data, shared, _) => Set(data, 5, 10, shared("Low")));
        var writer = new HookedWriter(demo) { OnCheck = c => c with { IsOpen = true } };

        var plan = await ModuleUpdater.PlanAsync(demo, writer, UpdateWorkbook.Read(path), session);

        Assert.Equal(UpdateStatus.Blocked, Assert.Single(plan.Items).Status);
        Assert.Contains("open in DOORS", plan.Items[0].Explanation);
    }

    [Fact]
    public void Log_HasOldValuesBeforeWriting_AndResultsAfterwards()
    {
        var path = UpdateLog.PathFor(Path.Combine(_dir, "SyRS.xlsx"), new DateTime(2026, 12, 22, 9, 5, 7));
        Assert.Equal("SyRS_changes_20261222_090507.xlsx", Path.GetFileName(path));
        var item = Ready("/P/SRS", 4, "Priority", "High", "Low");
        var session = new DoorsSessionInfo("jdoe", "db", "9.7");

        UpdateLog.Write(path, [item], null, session);
        Assert.Contains("Started, not finished", Cells(path));
        UpdateLog.Write(path, [item], [new UpdateResult(item, UpdateOutcome.Written, "ok")], session);

        var cells = Cells(path);
        Assert.Contains("High", cells);
        Assert.Contains("Written", cells);

        static List<string> Cells(string p)
        {
            using var doc = SpreadsheetDocument.Open(p, false);
            return doc.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<Cell>().Select(c => c.InnerText).ToList();
        }
    }

    // ---- Write test ----

    [Fact]
    public async Task WriteTest_PassesOnAWriterThatBehaves()
    {
        var (demo, _) = await Demo();

        var report = await WriteTest.RunAsync(demo, demo, "/Templates/", "T1");

        Assert.All(report.Results, r => Assert.True(r.Status == DiagnosticStatus.Passed, $"{r.Name}: {r.Summary}\n{r.Details}"));
        Assert.True(report.Passed);
        Assert.Equal("/Templates/T1", report.ModulePath);
        Assert.Contains((await demo.ListItemsAsync("/Templates", false)).Items, i => i.Name == "T1");
    }

    [Theory]
    [InlineData("ignores the expected value", "Refuse outdated values")]
    [InlineData("loses characters", "Read back")]
    [InlineData("does not save", "Write and save")]
    [InlineData("does not compile", "Write functions")]
    public async Task WriteTest_CatchesAWriterThat(string flaw, string failingStep)
    {
        var (demo, _) = await Demo();
        var writer = new HookedWriter(demo)
        {
            Support = flaw == "does not compile" ? new WriteApiSupport(null, true, true, "-E- edit") : null,
            OnApply = async (module, changes) =>
            {
                if (flaw == "does not save" && changes.All(c => c.ExpectedValue != "someone else's value" && c.NewValue != "not a number"))
                {
                    return new ModuleWriteResult(WriteOutcome.NotSaved, changes.Select(_ => new ChangeCheck(ChangeCheckCode.Ready, AttributeKind.Text)).ToList(), [], "saving");
                }

                if (flaw == "ignores the expected value")
                {
                    var now = (await demo.ReadModuleAsync(module)).Objects.ToDictionary(o => o.AbsoluteNumber);
                    changes = changes.Select(c => c with { ExpectedValue = ModuleUpdater.Value(now[c.AbsoluteNumber], c.Attribute) ?? "" }).ToList();
                }

                if (flaw == "loses characters") changes = changes.Select(c => c with { NewValue = c.NewValue.Replace('≥', '?') }).ToList();
                return await demo.ApplyChangesAsync(module, changes);
            },
        };

        var report = await WriteTest.RunAsync(demo, writer, "/Templates", "T1");

        Assert.False(report.Passed);
        Assert.Equal(failingStep, report.Results.Single(r => r.Status == DiagnosticStatus.Failed).Name);
        Assert.DoesNotContain(report.Results.SkipWhile(r => r.Status != DiagnosticStatus.Failed).Skip(1), r => r.Status != DiagnosticStatus.Skipped);
    }

    [Fact]
    public async Task WriteTest_StopsForAMissingFolderOrWhenCancelled()
    {
        var (demo, _) = await Demo();
        Assert.False((await WriteTest.RunAsync(demo, demo, "/Nowhere", "T1")).Passed);
        var cancelled = await WriteTest.RunAsync(demo, demo, "/Templates", "T1", cancellationToken: new CancellationToken(true));
        Assert.False(cancelled.Passed);
        Assert.Null(cancelled.ModulePath);
    }
}
