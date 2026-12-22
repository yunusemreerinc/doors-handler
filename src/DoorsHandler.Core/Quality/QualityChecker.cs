namespace DoorsHandler.Core.Quality;

/// <summary>
/// One result worth looking at: a finding, or a rule that could not be applied. Passed checks are
/// only counted.
/// </summary>
/// <param name="AbsoluteNumber">The object; null when the result is about the whole module.</param>
/// <param name="ObjectSummary">The object's heading, or the start of its text.</param>
public sealed record QualityResult(
    string ModuleFullName,
    int? AbsoluteNumber,
    string Identifier,
    string ObjectSummary,
    string RuleId,
    QualitySeverity Severity,
    QualityState State,
    string Message)
{
    /// <summary><see cref="State"/> as shown to the user.</summary>
    public string ResultText => State switch
    {
        QualityState.Finding => "Finding",
        QualityState.NotChecked => "Not checked",
        QualityState.RuleError => "Rule error",
        _ => "Passed",
    };
}

public sealed record QualityReport(
    string ProfileName,
    DateTimeOffset CheckedAt,
    IReadOnlyList<string> Modules,
    int Objects,
    int Checks,
    int Passed,
    IReadOnlyList<QualityResult> Results)
{
    public int Findings => Results.Count(r => r.State == QualityState.Finding);

    public int NotChecked => Results.Count(r => r.State is QualityState.NotChecked or QualityState.RuleError);

    public int FindingsWith(QualitySeverity severity) =>
        Results.Count(r => r.State == QualityState.Finding && r.Severity == severity);

    /// <summary>One-line summary for the status bar and the report header.</summary>
    public string Summary
    {
        get
        {
            var text = $"{Objects:N0} objects in {Modules.Count} module(s), {Checks:N0} checks: ";
            text += Findings == 0
                ? "no findings"
                : $"{Findings:N0} finding(s) ({FindingsWith(QualitySeverity.Error):N0} errors, {FindingsWith(QualitySeverity.Warning):N0} warnings, {FindingsWith(QualitySeverity.Information):N0} information)";
            if (NotChecked > 0) text += $", {NotChecked:N0} rule(s) could not be applied";
            return text;
        }
    }
}

/// <summary>Checks module contents against the rules of a <see cref="QualityProfile"/>. Runs locally, without DOORS.</summary>
public static class QualityChecker
{
    /// <summary>Attributes every object has, named as in DOORS.</summary>
    private static readonly Dictionary<string, Func<DoorsObject, string>> StandardFields = new(StringComparer.Ordinal)
    {
        ["Object Heading"] = o => o.Heading,
        ["Object Text"] = o => o.Text,
        ["Absolute Number"] = o => o.AbsoluteNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Object Identifier"] = o => o.Identifier,
        ["Object Level"] = o => o.Level.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Created By"] = o => o.CreatedBy,
        ["Created On"] = o => o.CreatedOn,
        ["Last Modified By"] = o => o.LastModifiedBy,
        ["Last Modified On"] = o => o.LastModifiedOn,
    };

    public static QualityReport Check(
        IReadOnlyList<DoorsModuleContent> modules,
        QualityProfile profile,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var results = new List<QualityResult>();
        int objects = 0, checks = 0, passed = 0;
        var today = now.LocalDateTime;

        foreach (var module in modules)
        {
            var attributes = module.AttributeDefinitions.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            bool Has(string field) => StandardFields.ContainsKey(field) || attributes.Contains(field);

            // Rules whose attributes the module doesn't have are reported once per module, not per object.
            var applicable = new List<(QualityRule Rule, List<string> Fields)>();
            foreach (var rule in profile.Rules)
            {
                var present = rule.Fields.Where(Has).ToList();
                var missing = rule.Fields.Where(f => !Has(f)).ToList();
                var usable = rule.ConfigurationProblem is not null
                    || (rule.Kind == QualityRuleKind.RequiredAny ? present.Count > 0 : missing.Count == 0);
                if (usable)
                {
                    applicable.Add((rule, present));
                }
                else
                {
                    results.Add(new QualityResult(module.FullName, null, string.Empty, string.Empty, rule.Id, rule.Severity,
                        QualityState.NotChecked,
                        $"The module has no attribute {string.Join(", ", missing.Select(m => $"'{m}'"))}, so this rule was not applied."));
                }
            }

            // A broken rule is reported once per module too.
            foreach (var (rule, _) in applicable.Where(a => a.Rule.ConfigurationProblem is not null))
            {
                results.Add(new QualityResult(module.FullName, null, string.Empty, string.Empty, rule.Id, rule.Severity,
                    QualityState.RuleError, rule.ConfigurationProblem!));
            }

            applicable.RemoveAll(a => a.Rule.ConfigurationProblem is not null);

            foreach (var o in module.Objects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                objects++;
                foreach (var (rule, fields) in applicable)
                {
                    if (!rule.AppliesTo(o)) continue;
                    checks++;
                    var values = fields.Select(f => (f, Value(o, f))).ToList();
                    var outcome = rule.Evaluate(values, today);
                    if (outcome.State == QualityState.Passed)
                    {
                        passed++;
                        continue;
                    }

                    results.Add(new QualityResult(module.FullName, o.AbsoluteNumber, o.Identifier, Summary(o), rule.Id,
                        rule.Severity, outcome.State, outcome.Message));
                }
            }
        }

        return new QualityReport(profile.Name, now, modules.Select(m => m.FullName).ToList(), objects, checks, passed, results);
    }

    private static string Value(DoorsObject o, string field) =>
        StandardFields.TryGetValue(field, out var get) ? get(o)
        : o.Attributes.TryGetValue(field, out var value) ? value
        : string.Empty;

    private static string Summary(DoorsObject o)
    {
        var text = (o.Heading.Length > 0 ? o.Heading : o.Text).ReplaceLineEndings(" ").Trim();
        return text.Length <= 80 ? text : text[..77] + "…";
    }
}
