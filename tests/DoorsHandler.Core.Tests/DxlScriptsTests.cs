using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core.Tests;

public class DxlScriptsTests
{
    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("  /  ", "/")]
    [InlineData("Proj", "/Proj")]
    [InlineData("/Proj/Reqs/", "/Proj/Reqs")]
    [InlineData(@"\Proj\Reqs", "/Proj/Reqs")]
    public void NormalizePath_ProducesDoorsStylePaths(string? input, string expected)
    {
        Assert.Equal(expected, DxlScripts.NormalizePath(input));
    }

    [Fact]
    public void ToDxlStringLiteral_EscapesSpecialCharacters()
    {
        Assert.Equal("\"a\\\"b\\\\c\\nd\"", DxlScripts.ToDxlStringLiteral("a\"b\\c\nd"));
    }

    [Fact]
    public void ListItems_EmbedsRootPathSafely()
    {
        var script = DxlScripts.ListItems("/Proj \"X\"", recursive: false);

        Assert.Contains("string dhRootPath = \"/Proj \\\"X\\\"\"", script);
        Assert.Contains("bool dhRecursive = false", script);
        Assert.Contains("oleSetResult", script);
    }

    [Fact]
    public void ReadModule_EmbedsModulePathSafely_AndClosesOnlyModulesItOpened()
    {
        var script = DxlScripts.ReadModule("Proj/\"Q\" Reqs/");

        Assert.Contains("string dhModPath = \"/Proj/\\\"Q\\\" Reqs\"", script);
        Assert.Contains("read(dhModPath, false)", script);
        Assert.Contains("if (!dhWasOpen)", script);
        Assert.Contains("for o in entire dhMod do", script);
        Assert.Contains("if (isDeleted(o)) continue", script);
    }

    [Fact]
    public void Scripts_HaveBalancedBracesAndParentheses()
    {
        var support = DxlResultParser.ParseLinkProbe("P\tTARGET_MODNAME\t\nP\tSOURCE_MODNAME\t\nP\tLINKMODULE_MODULE\t\nP\tSOURCE_MODULES\t\nOK\n");
        var scripts = new[]
        {
            DxlScripts.SessionInfo(), DxlScripts.ListItems("/", true), DxlScripts.ReadModule("/P/SRS"),
            DxlScripts.ListBaselines("/P/SRS"), DxlScripts.ReadModule("/P/SRS", new DoorsBaseline(1, 2, "RC1")),
            DxlScripts.Ping("a { ( \" } text"),
            LinkScripts.Probe(), LinkScripts.ReadLinks("/P/SRS", support, true), LinkScripts.ReadLinks("/P/SRS", support, false),
            WriteScripts.Probe(), WriteScripts.CreateTestModule("/P", "x"), WriteScripts.CheckChanges("/P/SRS", WriteSample),
            WriteScripts.ApplyChanges("/P/SRS", WriteSample, WriteScripts.EditVariants[0].Code),
            LinkScripts.ReadLinks("/P/SRS", support with { Source = null, SourceModules = false, LinkModule = LinkScripts.NoLinkModule }, true),
        };
        foreach (var script in scripts)
        {
            var code = StripStringAndCharLiterals(script);
            Assert.Equal(code.Count(c => c == '{'), code.Count(c => c == '}'));
            Assert.Equal(code.Count(c => c == '('), code.Count(c => c == ')'));
        }
    }

    [Theory]
    [InlineData(0, "pragma runLim, 0\n")]
    [InlineData(DxlScripts.DefaultCycleLimit, "pragma runLim, 1000000\n")]
    public void WithRunLimit_PutsThePragmaFirst(int cycles, string expectedStart)
    {
        var script = DxlScripts.WithRunLimit(DxlScripts.SessionInfo(), cycles);

        Assert.StartsWith(expectedStart, script);
        Assert.EndsWith(DxlScripts.SessionInfo(), script);
    }

    [Fact]
    public void WithRunLimit_RejectsNegativeLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DxlScripts.WithRunLimit("x", -1));
    }

    [Fact]
    public void Scripts_AreAscii_SoTheyWorkWithAnyDoorsCodePage()
    {
        foreach (var script in new[] { DxlScripts.SessionInfo(), DxlScripts.ListItems("/", true), DxlScripts.ReadModule("/P/SRS"), LinkScripts.Probe(),
            DxlScripts.ListBaselines("/P/SRS"), DxlScripts.ReadModule("/P/SRS", new DoorsBaseline(1, 0, "")),
            WriteScripts.Probe(), WriteScripts.CreateTestModule("/Proje/Gereksinimler ğ", "x"),
            WriteScripts.CheckChanges("/Ö/SRS", WriteSample), WriteScripts.ApplyChanges("/Ö/SRS", WriteSample, WriteScripts.EditVariants[0].Code) })
        {
            Assert.All(script, c => Assert.True(c < 128, $"Non-ASCII character '{c}' in DXL script"));
        }
    }

    private static readonly ValueChange[] WriteSample = [new(7, "Öncelik", "a \"b\" { ( ~", "ş ≥ 5 µm\n\t\\"), new(8, "Object Text", "", "x", true)];

    private static string StripStringAndCharLiterals(string code)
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
