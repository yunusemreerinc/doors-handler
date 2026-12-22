using System.IO;
using System.Windows;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Writing;
using DoorsHandler.Desktop.Mvvm;

namespace DoorsHandler.Desktop.ViewModels;

/// <summary>One edited value in the update window.</summary>
public sealed class UpdateRow : ObservableObject
{
    private bool _isSelected;
    private bool _isWriting;
    private UpdateResult? _result;

    public UpdateRow(UpdateItem item)
    {
        Item = item;
        _isSelected = item.Status == UpdateStatus.Ready;
    }

    public UpdateItem Item { get; }

    public string ModuleName => Item.Module[(Item.Module.LastIndexOf('/') + 1)..];

    public string ObjectLabel => Item.Identifier.Length > 0 ? Item.Identifier : Item.AbsoluteNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !CanSelect) return;
            if (SetProperty(ref _isSelected, value)) SelectionChanged?.Invoke();
        }
    }

    public bool CanSelect => Item.CanWrite && _result is null && !_isWriting;

    public UpdateResult? Result => _result;

    public event Action? SelectionChanged;

    /// <summary>For the colour of the status: Ready, Attention, Problem or Muted.</summary>
    public string Tone => _result?.Outcome switch
    {
        UpdateOutcome.Written => "Ready",
        UpdateOutcome.NotWritten or UpdateOutcome.Unconfirmed => "Problem",
        _ => Item.Status switch
        {
            UpdateStatus.Ready => "Ready",
            UpdateStatus.NeedsConfirmation or UpdateStatus.Conflict => "Attention",
            UpdateStatus.Blocked => "Problem",
            _ => "Muted",
        },
    };

    public string StatusText => _result is { } r
        ? UpdateLog.Describe(r.Outcome)
        : Item.Status switch
        {
            UpdateStatus.Ready => "Ready",
            UpdateStatus.NeedsConfirmation => "Loses formatting",
            UpdateStatus.Conflict => "Changed in DOORS",
            UpdateStatus.Unchanged => "Already in DOORS",
            _ => "Can't be written",
        };

    public string Explanation => _result?.Message ?? Item.Explanation;

    public void SetWriting(bool writing)
    {
        _isWriting = writing;
        OnPropertyChanged(nameof(CanSelect));
    }

    public void SetResult(UpdateResult result)
    {
        _result = result;
        _isSelected = false;
        foreach (var name in new[] { nameof(IsSelected), nameof(CanSelect), nameof(Tone), nameof(StatusText), nameof(Explanation) }) OnPropertyChanged(name);
    }
}

