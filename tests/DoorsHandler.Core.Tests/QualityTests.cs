using System.Xml.Linq;
using DoorsHandler.Core.Quality;

namespace DoorsHandler.Core.Tests;

public class QualityRuleTests
{
    private static readonly DateTime Today = new(2026, 12, 22);

    private static QualityOutcome Eval(QualityRule rule, params (string, string)[] values) => rule.Evaluate(values, Today);

    [Fact]
    public void RequiredAny_PassesWhenOneValueIsPresent()
    {
        var rule = new QualityRule("R", QualitySeverity.Error, QualityRuleKind.RequiredAny, ["Object Heading", "Object Text"]);

        Assert.Equal(QualityState.Passed, Eval(rule, ("Object Heading", ""), ("Object Text", "x")).State);
        var finding = Eval(rule, ("Object Heading", " "), ("Object Text", ""));
        Assert.Equal(QualityState.Finding, finding.State);
        Assert.Equal("Object Heading and Object Text are all empty.", finding.Message);
    }

    [Fact]
    public void RequiredAll_NamesTheEmptyAttributes()
    {
        var rule = new QualityRule("R", QualitySeverity.Error, QualityRuleKind.RequiredAll, ["Priority", "Status", "Owner"]);

        var outcome = Eval(rule, ("Priority", ""), ("Status", "Draft"), ("Owner", ""));

        Assert.Equal("Priority and Owner are empty.", outcome.Message);
    }

    [Fact]
    public void PatternAbsent_ReportsTheMatchedWordIgnoringCase()
    {
        var rule = QualityProfile.BuiltIn.Rules.Single(r => r.Id == "VAGUE-WORDS");

        Assert.Equal("Object Text contains \"Should\".", Eval(rule, ("Object Text", "It Should work.")).Message);
        Assert.Equal("Object Text contains \"and/or\".", Eval(rule, ("Object Text", "red and/or blue")).Message);
        Assert.Equal(QualityState.Passed, Eval(rule, ("Object Text", "The system shall shoulder the load.")).State);
    }

    [Fact]
    public void OneRequirement_FindsTwoShalls()
    {
        var rule = QualityProfile.BuiltIn.Rules.Single(r => r.Id == "ONE-REQUIREMENT");

        Assert.Equal(QualityState.Finding, Eval(rule, ("Object Text", "It shall A and\nshall B.")).State);
        Assert.Equal(QualityState.Passed, Eval(rule, ("Object Text", "It shall A.")).State);
    }

    [Fact]
    public void Enumeration_IsCaseSensitiveAndIgnoresEmptyValues()
    {
        var rule = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.Enumeration, ["Priority"]) { AllowedValues = ["High", "Low"] };

        Assert.Equal(QualityState.Passed, Eval(rule, ("Priority", "High")).State);
        Assert.Equal(QualityState.Passed, Eval(rule, ("Priority", "")).State);
        Assert.Equal("Priority is \"high\", which is not one of: High, Low.", Eval(rule, ("Priority", "high")).Message);
    }

    [Theory]
    [InlineData("3", QualityState.Passed)]
    [InlineData("1.5", QualityState.Passed)]
    [InlineData("0", QualityState.Finding)]
    [InlineData("abc", QualityState.Finding)]
    public void NumericRange(string value, QualityState expected)
    {
        var rule = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.NumericRange, ["Effort"]) { Minimum = 1, Maximum = 5 };

        Assert.Equal(expected, Eval(rule, ("Effort", value)).State);
    }

    [Theory]
    [InlineData("2026-12-01", QualityState.Passed)]
    [InlineData("1 December 2026", QualityState.Passed)]
    [InlineData("2025-01-01", QualityState.Finding)] // too old
    [InlineData("2027-01-01", QualityState.Finding)] // in the future
    [InlineData("soon", QualityState.Finding)]
    public void Freshness(string value, QualityState expected)
    {
        var rule = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.Freshness, ["Reviewed On"]) { MaxAgeDays = 90 };

        Assert.Equal(expected, Eval(rule, ("Reviewed On", value)).State);
    }

    [Fact]
    public void MisconfiguredRules_AreRuleErrorsNotPasses()
    {
        var badPattern = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.PatternAbsent, ["Object Text"]) { Pattern = "(" };
        var noRange = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.NumericRange, ["X"]) { Minimum = 5, Maximum = 1 };

        Assert.Equal(QualityState.RuleError, Eval(badPattern, ("Object Text", "x")).State);
        Assert.Equal(QualityState.RuleError, Eval(noRange, ("X", "3")).State);
    }

    [Fact]
    public void ChangingThePatternWithWith_UsesTheNewPattern()
    {
        var rule = new QualityRule("R", QualitySeverity.Warning, QualityRuleKind.PatternAbsent, ["T"]) { Pattern = "foo" };
        var changed = rule with { Pattern = "bar" };

        Assert.Equal(QualityState.Passed, Eval(changed, ("T", "foo")).State);
        Assert.Equal(QualityState.Finding, Eval(changed, ("T", "bar")).State);
    }
}

