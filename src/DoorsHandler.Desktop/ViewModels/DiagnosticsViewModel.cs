using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Desktop.Mvvm;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.ViewModels;

/// <summary>Runs the diagnostics and shows the results, with a report to copy or save.</summary>
public sealed class DiagnosticsViewModel : ObservableObject
{
    private readonly IDoorsClient? _client;
    private readonly IEnvironmentInspector _environment;
    private readonly DiagnosticsOptions _options;
    private readonly IReadOnlyList<KeyValuePair<string, string>> _facts;
    private CancellationTokenSource? _cts;
    private DiagnosticResult? _selected;
    private bool _isRunning;
    private string _statusText = string.Empty;
    private DateTimeOffset _ranAt;

    public DiagnosticsViewModel(IDoorsClient? client, IEnvironmentInspector environment, DiagnosticsOptions options,
        IReadOnlyList<KeyValuePair<string, string>> facts)
    {
        _client = client;
        _environment = environment;
        _options = options;
        _facts = facts;
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsRunning);
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsRunning);
        CopyCommand = new RelayCommand(_ => Copy(), _ => !IsRunning && Results.Count > 0);
        SaveCommand = new RelayCommand(_ => Save(), _ => !IsRunning && Results.Count > 0);
    }

    public ObservableCollection<DiagnosticResult> Results { get; } = [];

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand SaveCommand { get; }

    public string Intro =>
        "Tries each DOORS operation the app uses once, read-only: nothing is changed in DOORS. "
        + (_options.TestModule is null
            ? "Select a formal module before opening this window to test reading a specific module; otherwise the first formal module in the root folder is used."
            : $"Test module: {_options.TestModule}.");

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            CommandManager.InvalidateRequerySuggested();
        }
    }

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
            if (!SetProperty(ref _selected, value)) return;
            OnPropertyChanged(nameof(DetailsText));
        }
    }

    public string DetailsText => _selected is null
        ? "Select a check to see its details."
        : string.IsNullOrWhiteSpace(_selected.Details) ? _selected.Summary : $"{_selected.Summary}\n\n{_selected.Details}";

    public async Task RunAsync()
    {
        IsRunning = true;
        Results.Clear();
        SelectedResult = null;
        StatusText = "Running the checks…";
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<DiagnosticResult>(r =>
            {
                Results.Add(r);
                StatusText = $"Checked: {r.Name}…";
            });
            var results = await DiagnosticsRunner.RunAsync(_client, _environment, _options, progress, _cts.Token);
            _ranAt = DateTimeOffset.Now;
            StatusText = DiagnosticsRunner.Overall(results) + ".";
            SelectedResult = results.FirstOrDefault(r => r.Status == DiagnosticStatus.Failed)
                ?? results.FirstOrDefault(r => r.Status == DiagnosticStatus.Warning);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsRunning = false;
        }
    }

    public void CancelRun() => _cts?.Cancel();

    private string Report() => DiagnosticsRunner.ToText(Results.ToList(), _facts, _ranAt);

    private void Copy()
    {
        try
        {
            Clipboard.SetText(Report());
            StatusText = "Report copied. It contains your DOORS user, database and module names; check it before sending it on.";
        }
        catch (COMException)
        {
            StatusText = "The clipboard is in use by another program; try again.";
        }
    }

    private void Save()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save diagnostics report",
            Filter = "Text file (*.txt)|*.txt",
            FileName = $"doors_handler_diagnostics_{DateTime.Now:yyyyMMdd_HHmm}.txt",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, Report(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusText = $"Report saved to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The report could not be saved:\n\n{ex.Message}", "Save diagnostics report",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
