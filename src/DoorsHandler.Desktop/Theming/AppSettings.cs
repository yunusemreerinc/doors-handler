using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Traceability;

namespace DoorsHandler.Desktop.Theming;

/// <summary>User preferences kept between runs in %LOCALAPPDATA%\DoorsHandler\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// The chosen theme. Dark until the user picks one (first run, or a settings file from an
    /// older version that no longer loads).
    /// </summary>
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>Whether the module export also saves the modules' figures as image files.</summary>
    public bool IncludeFigures { get; set; } = true;

    /// <summary>Whether the module export also reads the objects' links.</summary>
    public bool IncludeLinks { get; set; }

    /// <summary>The file format of the last module export, offered first next time.</summary>
    public ModuleExportFormat ExportFormat { get; set; } = ModuleExportFormat.Json;

    /// <summary>Whether a baseline comparison also lists the change impact.</summary>
    public bool IncludeChangeImpact { get; set; } = true;

    /// <summary>The traceability coverage rule last used.</summary>
    public CoverageDirection CoverageDirection { get; set; } = CoverageDirection.Outgoing;

    public CoverageScope CoverageScope { get; set; } = CoverageScope.Requirements;

    /// <summary>The quality rules file last loaded; empty for the built-in rules.</summary>
    public string QualityRulesPath { get; set; } = string.Empty;

    /// <summary>
    /// Whether DOORS limits how long the app's DXL scripts may run. Off by default: DOORS then never
    /// interrupts a long listing or export with its "Continue / Double time / Halt" prompt.
    /// </summary>
    public bool LimitDxlRunTime { get; set; }

    /// <summary>
    /// The DOORS databases and versions on which the write test has passed
    /// (<see cref="DoorsHandler.Core.Writing.ModuleUpdater.TargetKey"/>); writing is locked on all others.
    /// </summary>
    public List<string> VerifiedWriteTargets { get; set; } = [];

    /// <summary>The root folder of the last successful listing; filled in when the app starts.</summary>
    public string LastRootFolder { get; set; } = string.Empty;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DoorsHandler", "settings.json");

    /// <summary>Loads the settings; a missing or unreadable file gives the defaults.</summary>
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception)
        {
            // Corrupt or inaccessible settings must never stop the app from starting.
        }

        return new AppSettings();
    }

    /// <summary>Saves the settings; failures are ignored because preferences are not critical.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception)
        {
            // Read-only profile, disk full, ...: the theme still applies for this session.
        }
    }
}