/// <summary>Shows every edited value next to the one in DOORS, and writes the ones the user ticked and confirmed.</summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly IDoorsClient _client;
    private readonly IDoorsWriter _writer;
    private readonly DoorsSessionInfo _session;
    private readonly IReadOnlyCollection<string> _verifiedTargets;
    private readonly UpdateWorkbook _workbook;
    private UpdateRow? _selectedRow;
    private bool _isWriting;
    private string _statusText = string.Empty;

    public UpdateViewModel(IDoorsClient client, IDoorsWriter writer, DoorsSessionInfo session,
        IReadOnlyCollection<string> verifiedTargets, UpdateWorkbook workbook, UpdatePlan plan)
    {
        _client = client;
        _writer = writer;
        _session = session;
        _verifiedTargets = verifiedTargets;
        _workbook = workbook;
        Rows = plan.Items.Select(i => new UpdateRow(i)).ToList();
        foreach (var row in Rows) row.SelectionChanged += () => OnPropertyChanged(nameof(WriteText));
        WriteCommand = new AsyncRelayCommand(WriteAsync, () => !IsWriting && Rows.Any(r => r.IsSelected));
        SelectReadyCommand = new RelayCommand(_ => Select(r => r.Item.Status == UpdateStatus.Ready), _ => !IsWriting);
        SelectNoneCommand = new RelayCommand(_ => Select(_ => false), _ => !IsWriting);

        int Count(UpdateStatus status) => plan.Items.Count(i => i.Status == status);
        List<string> parts = [$"{Count(UpdateStatus.Ready)} ready"];
        if (Count(UpdateStatus.NeedsConfirmation) is > 0 and var formatted) parts.Add($"{formatted} would lose formatting");
        if (Count(UpdateStatus.Conflict) is > 0 and var conflicts) parts.Add($"{conflicts} also changed in DOORS");
        if (Count(UpdateStatus.Blocked) is > 0 and var blocked) parts.Add($"{blocked} can't be written");
        if (Count(UpdateStatus.Unchanged) is > 0 and var unchanged) parts.Add($"{unchanged} already in DOORS");
        _statusText = $"{plan.Items.Count} edited value(s): {string.Join(", ", parts)}." + (plan.Notes.Count > 0 ? $" {plan.Notes.Count} note(s) in the main window's warnings." : string.Empty);
    }

    public IReadOnlyList<UpdateRow> Rows { get; }

    public ICommand WriteCommand { get; }
    public ICommand SelectReadyCommand { get; }
    public ICommand SelectNoneCommand { get; }

    public string Heading =>
        $"{Path.GetFileName(_workbook.Path)}"
        + (_workbook.ExportedAt is { } at ? $", exported {at.LocalDateTime:yyyy-MM-dd HH:mm}" : string.Empty)
        + $" → {_session.DatabaseName}. Nothing is changed in DOORS until you click \"Write\".";

    public string WriteText => Rows.Count(r => r.IsSelected) switch
    {
        0 => "Write to DOORS…",
        1 => "Write 1 change to DOORS…",
        var n => $"Write {n} changes to DOORS…",
    };

    public bool IsWriting
    {
        get => _isWriting;
        private set
        {
            if (!SetProperty(ref _isWriting, value)) return;
            foreach (var row in Rows) row.SetWriting(value);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>What happened, for the main window's status bar.</summary>
    public string Summary { get; private set; } = "Nothing was changed in DOORS.";

    public UpdateRow? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    private void Select(Func<UpdateRow, bool> choose)
    {
        foreach (var row in Rows) row.IsSelected = choose(row);
    }

    private async Task WriteAsync()
    {
        var chosen = Rows.Where(r => r.IsSelected).ToList();
        if (chosen.Count == 0) return;

        var log = UpdateLog.PathFor(_workbook.Path, DateTime.Now);
        var modules = chosen.Select(r => r.Item.Module).Distinct().ToList();
        var formatted = chosen.Count(r => r.Item.Status == UpdateStatus.NeedsConfirmation);
        var question = $"Write {chosen.Count} change(s) to {modules.Count} module(s) in {_session.DatabaseName}?\n\n"
            + string.Join("\n", modules.Take(10)) + (modules.Count > 10 ? $"\n… and {modules.Count - 10} more" : string.Empty)
            + (formatted > 0 ? $"\n\n{formatted} text(s) will lose their formatting (bold, bullets, symbols, …)." : string.Empty)
            + $"\n\nThe old and new values are saved to:\n{log}";
        if (MessageBox.Show(question, "Write to DOORS", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        IsWriting = true;
        var items = chosen.Select(r => r.Item).ToList();
        try
        {
            try
            {
                StatusText = "Saving the old values…";
                await Task.Run(() => UpdateLog.Write(log, items, null, _session));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText = $"Nothing was written, because the record of the changes could not be saved: {ex.Message}";
                return;
            }

            var results = await ModuleUpdater.ApplyAsync(_client, _writer, _session, _verifiedTargets, items,
                new Progress<string>(message => StatusText = message));
            var byItem = results.ToDictionary(r => r.Item);
            foreach (var row in chosen) row.SetResult(byItem[row.Item]);

            var written = results.Count(r => r.Outcome == UpdateOutcome.Written);
            var unconfirmed = results.Count(r => r.Outcome == UpdateOutcome.Unconfirmed);
            var summary = $"{written} of {items.Count} change(s) written to DOORS and read back.";
            if (unconfirmed > 0) summary += $" {unconfirmed} must be checked in DOORS.";
            if (items.Count - written - unconfirmed is > 0 and var not) summary += $" {not} not written (see the list).";
            try
            {
                await Task.Run(() => UpdateLog.Write(log, items, results, _session));
                summary += $" Record: {log}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                summary += $" The results could not be added to {log}: {ex.Message}";
            }

            Summary = summary;
            StatusText = summary;
            SelectedRow = chosen.FirstOrDefault(r => r.Result?.Outcome != UpdateOutcome.Written) ?? SelectedRow;
        }
        catch (Exception ex)
        {
            Summary = $"Writing stopped unexpectedly. Check the modules in DOORS; the old values are in {log}. {ex.Message}";
            StatusText = Summary;
        }
        finally
        {
            IsWriting = false;
            OnPropertyChanged(nameof(WriteText));
        }
    }
}
