using System.Globalization;
using System.Text.RegularExpressions;

namespace DoorsHandler.Core.Quality;

public enum QualitySeverity
{
    Information,
    Warning,
    Error,
}

/// <summary>What a rule checks in the attributes it names.</summary>
public enum QualityRuleKind
{
    /// <summary>At least one of the attributes has a value.</summary>
    RequiredAny,

    /// <summary>Every attribute has a value.</summary>
    RequiredAll,

    /// <summary>No attribute contains text matching <see cref="QualityRule.Pattern"/> (e.g. vague words).</summary>
    PatternAbsent,

    /// <summary>Every non-empty value is one of <see cref="QualityRule.AllowedValues"/>.</summary>
    Enumeration,

    /// <summary>Every non-empty value is a date.</summary>
    Date,

    /// <summary>Every non-empty value is a date at most <see cref="QualityRule.MaxAgeDays"/> days ago, and not in the future.</summary>
    Freshness,

    /// <summary>Every non-empty value is a number from <see cref="QualityRule.Minimum"/> to <see cref="QualityRule.Maximum"/>.</summary>
    NumericRange,
}

/// <summary>Which objects a rule is applied to.</summary>
public enum QualityScope
{
    /// <summary>Every object.</summary>
    AllObjects,

    /// <summary>Objects that have object text (requirements, as opposed to pure headings).</summary>
    Requirements,

    /// <summary>Objects that have a heading.</summary>
    Headings,
}

/// <summary>Result of one rule on one object.</summary>
public enum QualityState
{
    Passed,

    /// <summary>The object breaks the rule.</summary>
    Finding,

    /// <summary>The rule could not be applied (e.g. the module has no such attribute).</summary>
    NotChecked,

    /// <summary>The rule itself is broken (e.g. an invalid pattern).</summary>
    RuleError,
}

public sealed record QualityOutcome(QualityState State, string Message)
{
    public static readonly QualityOutcome Passed = new(QualityState.Passed, string.Empty);
}

