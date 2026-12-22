using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using DoorsHandler.Core.Comparison;
using DoorsHandler.Desktop.Mvvm;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.ViewModels;

public enum ChangeFilter
{
    Changes,
    Added,
    Deleted,
    Modified,
    All,
}

public enum ComparisonView
{
    Changes,
    Impact,
}

/// <summary>The differences between two versions of a module, and optionally their change impact.</summary>
public sealed class ComparisonViewModel : ObservableObject
{
    private readonly DateTimeOffset _createdAt = DateTimeOffset.Now;
    private Option<ChangeFilter> _filter;
    private Option<ComparisonView> _view;
    private string _filterText = string.Empty;
    private ObjectChange? _selected;
    private string _statusText;

    public ComparisonViewModel(ModuleComparison comparison, ChangeImpactReport? impact)
    {
        Comparison = comparison;
        Impact = impact;
        Filters =
        [
            new(ChangeFilter.Changes, "All changes"),
            new(ChangeFilter.Added, "Added"),
            new(ChangeFilter.Deleted, "Deleted"),
            new(ChangeFilter.Modified, "Modified"),
            new(ChangeFilter.All, "All objects"),
        ];
        Views = impact is null
            ? [new(ComparisonView.Changes, "Changes")]
            : [new(ComparisonView.Changes, "Changes"), new(ComparisonView.Impact, "Change impact")];
        _filter = Filters[0];
        _view = Views[0];
        _statusText = comparison.Summary;

        ObjectsView = CollectionViewSource.GetDefaultView(comparison.Objects.ToList());
        ObjectsView.Filter = Matches;
        ImpactView = CollectionViewSource.GetDefaultView((impact?.Rows ?? []).ToList());
        ImpactView.Filter = MatchesImpact;
        SaveReportCommand = new RelayCommand(_ => SaveReport());
    }

    public ModuleComparison Comparison { get; }
    public ChangeImpactReport? Impact { get; }

    public IReadOnlyList<Option<ChangeFilter>> Filters { get; }
    public IReadOnlyList<Option<ComparisonView>> Views { get; }
    public ICollectionView ObjectsView { get; }
    public ICollectionView ImpactView { get; }
    public ICommand SaveReportCommand { get; }

    public string Title => $"Compare – {Comparison.ModuleFullName[(Comparison.ModuleFullName.LastIndexOf('/') + 1)..]}: {Comparison.FromLabel} → {Comparison.ToLabel}";

    public string SummaryText => Impact is null ? Comparison.Summary : $"{Comparison.Summary} {Impact.Summary}";

    public string NotesText => string.Join("\n", Comparison.Notes.Concat(Impact?.Notes ?? []));

    public bool HasNotes => NotesText.Length > 0;

    public bool HasViews => Views.Count > 1;

    public bool ShowingChanges => _view.Value == ComparisonView.Changes;

    public bool ShowingImpact => _view.Value == ComparisonView.Impact;

    public Option<ChangeFilter> SelectedFilter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value)) Refresh();
        }
    }

    public Option<ComparisonView> SelectedView
    {
        get => _view;
        set
        {
            if (!SetProperty(ref _view, value)) return;
            OnPropertyChanged(nameof(ShowingChanges));
            OnPropertyChanged(nameof(ShowingImpact));
            Refresh();
        }
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value)) Refresh();
        }
    }

    public ObjectChange? SelectedObject
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(DetailsTitle));
        }
    }

    public string DetailsTitle => _selected is null ? "Select an object to see what changed." : $"{_selected.Identifier} – {_selected.Kind}";

    /// <summary>The selected object's changes as rows of field, before and after.</summary>
    public IReadOnlyList<FieldChange> Details => _selected switch
    {
        null => [],
        { Kind: ObjectChangeKind.Added } c => Content(c.After!).Select(f => new FieldChange(f.Field, "", f.Value)).ToList(),
        { Kind: ObjectChangeKind.Deleted } c => Content(c.Before!).Select(f => new FieldChange(f.Field, f.Value, "")).ToList(),
        var c => c.Changes,
    };

    public bool IsEmpty => ShowingChanges ? !ObjectsView.Cast<object>().Any() : !ImpactView.Cast<object>().Any();

    public string EmptyText => ShowingImpact
        ? "No linked objects are affected by the changes."
        : Comparison.Added + Comparison.Deleted + Comparison.Modified == 0 ? "The two versions are the same." : "No objects match the filter.";

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private static IEnumerable<(string Field, string Value)> Content(Core.DoorsObject o)
    {
        if (o.Heading.Length > 0) yield return (ModuleComparer.HeadingField, o.Heading);
        if (o.Text.Length > 0) yield return (ModuleComparer.TextField, o.Text);
        foreach (var (name, value) in o.Attributes)
        {
            if (value.Length > 0) yield return (name, value);
        }
    }

    private bool Matches(object obj)
    {
        if (obj is not ObjectChange c) return false;
        var kind = _filter.Value switch
        {
            ChangeFilter.Changes => c.IsChange,
            ChangeFilter.Added => c.Kind == ObjectChangeKind.Added,
            ChangeFilter.Deleted => c.Kind == ObjectChangeKind.Deleted,
            ChangeFilter.Modified => c.Kind == ObjectChangeKind.Modified,
            _ => true,
        };
        return kind && TextMatches(c.Identifier, c.Summary, c.ChangedFields, c.LastModifiedBy);
    }

    private bool MatchesImpact(object obj) =>
        obj is ImpactRow r && TextMatches(r.Change.Identifier, r.Change.Summary, r.Link.OtherModule, r.Link.OtherIdentifier, r.Link.OtherSummary);

    private bool TextMatches(params string[] values)
    {
        var text = FilterText.Trim();
        if (text.Length == 0) return true;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return values.Any(v => compare.IndexOf(v, text, CompareOptions.IgnoreCase) >= 0);
    }

    private void Refresh()
    {
        ObjectsView.Refresh();
        ImpactView.Refresh();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void SaveReport()
    {
        var module = Comparison.ModuleFullName[(Comparison.ModuleFullName.LastIndexOf('/') + 1)..];
        var dialog = new SaveFileDialog
        {
            Title = "Save comparison report",
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName = $"{string.Join("_", module.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}_comparison_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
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
                ComparisonReportWriter.WriteCsv(dialog.FileName, Comparison, separator);
            }
            else
            {
                ComparisonReportWriter.WriteExcel(dialog.FileName, Comparison, Impact, _createdAt);
            }

            StatusText = $"Report saved to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The report could not be saved:\n\n{ex.Message}", "Save comparison report",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
