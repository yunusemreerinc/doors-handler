using System.Diagnostics;
using DoorsHandler.Core.Diagnostics;

namespace DoorsHandler.Core.Writing;

/// <summary>The result of a write test.</summary>
/// <param name="ModulePath">The test module, which stays in DOORS for the user to look at and delete; null if none was created.</param>
public sealed record WriteTestReport(IReadOnlyList<DiagnosticResult> Results, bool Passed, string? ModulePath);

/// <summary>
/// Proves on the connected DOORS that writing works, and that it refuses what it should refuse. Uses a
/// module it creates itself, and the same scripts that later change real modules.
/// </summary>
public static class WriteTest
{
    /// <summary>Text with what is most likely to go wrong: several lines, quotes, a backslash, a tab, a tilde and non-English characters.</summary>
    public const string SampleText = "Line 1: \"quoted\", C:\\path, ~5 %\nLine 2:\tğüşıöç ĞÜŞİÖÇ é ß\nLine 3: ≥ 5 µm ± 0.1 °C – Ω";

    private const string SampleHeading = "Changed heading – İğ";

    /// <summary>A name for the test module that isn't taken yet.</summary>
    public static string ModuleName(DateTime now) =>
        "DOORS Handler write test " + now.ToString("yyyyMMdd HHmmss", System.Globalization.CultureInfo.InvariantCulture);

    public static async Task<WriteTestReport> RunAsync(
        IDoorsClient client, IDoorsWriter writer, string folder, string moduleName,
        IProgress<DiagnosticResult>? progress = null, CancellationToken cancellationToken = default)
    {
        var run = new Run(client, writer, folder, moduleName);
        var results = new List<DiagnosticResult>();
        var failed = false;
        foreach (var (name, step) in run.Steps())
        {
            DiagnosticResult result;
            if (failed || cancellationToken.IsCancellationRequested)
            {
                failed = true;
                result = new DiagnosticResult("Write test", name, DiagnosticStatus.Skipped, "Not run.");
            }
            else
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    result = new DiagnosticResult("Write test", name, DiagnosticStatus.Passed, await step(cancellationToken).ConfigureAwait(false), Duration: watch.Elapsed);
                }
                catch (OperationCanceledException)
                {
                    failed = true;
                    result = new DiagnosticResult("Write test", name, DiagnosticStatus.Skipped, "Cancelled.");
                }
                catch (Exception ex)
                {
                    failed = true;
                    result = new DiagnosticResult("Write test", name, DiagnosticStatus.Failed, ex.Message, ex is StepFailed ? run.Details : ex.ToString(), watch.Elapsed);
                }
            }

