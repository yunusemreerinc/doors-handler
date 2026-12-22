using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Desktop.Mvvm;

namespace DoorsHandler.Desktop.ViewModels;

/// <summary>Chooses the two versions of a module to compare: a baseline, and a newer baseline or the current version.</summary>
public sealed class BaselinePickerViewModel : ObservableObject
{
    private DoorsBaseline? _from;
    private Option<DoorsBaseline?>? _to;
    private bool _includeImpact;

    public BaselinePickerViewModel(DoorsItem module, IReadOnlyList<DoorsBaseline> baselines, bool includeImpact)
    {
        Module = module;
        // Newest first, as people usually compare a recent baseline.
        Baselines = baselines.Reverse().ToList();
        _includeImpact = includeImpact;
        _from = Baselines.FirstOrDefault();
        UpdateTargets();
        CompareCommand = new RelayCommand(_ => Confirmed?.Invoke(), _ => CanCompare);
    }

    public DoorsItem Module { get; }

    public IReadOnlyList<DoorsBaseline> Baselines { get; }

    public string Title => $"Compare baselines – {Module.Name}";

    public string Heading => $"{Baselines.Count} baseline(s) of {Module.FullName}";

    /// <summary>The current version and every baseline other than <see cref="SelectedFrom"/>.</summary>
    public IReadOnlyList<Option<DoorsBaseline?>> Targets { get; private set; } = [];

    public DoorsBaseline? SelectedFrom
    {
        get => _from;
        set
        {
            if (SetProperty(ref _from, value)) UpdateTargets();
        }
    }

    public Option<DoorsBaseline?>? SelectedTo
    {
        get => _to;
        set => SetProperty(ref _to, value);
    }

    /// <summary>Also read the current links and list the objects linked to changed objects.</summary>
    public bool IncludeImpact
    {
        get => _includeImpact;
        set => SetProperty(ref _includeImpact, value);
    }

    public bool CanCompare => _from is not null && _to is not null;

    public ICommand CompareCommand { get; }

    public event Action? Confirmed;

    private void UpdateTargets()
    {
        var previous = _to?.Value;
        Targets = [new(null, "Current version"), .. Baselines
            .Where(b => _from is null || !b.IsSameVersion(_from))
            .Select(b => new Option<DoorsBaseline?>(b, $"Baseline {b.Version}" + (b.Annotation.Length > 0 ? $" – {b.Annotation}" : "")))];
        OnPropertyChanged(nameof(Targets));
        SelectedTo = Targets.FirstOrDefault(t => previous is not null && t.Value is not null && t.Value.IsSameVersion(previous))
            ?? Targets[0];
    }
}