/// <summary>
/// One check on object attributes. The rule kinds and the rules-file format follow DoorsIntegration's
/// quality profiles, so its profile files can be loaded unchanged.
/// </summary>
public sealed record QualityRule(string Id, QualitySeverity Severity, QualityRuleKind Kind, IReadOnlyList<string> Fields)
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);
    private readonly string? _pattern;
    private readonly Regex? _regex;

    /// <summary>What the rule is for, shown to the user.</summary>
    public string Description { get; init; } = string.Empty;

    public QualityScope Scope { get; init; } = QualityScope.AllObjects;

    /// <summary>Regular expression for <see cref="QualityRuleKind.PatternAbsent"/>; matched ignoring case.</summary>
    public string? Pattern
    {
        get => _pattern;
        init
        {
            _pattern = value;
            _regex = Compile(value);
        }
    }

    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    public decimal? Minimum { get; init; }

    public decimal? Maximum { get; init; }

    public int? MaxAgeDays { get; init; }

    /// <summary>Why the rule can't be applied as configured; null when it is fine.</summary>
    public string? ConfigurationProblem => Kind switch
    {
        _ when Fields.Count == 0 => "The rule names no attribute to check.",
        QualityRuleKind.PatternAbsent when string.IsNullOrEmpty(Pattern) => "The rule has no pattern.",
        QualityRuleKind.PatternAbsent when Regex() is null => $"The pattern '{Pattern}' is not a valid regular expression.",
        QualityRuleKind.Enumeration when AllowedValues.Count == 0 => "The rule lists no allowed values.",
        QualityRuleKind.NumericRange when Minimum is null || Maximum is null || Minimum > Maximum =>
            "The rule needs a minimum that is not larger than its maximum.",
        QualityRuleKind.Freshness when MaxAgeDays is null or < 0 => "The rule needs a maximum age in days (0 or more).",
        _ => null,
    };

    /// <summary>Whether the rule applies to <paramref name="o"/> at all.</summary>
    public bool AppliesTo(DoorsObject o) => Scope switch
    {
        QualityScope.Requirements => !string.IsNullOrWhiteSpace(o.Text),
        QualityScope.Headings => !string.IsNullOrWhiteSpace(o.Heading),
        _ => true,
    };

    /// <summary>Applies the rule to the attribute values of one object.</summary>
    /// <param name="values">The value of each of <see cref="Fields"/> that the module has (missing ones left out).</param>
    /// <param name="today">The local date, for <see cref="QualityRuleKind.Freshness"/>.</param>
    public QualityOutcome Evaluate(IReadOnlyList<(string Field, string Value)> values, DateTime today)
    {
        if (ConfigurationProblem is { } problem) return new(QualityState.RuleError, problem);

        switch (Kind)
        {
            case QualityRuleKind.RequiredAny:
                return values.Any(v => !string.IsNullOrWhiteSpace(v.Value))
                    ? QualityOutcome.Passed
                    : Finding(values.Count == 1 ? $"{values[0].Field} is empty." : $"{JoinFields(values.Select(v => v.Field), "and")} are all empty.");
            case QualityRuleKind.RequiredAll:
                var empty = values.Where(v => string.IsNullOrWhiteSpace(v.Value)).Select(v => v.Field).ToList();
                return empty.Count == 0
                    ? QualityOutcome.Passed
                    : Finding(empty.Count == 1 ? $"{empty[0]} is empty." : $"{JoinFields(empty, "and")} are empty.");
        }

        foreach (var (field, value) in values)
        {
            if (string.IsNullOrWhiteSpace(value)) continue; // emptiness is what the Required rules are for

            var outcome = CheckValue(field, value.Trim(), today);
            if (outcome.State != QualityState.Passed) return outcome;
        }

        return QualityOutcome.Passed;
    }

    private QualityOutcome CheckValue(string field, string value, DateTime today)
    {
        switch (Kind)
        {
            case QualityRuleKind.PatternAbsent:
                try
                {
                    var match = Regex()!.Match(value);
                    return match.Success ? Finding($"{field} contains \"{match.Value}\".") : QualityOutcome.Passed;
                }
                catch (RegexMatchTimeoutException)
                {
                    return new(QualityState.RuleError, $"The pattern took too long to check {field}.");
                }

            case QualityRuleKind.Enumeration:
                return AllowedValues.Contains(value, StringComparer.Ordinal)
                    ? QualityOutcome.Passed
                    : Finding($"{field} is \"{Shorten(value)}\", which is not one of: {string.Join(", ", AllowedValues)}.");

            case QualityRuleKind.NumericRange:
                return TryParseNumber(value, out var number) && number >= Minimum && number <= Maximum
                    ? QualityOutcome.Passed
                    : Finding($"{field} is \"{Shorten(value)}\", not a number from {Minimum?.ToString(CultureInfo.InvariantCulture)} to {Maximum?.ToString(CultureInfo.InvariantCulture)}.");

            case QualityRuleKind.Date or QualityRuleKind.Freshness:
                if (!DoorsDates.TryParse(value, out var date)) return Finding($"{field} is \"{Shorten(value)}\", which is not a date.");
                if (Kind == QualityRuleKind.Date) return QualityOutcome.Passed;
                if (date.Date > today.Date) return Finding($"{field} ({date:yyyy-MM-dd}) is in the future.");
                var age = (today.Date - date.Date).Days;
                return age > MaxAgeDays
                    ? Finding($"{field} ({date:yyyy-MM-dd}) is {age} days old; at most {MaxAgeDays} are allowed.")
                    : QualityOutcome.Passed;

            default:
                return QualityOutcome.Passed;
        }
    }

    private Regex? Regex() => _regex;

    private static Regex? Compile(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return null;
        try
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, PatternTimeout);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool TryParseNumber(string value, out decimal number) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out number)
        || decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out number);

    private static QualityOutcome Finding(string message) => new(QualityState.Finding, message);

    private static string JoinFields(IEnumerable<string> fields, string conjunction)
    {
        var list = fields.ToList();
        return list.Count <= 1 ? string.Join("", list) : $"{string.Join(", ", list.Take(list.Count - 1))} {conjunction} {list[^1]}";
    }

    private static string Shorten(string value) => value.Length <= 60 ? value : value[..57] + "…";
}

/// <summary>Reads the dates DOORS returns as text (its format depends on DOORS and Windows settings).</summary>
public static class DoorsDates
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssK",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "d MMMM yyyy", "d MMM yyyy", "d MMMM yyyy HH:mm:ss", "d MMM yyyy HH:mm:ss",
    ];

    public static bool TryParse(string value, out DateTime date)
    {
        value = value.Trim();
        return DateTime.TryParseExact(value, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)
            || DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out date)
            || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date);
    }
}
