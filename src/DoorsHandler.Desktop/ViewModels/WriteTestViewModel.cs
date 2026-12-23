using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Writing;
using DoorsHandler.Desktop.Mvvm;

namespace DoorsHandler.Desktop.ViewModels;

/// <summary>Runs the write test in a folder the user chooses; passing it unlocks writing.</summary>
public sealed class WriteTestViewModel : ObservableObject
{
    private readonly IDoorsClient _client;
    private readonly IDoorsWriter _writer;
    private readonly DoorsSessionInfo _session;
    private CancellationTokenSource? _cts;
    private string _folder;
    private DiagnosticResult? _selected;
    private bool _isRunning;
    private bool _passed;
    private string _statusText = "Enter a folder and click \"Run write test\".";
    private DateTimeOffset _ranAt;

    public WriteTestViewModel(IDoorsClient client, IDoorsWriter writer, DoorsSessionInfo session, string folder)
    {
        _client = client;
        _writer = writer;
        _session = session;
        _folder = folder;
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsRunning && !Passed && !string.IsNullOrWhiteSpace(Folder));
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsRunning);
        CopyCommand = new RelayCommand(_ => Copy(), _ => !IsRunning && Results.Count > 0);
        ContinueCommand = new RelayCommand(_ => Confirmed?.Invoke(), _ => Passed && !IsRunning);
    }

    public ObservableCollection<DiagnosticResult> Results { get; } = [];

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand ContinueCommand { get; }

    public event Action? Confirmed;

    public string Intro =>
        $"Writing is locked for {_session.DatabaseName} (DOORS {_session.Version}) until this test has passed. "
        + "It creates one small module in the folder below, changes it, and checks that DOORS stores exactly what was written and refuses what it should. "
        + "No other module is changed. Use a folder for tests, ideally in a test database.";

    public string Folder
    {
        get => _folder;
        set => SetProperty(ref _folder, value);
    }

    public bool Passed
    {
        get => _passed;
        private set => SetProperty(ref _passed, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            OnPropertyChanged(nameof(CanEditFolder));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool CanEditFolder => !IsRunning && !Passed;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public DiagnosticResult? SelectedResult
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(DetailsText));
        }
    }

    public string DetailsText => _selected is null
        ? "Select a step to see its details."
        : string.IsNullOrWhiteSpace(_selected.Details) ? _selected.Summary : $"{_selected.Summary}\n\n{_selected.Details}";

    public void CancelRun() => _cts?.Cancel();

    private async Task RunAsync()
    {
        IsRunning = true;
        Results.Clear();
        SelectedResult = null;
        StatusText = "Running the write test…";
        _cts = new CancellationTokenSource();
        try
        {
            Folder = DxlScripts.NormalizePath(Folder);
            var report = await WriteTest.RunAsync(_client, _writer, Folder, WriteTest.ModuleName(DateTime.Now),
                new Progress<DiagnosticResult>(Results.Add), _cts.Token);
            _ranAt = DateTimeOffset.Now;
            Passed = report.Passed;
            SelectedResult = report.Results.FirstOrDefault(r => r.Status == DiagnosticStatus.Failed);
            var module = report.ModulePath is null ? string.Empty : $" The test module {report.ModulePath} can be deleted in DOORS.";
            StatusText = (report.Passed
                ? "Passed: writing is unlocked for this database and DOORS version."
                : "Not passed: writing stays locked.") + module;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsRunning = false;
            OnPropertyChanged(nameof(CanEditFolder));
        }
    }

    private void Copy()
    {
        try
        {
            Clipboard.SetText(DiagnosticsRunner.ToText(Results.ToList(),
            [
                new("App version", AppInfo.Version),
                new("Database", _session.DatabaseName),
                new("DOORS version", _session.Version),
                new("Folder", Folder),
            ], _ranAt));
            StatusText = "Report copied. It contains your database and folder names; check it before sending it on.";
        }
        catch (COMException)
        {
            StatusText = "The clipboard is in use by another program; try again.";
        }
    }
}