public class QualityProfileTests
{
    // DoorsIntegration's scripts/quality/requirements-quality.example.xml, unchanged.
    private const string DoorsIntegrationExample = """
        <?xml version="1.0" encoding="utf-8"?>
        <qualityProfile id="example-requirement-review" revision="1" exampleOnly="true">
          <rule id="ORG-CONTENT" revision="1" severity="Error" kind="RequiredAny" projectReference="EXAMPLE-ORG-CHECKLIST">
            <field>Object Heading</field><field>Object Text</field>
          </rule>
          <rule id="ORG-AMBIGUITY" revision="1" severity="Warning" kind="PatternAbsent" pattern="\b(TBD|TBC|should|appropriate|etc)\b" projectReference="EXAMPLE-ORG-CHECKLIST">
            <field>Object Text</field>
          </rule>
        </qualityProfile>
        """;

    [Fact]
    public void Load_ReadsDoorsIntegrationProfiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dh-rules-{Guid.NewGuid():N}.xml");
        File.WriteAllText(path, DoorsIntegrationExample);
        try
        {
            var profile = QualityProfile.Load(path);

            Assert.Equal("example-requirement-review (revision 1)", profile.Name);
            Assert.Equal(path, profile.FilePath);
            Assert.Equal(["ORG-CONTENT", "ORG-AMBIGUITY"], profile.Rules.Select(r => r.Id));
            Assert.Equal(QualityRuleKind.PatternAbsent, profile.Rules[1].Kind);
            Assert.Equal(@"\b(TBD|TBC|should|appropriate|etc)\b", profile.Rules[1].Pattern);
            Assert.Null(profile.Rules[1].ConfigurationProblem);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SampleRulesFile_Loads()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "quality-rules.example.xml");

        var profile = QualityProfile.Load(path);

