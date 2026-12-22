using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Traceability;
using DoorsHandler.Desktop.Mvvm;
using DoorsHandler.Desktop.Theming;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.ViewModels;

public enum CoverageFilter
{
    NotCovered,
    Covered,
    All,
}

/// <summary>
/// Traceability coverage of modules read from DOORS. Holds their contents and links, so the coverage
/// rule can be changed without reading DOORS again.
/// </summary>
public sealed class TraceabilityViewModel : ObservableObject
{
    private readonly IReadOnlyList<(DoorsModuleContent Content, DoorsModuleLinks Links)> _modules;
    private readonly AppSettings _settings;
    private readonly List<CoverageRow> _rows = [];
    private readonly List<ModuleCoverage> _moduleRows = [];
    private CoverageReport _report;
    private Option<CoverageDirection> _direction;
    private Option<CoverageScope> _scope;
    private Option<string?> _otherModule;
    private int _minimumLinks = 1;
    private Option<CoverageFilter> _filter;
    private string _filterText = string.Empty;
    private string _statusText = string.Empty;

    public TraceabilityViewModel(IReadOnlyList<(DoorsModuleContent Content, DoorsModuleLinks Links)> modules, AppSettings settings)
    {
        _modules = modules;
        _settings = settings;

        Directions =
        [
            new(CoverageDirection.Outgoing, "outgoing links (e.g. derived from, satisfies)"),
            new(CoverageDirection.Incoming, "incoming links (e.g. verified by, refined by)"),
            new(CoverageDirection.Either, "links in either direction"),
        ];
        Scopes =
        [
            new(CoverageScope.Requirements, "Requirements (objects with text)"),
            new(CoverageScope.AllObjects, "All objects"),
        ];
        OtherModules = [new(null, "any module"), .. CoverageAnalyzer.LinkedModules(modules.Select(m => m.Links))
            .Select(m => new Option<string?>(m, m))];
        MinimumLinkOptions = [1, 2, 3, 4, 5];
        Filters =
        [
            new(CoverageFilter.NotCovered, "Not covered"),
            new(CoverageFilter.Covered, "Covered"),
            new(CoverageFilter.All, "All checked objects"),
        ];

        _direction = Directions.First(d => d.Value == settings.CoverageDirection);
        _scope = Scopes.First(s => s.Value == settings.CoverageScope);
        _otherModule = OtherModules[0];
        _filter = Filters[0];

        RowsView = CollectionViewSource.GetDefaultView(_rows);
        RowsView.Filter = Matches;
        ModulesView = CollectionViewSource.GetDefaultView(_moduleRows);

        _report = Analyze();
        _statusText = _report.Summary;
        SaveReportCommand = new RelayCommand(_ => SaveReport(), _ => _report.Checked > 0);
    }

    public IReadOnlyList<Option<CoverageDirection>> Directions { get; }
    public IReadOnlyList<Option<CoverageScope>> Scopes { get; }
    public IReadOnlyList<Option<string?>> OtherModules { get; }
    public IReadOnlyList<int> MinimumLinkOptions { get; }
    public IReadOnlyList<Option<CoverageFilter>> Filters { get; }

    public ICollectionView RowsView { get; }
    public ICollectionView ModulesView { get; }
    public ICommand SaveReportCommand { get; }

    public CoverageReport Report => _report;

    public string Title => _modules.Count == 1
        ? $"Traceability – {_modules[0].Content.Name}"
        : $"Traceability – {_modules.Count} modules";

    public string SummaryText => $"{_report.RuleText}: {_report.Summary}";

    public string EmptyText => _filter.Value == CoverageFilter.NotCovered && _report.Checked > 0 && _report.Covered == _report.Checked
        ? "Every checked object is covered."
        : _report.Checked == 0 ? "No objects to check (no objects with text?)." : "No objects match the filter.";

    public bool IsEmpty => !RowsView.Cast<object>().Any();

    public Option<CoverageDirection> SelectedDirection
    {
        get => _direction;
        set
        {
            if (!SetProperty(ref _direction, value)) return;
            _settings.CoverageDirection = value.Value;
            _settings.Save();
            Reanalyze();
        }
    }

    public Option<CoverageScope> SelectedScope
    {
        get => _scope;
        set
        {
            if (!SetProperty(ref _scope, value)) return;
            _settings.CoverageScope = value.Value;
            _settings.Save();
            Reanalyze();
        }
    }

    public Option<string?> SelectedOtherModule
    {
        get => _otherModule;
        set
        {
            if (SetProperty(ref _otherModule, value)) Reanalyze();
        }
    }

    public int MinimumLinks
    {
        get => _minimumLinks;
        set
        {
            if (SetProperty(ref _minimumLinks, Math.Max(1, value))) Reanalyze();
        }
    }

    public Option<CoverageFilter> SelectedFilter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value)) RefreshRows();
        }
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value)) RefreshRows();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private CoverageReport Analyze()
    {
        var report = CoverageAnalyzer.Analyze(_modules,
            new CoverageSettings(_direction.Value, _scope.Value, _otherModule.Value, _minimumLinks), DateTimeOffset.Now);
        _rows.Clear();
        _rows.AddRange(report.Rows);
        _moduleRows.Clear();
        _moduleRows.AddRange(report.Modules);
        RowsView.Refresh();
        ModulesView.Refresh();
        return report;
    }

    private void Reanalyze()
    {
        _report = Analyze();
        StatusText = _report.Summary;
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(SummaryText));
        RefreshRows();
    }

    private bool Matches(object obj)
    {
        if (obj is not CoverageRow row) return false;
        var stateMatches = _filter.Value switch
        {
            CoverageFilter.NotCovered => !row.Covered,
            CoverageFilter.Covered => row.Covered,
            _ => true,
        };
        if (!stateMatches) return false;

        var text = FilterText.Trim();
        if (text.Length == 0) return true;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return new[] { row.ModuleFullName, row.Identifier, row.Summary, row.LinkedTo }
            .Any(v => compare.IndexOf(v, text, CompareOptions.IgnoreCase) >= 0);
    }

    private void RefreshRows()
    {
        RowsView.Refresh();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void SaveReport()
    {
        var name = _modules.Count == 1 ? _modules[0].Content.Name : "doors_modules";
        var dialog = new SaveFileDialog
        {
            Title = "Save traceability report",
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName = $"{string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}_traceability_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var extension = Path.GetExtension(dialog.FileName);
            var csv = extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)
                || (dialog.FilterIndex == 2 && !extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase));
            if (csv)
            {
                var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator is { Length: 1 } s ? s[0] : ',';
                CoverageReportWriter.WriteCsv(dialog.FileName, _report, separator);
            }
            else
            {
                CoverageReportWriter.WriteExcel(dialog.FileName, _report);
            }

            StatusText = $"Report saved to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The report could not be saved:\n\n{ex.Message}", "Save traceability report",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