            results.Add(result);
            progress?.Report(result);
        }

        return new WriteTestReport(results, !failed, run.ModulePath);
    }

    private sealed class StepFailed(string message) : Exception(message);

    private sealed class Run(IDoorsClient client, IDoorsWriter writer, string folder, string moduleName)
    {
        private DoorsModuleContent _before = null!;
        private DoorsObject _heading = null!;
        private DoorsObject _plain = null!;
        private DoorsObject _formatted = null!;

        public string? ModulePath { get; private set; }

        public string Details { get; private set; } = string.Empty;

        public IEnumerable<(string, Func<CancellationToken, Task<string>>)> Steps()
        {
            yield return ("Write functions", Support);
            yield return ("Create test module", Create);
            yield return ("Read test module", Read);
            yield return ("Check before writing", Check);
            yield return ("Refuse outdated values", RefuseOutdated);
            yield return ("Undo on invalid value", RefuseInvalid);
            yield return ("Write and save", Write);
            yield return ("Read back", ReadBack);
        }

        private async Task<string> Support(CancellationToken ct)
        {
            var support = await writer.CheckWriteSupportAsync(ct).ConfigureAwait(false);
            Details = support.Details;
            Require(support.CanWrite && support.CreateTestModule,
                "The scripts for changing values don't compile in this DOORS version. Copy the report and send it to your support team.");
            return "All scripts for changing values compile in this DOORS version.";
        }

        private async Task<string> Create(CancellationToken ct)
        {
            ModulePath = await writer.CreateTestModuleAsync(folder, moduleName, ct).ConfigureAwait(false);
            return $"Created {ModulePath}.";
        }

        private async Task<string> Read(CancellationToken ct)
        {
            _before = await client.ReadModuleAsync(ModulePath!, ct).ConfigureAwait(false);
            Details = Describe(_before);
            Require(_before.Objects.Count == 3, $"The test module should have 3 objects, but {_before.Objects.Count} were read.");
            (_heading, _plain, _formatted) = (_before.Objects[0], _before.Objects[1], _before.Objects[2]);
            Require(_heading.Heading == WriteTestModule.Heading && _plain.Text == WriteTestModule.PlainText
                && Value(_plain, WriteTestModule.TextAttribute) == WriteTestModule.PlainText
                && Value(_plain, WriteTestModule.NumberAttribute) == WriteTestModule.Number
                && Value(_plain, WriteTestModule.ChoiceAttribute) == WriteTestModule.Choice
                && _formatted.Text == WriteTestModule.FormattedText, "The test module doesn't contain what was written into it.");
            return "The test module contains what was written into it.";
        }

        private async Task<string> Check(CancellationToken ct)
        {
            var check = await writer.CheckChangesAsync(ModulePath!,
            [
                .. Changes(),
                Change(_plain, WriteTestModule.NumberAttribute, "not a number"),
                Change(_plain, WriteTestModule.ChoiceAttribute, "Maybe"),
                Change(_formatted, "Object Text", "Plain text"),
                Change(_plain, "Absolute Number", "99", "2"),
                new ValueChange(99999, "Object Text", "", "x"),
            ], ct).ConfigureAwait(false);
            ChangeCheckCode[] expected =
            [
                .. Changes().Select(_ => ChangeCheckCode.Ready), ChangeCheckCode.InvalidValue, ChangeCheckCode.InvalidValue,
                ChangeCheckCode.Formatted, ChangeCheckCode.AttributeReadOnly, ChangeCheckCode.ObjectMissing,
            ];
            var actual = check.Checks.Select(c => c.Code).ToList();
            Details = $"Expected: {string.Join(", ", expected)}\nDOORS:    {string.Join(", ", actual)}";
            Require(!check.IsOpen && !check.IsLocked, "The closed test module is reported as open or locked.");
            Require(actual.SequenceEqual(expected), "The check before writing gave a wrong answer.");
            return "Wrong types, unknown values, formatted text, system attributes and missing objects are recognised.";
        }

        private async Task<string> RefuseOutdated(CancellationToken ct)
        {
            var changes = Changes();
            changes[^1] = changes[^1] with { ExpectedValue = "someone else's value" };
            var result = await writer.ApplyChangesAsync(ModulePath!, changes).ConfigureAwait(false);
            Details = Describe(result);
            Require(result.Outcome == WriteOutcome.Refused && result.Checks[^1].Code == ChangeCheckCode.ValueChanged,
                "A value that had changed in the meantime was not refused.");
            await RequireUnchanged(ct).ConfigureAwait(false);
            return "When one value has changed in the meantime, nothing at all is written.";
        }

        private async Task<string> RefuseInvalid(CancellationToken ct)
        {
            var result = await writer.ApplyChangesAsync(ModulePath!,
                [.. Changes()[..2], Change(_plain, WriteTestModule.NumberAttribute, "not a number")]).ConfigureAwait(false);
            Details = Describe(result);
            Require(result.Outcome != WriteOutcome.Saved, "An invalid value was not refused.");
            await RequireUnchanged(ct).ConfigureAwait(false);
            return "When one value is invalid, nothing at all is written.";
        }

        private async Task<string> Write(CancellationToken ct)
        {
            var result = await writer.ApplyChangesAsync(ModulePath!, Changes()).ConfigureAwait(false);
            Details = Describe(result);
            Require(result.Outcome == WriteOutcome.Saved, "The changes were not saved.");
            return $"Changed and saved {Changes().Count} values.";
        }

        private async Task<string> ReadBack(CancellationToken ct)
        {
            var after = await client.ReadModuleAsync(ModulePath!, ct).ConfigureAwait(false);
            Details = Describe(after);
            var objects = after.Objects.ToDictionary(o => o.AbsoluteNumber);
            foreach (var c in Changes())
            {
                var actual = objects.TryGetValue(c.AbsoluteNumber, out var o) ? Value(o, c.Attribute) : null;
                if (actual == c.NewValue) continue;
                Details = $"Attribute: {c.Attribute}\nWritten:   {c.NewValue}\nRead back: {actual}";
                throw new StepFailed($"'{c.Attribute}' reads back differently from what was written.");
            }

            Require(after.Objects.Count == 3 && objects[_formatted.AbsoluteNumber].Text == _formatted.Text,
                "Something else in the test module was changed as well.");
            return "Every value reads back exactly as written, including line breaks and special characters; nothing else changed.";
        }

        private List<ValueChange> Changes() =>
        [
            Change(_heading, "Object Heading", SampleHeading),
            Change(_plain, "Object Text", SampleText),
            Change(_plain, WriteTestModule.TextAttribute, SampleText),
            Change(_plain, WriteTestModule.NumberAttribute, "42"),
            Change(_plain, WriteTestModule.ChoiceAttribute, "True"),
        ];

        private static ValueChange Change(DoorsObject o, string attribute, string value, string? expected = null) =>
            new(o.AbsoluteNumber, attribute, expected ?? Value(o, attribute) ?? string.Empty, value);

        private static string? Value(DoorsObject o, string attribute) => ModuleUpdater.Value(o, attribute);

        private async Task RequireUnchanged(CancellationToken ct)
        {
            var now = await client.ReadModuleAsync(ModulePath!, ct).ConfigureAwait(false);
            if (Describe(now) == Describe(_before)) return;
            Details = $"Before:\n{Describe(_before)}\n\nAfter:\n{Describe(now)}";
            throw new StepFailed("The test module was changed although writing was refused.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new StepFailed(message);
        }

        private static string Describe(ModuleWriteResult result) =>
            $"Outcome: {result.Outcome}\nChecks: {string.Join(", ", result.Checks.Select(c => c.Code))}\nDOORS message: {result.Message}";

        private static string Describe(DoorsModuleContent content) => string.Join("\n", content.Objects.Select(o =>
            $"{o.AbsoluteNumber}: heading '{o.Heading}', text '{o.Text}', " + string.Join(", ", o.Attributes.Select(a => $"{a.Key} = '{a.Value}'"))));
    }
}