        Assert.Equal(6, profile.Rules.Count);
        Assert.All(profile.Rules, r => Assert.Null(r.ConfigurationProblem));
    }

    [Fact]
    public void Parse_ReadsAllOptions()
    {
        var profile = QualityProfile.Parse(XElement.Parse("""
            <qualityProfile name="Team rules">
              <rule id="P" severity="Warning" kind="Enumeration" appliesTo="Requirements" description="Known priority">
                <field>Priority</field><allowed>High</allowed><allowed>Low</allowed>
              </rule>
              <rule id="E" severity="Information" kind="NumericRange" minimum="1" maximum="8.5"><field>Effort</field></rule>
              <rule id="D" severity="Error" kind="UtcDate"><field>Due</field></rule>
              <rule id="F" severity="Error" kind="Freshness" maxAgeDays="30"><field>Reviewed</field></rule>
            </qualityProfile>
            """));

        Assert.Equal("Team rules", profile.Name);
        Assert.Equal(QualityScope.Requirements, profile.Rules[0].Scope);
        Assert.Equal(["High", "Low"], profile.Rules[0].AllowedValues);
        Assert.Equal("Known priority", profile.Rules[0].Description);
        Assert.Equal(8.5m, profile.Rules[1].Maximum);
        Assert.Equal(QualityRuleKind.Date, profile.Rules[2].Kind);
        Assert.Equal(30, profile.Rules[3].MaxAgeDays);
    }

    [Theory]
    [InlineData("<rules/>", "Expected <qualityProfile>")]
    [InlineData("<qualityProfile><rule id='A' severity='Fatal' kind='RequiredAny'><field>X</field></rule></qualityProfile>", "severity \"Fatal\"")]
    [InlineData("<qualityProfile><rule id='A' severity='Error' kind='Magic'><field>X</field></rule></qualityProfile>", "kind \"Magic\"")]
    [InlineData("<qualityProfile><rule id='A' severity='Error' kind='RequiredAny' colour='red'/></qualityProfile>", "unknown attribute 'colour'")]
    [InlineData("<qualityProfile><rule id='A' severity='Error' kind='RequiredAny'/><rule id='A' severity='Error' kind='RequiredAny'/></qualityProfile>", "used more than once")]
    [InlineData("<qualityProfile><rule severity='Error' kind='RequiredAny'/></qualityProfile>", "has no id")]
    public void Parse_ExplainsWhatIsWrong(string xml, string expected)
    {
        var ex = Assert.Throws<FormatException>(() => QualityProfile.Parse(XElement.Parse(xml)));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Load_RefusesDocumentTypeDefinitions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dh-rules-{Guid.NewGuid():N}.xml");
        File.WriteAllText(path, "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><qualityProfile name=\"&e;\"/>");
        try
        {
            Assert.Throws<FormatException>(() => QualityProfile.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class QualityCheckerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static DoorsObject Obj(int n, string heading, string text, string priority = "High") =>
        new(n, $"SRS-{n}", 1, null, heading, text, "jdoe", "01.10.2026", "amy", "02.10.2026",
            new Dictionary<string, string> { ["Priority"] = priority });

    private static DoorsModuleContent Module(params DoorsObject[] objects) =>
        new("SRS", "/P/SRS", "", [new("Priority", "Enum")], objects, []);

    [Fact]
    public void Check_WithBuiltInRules_FindsEmptyObjectsAndVagueWording()
    {
        var report = QualityChecker.Check(
            [Module(Obj(1, "1 Intro", ""), Obj(2, "", "The system should start."), Obj(3, "", ""), Obj(4, "", "The system shall stop."))],
            QualityProfile.BuiltIn, Now);

        Assert.Equal(4, report.Objects);
        Assert.Equal(2, report.Findings);
        var content = Assert.Single(report.Results, r => r.RuleId == "CONTENT");
        Assert.Equal(3, content.AbsoluteNumber);
        var vague = Assert.Single(report.Results, r => r.RuleId == "VAGUE-WORDS");
        Assert.Equal(2, vague.AbsoluteNumber);
        Assert.Equal("The system should start.", vague.ObjectSummary);
        // CONTENT on 4 objects + two requirement-only rules on the 2 objects with text.
        Assert.Equal(8, report.Checks);
        Assert.Equal(6, report.Passed);
        Assert.StartsWith("4 objects in 1 module(s), 8 checks: 2 finding(s) (1 errors, 1 warnings, 0 information)", report.Summary);
    }

    [Fact]
    public void Check_AttributeMissingFromModule_IsReportedOncePerModule()
    {
        var profile = new QualityProfile("p",
        [
            new QualityRule("OWNER", QualitySeverity.Error, QualityRuleKind.RequiredAll, ["Owner"]),
            new QualityRule("PRIO", QualitySeverity.Error, QualityRuleKind.Enumeration, ["Priority"]) { AllowedValues = ["High"] },
        ]);

        var report = QualityChecker.Check([Module(Obj(1, "h", "", "High"), Obj(2, "h", "", "Low"))], profile, Now);

        var notChecked = Assert.Single(report.Results, r => r.State == QualityState.NotChecked);
        Assert.Equal("OWNER", notChecked.RuleId);
        Assert.Null(notChecked.AbsoluteNumber);
        Assert.Contains("'Owner'", notChecked.Message);
        Assert.Equal(2, Assert.Single(report.Results, r => r.State == QualityState.Finding).AbsoluteNumber);
        Assert.Equal(1, report.NotChecked);
    }

    [Fact]
    public void Check_BrokenRule_IsReportedOncePerModule()
    {
        var profile = new QualityProfile("p",
            [new QualityRule("BAD", QualitySeverity.Warning, QualityRuleKind.PatternAbsent, ["Object Text"]) { Pattern = "[" }]);

        var report = QualityChecker.Check([Module(Obj(1, "", "a"), Obj(2, "", "b"))], profile, Now);

        var error = Assert.Single(report.Results);
        Assert.Equal(QualityState.RuleError, error.State);
        Assert.Equal(0, report.Checks);
    }

    [Fact]
    public async Task DemoModules_HaveFindingsToShow()
    {
        using var demo = new DemoDoorsClient();
        await demo.ConnectAsync();
        var listing = await demo.ListItemsAsync("/", recursive: true);
        var module = listing.Items.First(i => i.Type == DoorsItemType.Formal);

        var report = QualityChecker.Check([await demo.ReadModuleAsync(module.FullName)], QualityProfile.BuiltIn, Now);

        Assert.Contains(report.Results, r => r.RuleId == "VAGUE-WORDS");
        Assert.Contains(report.Results, r => r.RuleId == "ONE-REQUIREMENT");
    }
}

public sealed class QualityReportWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dh-quality-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static QualityReport Report() => new("Built-in rules", DateTimeOffset.Now, ["/P/SRS"], 2, 4, 3,
    [
        new QualityResult("/P/SRS", 7, "SRS-7", "=HYPERLINK(\"http://x\")", "VAGUE-WORDS", QualitySeverity.Warning,
            QualityState.Finding, "Object Text contains \"TBD\"; check it."),
    ]);

    [Fact]
    public void Csv_QuotesCellsAndDefusesFormulas()
    {
        var path = Path.Combine(_dir, "r.csv");

        QualityReportWriter.WriteCsv(path, Report(), ';');

        var lines = File.ReadAllLines(path);
        Assert.Equal("Module;Absolute Number;Identifier;Object;Rule;Severity;Result;Message", lines[0]);
        Assert.Equal("/P/SRS;7;SRS-7;\"\t=HYPERLINK(\"\"http://x\"\")\";VAGUE-WORDS;Warning;Finding;\"Object Text contains \"\"TBD\"\"; check it.\"", lines[1]);
    }

    [Theory]
    [InlineData("=1+1", true)]
    [InlineData("  @SUM(A1)", true)]
    [InlineData("-5", true)]
    [InlineData("＝1", true)]
    [InlineData("a=b", false)]
    [InlineData("", false)]
    public void Csv_LooksLikeFormula(string value, bool expected) => Assert.Equal(expected, QualityReportWriter.LooksLikeFormula(value));

    [Fact]
    public void Excel_HasFindingsSummaryAndRules()
    {
        var path = Path.Combine(_dir, "r.xlsx");

        QualityReportWriter.WriteExcel(path, Report(), QualityProfile.BuiltIn);

        using var doc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(path, false);
        var names = doc.WorkbookPart!.Workbook!.Descendants<DocumentFormat.OpenXml.Spreadsheet.Sheet>().Select(s => s.Name!.Value);
        Assert.Equal(["Findings", "Summary", "Rules"], names);
    }
}
