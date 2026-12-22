using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Quality;
using DoorsHandler.Desktop.Mvvm;
using DoorsHandler.Desktop.Theming;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.ViewModels;

public enum QualityFilter
{
    All,
    Errors,
    Warnings,
    Information,
    NotChecked,
}

/// <summary>
/// Results of a quality check. Holds the module contents that were read from DOORS, so other rules
/// can be applied without reading DOORS again.
/// </summary>
public sealed class QualityViewModel : ObservableObject
{
    private readonly IReadOnlyList<DoorsModuleContent> _modules;
    private readonly AppSettings _settings;
    private readonly List<QualityResult> _results = [];
    private QualityProfile _profile;
    private QualityReport _report;
    private Option<QualityFilter> _selectedFilter;
    private string _filterText = string.Empty;
    private string _statusText = string.Empty;

    public QualityViewModel(IReadOnlyList<DoorsModuleContent> modules, QualityProfile profile, AppSettings settings, string? profileProblem = null)
    {
        _modules = modules;
        _settings = settings;
        _profile = profile;

        Filters =
        [
            new(QualityFilter.All, "All results"),
            new(QualityFilter.Errors, "Errors"),
            new(QualityFilter.Warnings, "Warnings"),
            new(QualityFilter.Information, "Information"),
            new(QualityFilter.NotChecked, "Rules not applied"),
        ];
        _selectedFilter = Filters[0];

        ResultsView = CollectionViewSource.GetDefaultView(_results);
        ResultsView.Filter = Matches;

        _report = Run();
        ResultsView.Refresh();
        LoadRulesCommand = new RelayCommand(_ => LoadRules());
        BuiltInRulesCommand = new RelayCommand(_ => UseProfile(QualityProfile.BuiltIn, string.Empty), _ => _profile.FilePath is not null);
        SaveReportCommand = new RelayCommand(_ => SaveReport(), _ => _report.Checks > 0 || _report.Results.Count > 0);
        _statusText = profileProblem ?? _report.Summary;
    }

    public ICollectionView ResultsView { get; }

    public IReadOnlyList<Option<QualityFilter>> Filters { get; }

    public ICommand LoadRulesCommand { get; }

    public ICommand BuiltInRulesCommand { get; }

    public ICommand SaveReportCommand { get; }

    public QualityReport Report => _report;

    public string Title => _modules.Count == 1 ? $"Quality check – {_modules[0].Name}" : $"Quality check – {_modules.Count} modules";

    public string ProfileText => _profile.FilePath is null ? _profile.Name : $"{_profile.Name} – {_profile.FilePath}";

    public string RulesText => string.Join("\n", _profile.Rules.Select(r =>
        $"{r.Id} ({r.Severity}): {(r.Description.Length > 0 ? r.Description : $"{r.Kind} on {string.Join(", ", r.Fields)}")}"));

    public string SummaryText => _report.Summary;

    public string EmptyText => _report.Results.Count == 0
        ? "No findings. Every object passed every rule."
        : "No results match the filter.";

    public bool IsEmpty => !ResultsView.Cast<object>().Any();

    public Option<QualityFilter> SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value)) RefreshView();
        }
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value)) RefreshView();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private QualityReport Run()
    {
        var report = QualityChecker.Check(_modules, _profile, DateTimeOffset.Now);
        _results.Clear();
        _results.AddRange(report.Results
            .OrderByDescending(r => r.State == QualityState.Finding)
            .ThenByDescending(r => r.Severity)
            .ThenBy(r => r.ModuleFullName, StringComparer.CurrentCulture)
            .ThenBy(r => r.AbsoluteNumber ?? 0));
        return report;
    }

    private void UseProfile(QualityProfile profile, string rulesPath)
    {
        _profile = profile;
        _settings.QualityRulesPath = rulesPath;
        _settings.Save();
        _report = Run();
        StatusText = $"Rules applied. {_report.Summary}";
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(ProfileText));
        OnPropertyChanged(nameof(RulesText));
        OnPropertyChanged(nameof(SummaryText));
        RefreshView();
    }

    private void LoadRules()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load quality rules",
            Filter = "Quality rules (*.xml)|*.xml|All files (*.*)|*.*",
        };
        if (_profile.FilePath is { } current && Path.GetDirectoryName(current) is { } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog() != true) return;
        try
        {
            UseProfile(QualityProfile.Load(dialog.FileName), dialog.FileName);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The rules file could not be loaded:\n\n{ex.Message}", "Load quality rules",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveReport()
    {
        var name = _modules.Count == 1 ? _modules[0].Name : "doors_modules";
        var dialog = new SaveFileDialog
        {
            Title = "Save quality report",
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName = $"{string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}_quality_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var csv = Path.GetExtension(dialog.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                || (dialog.FilterIndex == 2 && !Path.GetExtension(dialog.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase));
            if (csv)
            {
                var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator is { Length: 1 } s ? s[0] : ',';
                QualityReportWriter.WriteCsv(dialog.FileName, _report, separator);
            }
            else
            {
                QualityReportWriter.WriteExcel(dialog.FileName, _report, _profile);
            }

            StatusText = $"Report saved to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The report could not be saved:\n\n{ex.Message}", "Save quality report",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool Matches(object obj)
    {
        if (obj is not QualityResult r) return false;
        var kindMatches = SelectedFilter.Value switch
        {
            QualityFilter.Errors => r.State == QualityState.Finding && r.Severity == QualitySeverity.Error,
            QualityFilter.Warnings => r.State == QualityState.Finding && r.Severity == QualitySeverity.Warning,
            QualityFilter.Information => r.State == QualityState.Finding && r.Severity == QualitySeverity.Information,
            QualityFilter.NotChecked => r.State is QualityState.NotChecked or QualityState.RuleError,
            _ => true,
        };
        if (!kindMatches) return false;

        var text = FilterText.Trim();
        if (text.Length == 0) return true;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return new[] { r.ModuleFullName, r.Identifier, r.ObjectSummary, r.RuleId, r.Message }
            .Any(v => compare.IndexOf(v, text, CompareOptions.IgnoreCase) >= 0);
    }

    private void RefreshView()
    {
        ResultsView.Refresh();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}
