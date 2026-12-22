using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DoorsHandler.Core.Quality;

/// <summary>A named set of quality rules: the built-in one, or one loaded from a rules file.</summary>
public sealed class QualityProfile
{
    /// <summary>Most rules one profile may hold.</summary>
    public const int MaxRules = 128;

    public QualityProfile(string name, IReadOnlyList<QualityRule> rules, string? filePath = null)
    {
        if (rules.Count > MaxRules) throw new ArgumentException($"A rules file may hold at most {MaxRules} rules.", nameof(rules));
        var duplicate = rules.GroupBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new ArgumentException($"The rule id '{duplicate.Key}' is used more than once.", nameof(rules));

        Name = name;
        Rules = rules;
        FilePath = filePath;
    }

    public string Name { get; }

    public IReadOnlyList<QualityRule> Rules { get; }

    /// <summary>The rules file this profile was loaded from; null for the built-in rules.</summary>
    public string? FilePath { get; }

    /// <summary>
    /// Rules every requirements module can be checked against, without configuration. They are
    /// general writing checks, not an organisation's or a standard's review checklist.
    /// </summary>
    public static QualityProfile BuiltIn { get; } = new("Built-in rules",
    [
        new QualityRule("CONTENT", QualitySeverity.Error, QualityRuleKind.RequiredAny, ["Object Heading", "Object Text"])
        {
            Description = "Every object has a heading or text.",
        },
        new QualityRule("VAGUE-WORDS", QualitySeverity.Warning, QualityRuleKind.PatternAbsent, ["Object Text"])
        {
            Description = "Requirement text avoids placeholders and vague wording (TBD, should, appropriate, etc.).",
            Pattern = @"\b(TBD|TBC|TBA|should|appropriate|adequate|as required|if possible|etc)\b|\band/or\b",
            Scope = QualityScope.Requirements,
        },
        new QualityRule("ONE-REQUIREMENT", QualitySeverity.Information, QualityRuleKind.PatternAbsent, ["Object Text"])
        {
            Description = "One \"shall\" per requirement, so each can be verified on its own.",
            Pattern = @"\bshall\b[\s\S]*\bshall\b",
            Scope = QualityScope.Requirements,
        },
    ]);

    /// <summary>
    /// Loads a rules file. The format is DoorsIntegration's quality profile XML:
    /// <code>
    /// &lt;qualityProfile id="my-rules" revision="1"&gt;
    ///   &lt;rule id="PRIORITY" severity="Error" kind="Enumeration" appliesTo="Requirements"&gt;
    ///     &lt;field&gt;Priority&lt;/field&gt;&lt;allowed&gt;High&lt;/allowed&gt;&lt;allowed&gt;Low&lt;/allowed&gt;
    ///   &lt;/rule&gt;
    /// &lt;/qualityProfile&gt;
    /// </code>
    /// </summary>
    /// <exception cref="FormatException">The file is not a valid rules file; the message says why.</exception>
    public static QualityProfile Load(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1_048_576,
        };

        XElement root;
        try
        {
            using var reader = XmlReader.Create(path, settings);
            root = XElement.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"The rules file is not valid XML: {ex.Message}", ex);
        }

        return Parse(root, path);
    }

    internal static QualityProfile Parse(XElement root, string? path = null)
    {
        Expect(root, "qualityProfile", ["id", "revision", "exampleOnly", "name"], ["rule"]);
        var rules = new List<QualityRule>();
        foreach (var element in root.Elements())
        {
            if (rules.Count >= MaxRules) throw new FormatException($"A rules file may hold at most {MaxRules} rules.");
            rules.Add(ParseRule(element));
        }

        var name = Attribute(root, "name") ?? Attribute(root, "id") ?? Path.GetFileNameWithoutExtension(path) ?? "Rules";
        if (Attribute(root, "revision") is { Length: > 0 } revision) name += $" (revision {revision})";
        try
        {
            return new QualityProfile(name, rules, path);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    private static QualityRule ParseRule(XElement element)
    {
        Expect(element, "rule",
            ["id", "revision", "severity", "kind", "standardContext", "projectReference", "pattern", "minimum", "maximum", "maxAgeDays", "description", "appliesTo"],
            ["field", "allowed"]);

        var id = Attribute(element, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new FormatException("A rule has no id.");

        var kindText = Attribute(element, "kind");
        // DoorsIntegration's "UtcDate" only accepted ISO UTC timestamps; DOORS dates are checked as dates.
        var kind = kindText == "UtcDate" ? QualityRuleKind.Date : ParseEnum<QualityRuleKind>(element, id, "kind", kindText);

        foreach (var child in element.Elements())
        {
            if (child.HasElements || child.HasAttributes) throw new FormatException($"Rule '{id}': <{child.Name}> may only contain text.");
        }

        return new QualityRule(id, ParseEnum<QualitySeverity>(element, id, "severity", Attribute(element, "severity")), kind,
            element.Elements("field").Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList())
        {
            Description = Attribute(element, "description") ?? string.Empty,
            Scope = Attribute(element, "appliesTo") is { } scope
                ? ParseEnum<QualityScope>(element, id, "appliesTo", scope)
                : QualityScope.AllObjects,
            Pattern = Attribute(element, "pattern"),
            AllowedValues = element.Elements("allowed").Select(e => e.Value).ToList(),
            Minimum = Number(element, id, "minimum"),
            Maximum = Number(element, id, "maximum"),
            MaxAgeDays = Attribute(element, "maxAgeDays") is { } days
                ? int.TryParse(days, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d
                    : throw new FormatException($"Rule '{id}': maxAgeDays \"{days}\" is not a whole number.")
                : null,
        };
    }

    private static T ParseEnum<T>(XElement element, string id, string attribute, string? text) where T : struct, Enum =>
        text is not null && Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) && !char.IsDigit(text[0])
            ? value
            : throw new FormatException(
                $"Rule '{id}': {attribute} \"{text}\" is not one of: {string.Join(", ", Enum.GetNames<T>())}.");

    private static decimal? Number(XElement element, string id, string attribute) =>
        Attribute(element, attribute) is { } text
            ? decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value
                : throw new FormatException($"Rule '{id}': {attribute} \"{text}\" is not a number.")
            : null;

    private static string? Attribute(XElement element, string name) => (string?)element.Attribute(name);

    private static void Expect(XElement element, string name, string[] attributes, string[] children)
    {
        if (element.Name != name) throw new FormatException($"Expected <{name}> but found <{element.Name}>.");
        var unknownAttribute = element.Attributes().FirstOrDefault(a => a.IsNamespaceDeclaration is false && !attributes.Contains(a.Name.LocalName));
        if (unknownAttribute is not null) throw new FormatException($"<{name}> has an unknown attribute '{unknownAttribute.Name}'.");
        var unknownChild = element.Elements().FirstOrDefault(e => !children.Contains(e.Name.LocalName) || e.Name.NamespaceName.Length > 0);
        if (unknownChild is not null) throw new FormatException($"<{name}> has an unknown element <{unknownChild.Name}>.");
    }
}
