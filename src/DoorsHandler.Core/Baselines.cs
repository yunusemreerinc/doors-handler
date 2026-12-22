using System.Globalization;

namespace DoorsHandler.Core;

/// <summary>A baseline (frozen, read-only version) of a formal module.</summary>
/// <param name="Suffix">Optional suffix DOORS adds to the version, e.g. "RC1"; empty when none.</param>
/// <param name="Annotation">The description entered when the baseline was created.</param>
/// <param name="CreatedOn">When the baseline was created; null when DOORS didn't report a date.</param>
/// <param name="CreatedOnText">The creation date as DOORS formats it.</param>
public sealed record DoorsBaseline(
    int Major,
    int Minor,
    string Suffix,
    string Annotation = "",
    string CreatedBy = "",
    DateTimeOffset? CreatedOn = null,
    string CreatedOnText = "")
{
    /// <summary>The version as DOORS shows it, e.g. "1.2" or "2.0 RC1".</summary>
    public string Version => Suffix.Length > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor} {Suffix}")
        : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    public string CreatedOnDisplay => CreatedOn is { } d
        ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : CreatedOnText;

    /// <summary>Whether this is the same baseline (major, minor and suffix) as <paramref name="other"/>.</summary>
    public bool IsSameVersion(DoorsBaseline other) =>
        Major == other.Major && Minor == other.Minor && string.Equals(Suffix, other.Suffix, StringComparison.Ordinal);
}

/// <summary>The baselines of a formal module, oldest first.</summary>
public sealed record DoorsBaselineList(string ModuleFullName, IReadOnlyList<DoorsBaseline> Baselines, IReadOnlyList<string> Warnings);
