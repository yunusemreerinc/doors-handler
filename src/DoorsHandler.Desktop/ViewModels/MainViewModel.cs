using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using DoorsHandler.Core;
using DoorsHandler.Core.Dxl;
using DoorsHandler.Core.Export;
using DoorsHandler.Core.Comparison;
using DoorsHandler.Core.Diagnostics;
using DoorsHandler.Core.Quality;
using DoorsHandler.Core.Traceability;
using DoorsHandler.Core.Writing;
using DoorsHandler.Desktop.Doors;
using DoorsHandler.Desktop.Mvvm;
using DoorsHandler.Desktop.Theming;
using Microsoft.Win32;

namespace DoorsHandler.Desktop.ViewModels;

public enum ConnectionMode
{
    DoorsCom,
    Demo,
}

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public enum ItemFilter
{
    AllModules,
    Formal,
    Link,
    Descriptive,
    FoldersAndProjects,
    Everything,
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private IDoorsClient? _client;
    private CancellationTokenSource? _operationCts;

    private Option<ConnectionMode> _selectedMode;
    private Option<ItemFilter> _selectedFilter;
    private DoorsSessionInfo? _session;
    private bool _isBusy;
    private string _rootPath = string.Empty;
    private bool _recursive = true;
    private string _filterText = string.Empty;
    private string _statusText = "Not connected. Click \"Connect\" to start.";
    private string _lastListedRoot = string.Empty;
    private DoorsItem? _selectedItem;
    private DoorsErrorReport? _error;
    private IReadOnlyList<DoorsItem> _selectedItems = [];
    private Func<Task>? _retry;

    private readonly AppSettings _settings;
    private readonly HashSet<string> _verifiedWriteTargets;
    private Option<AppTheme> _selectedTheme;

    public MainViewModel(AppSettings settings, bool demo = false)
    {
        _settings = settings;
        _verifiedWriteTargets = new HashSet<string>(settings.VerifiedWriteTargets ??= [], StringComparer.Ordinal);
        _rootPath = settings.LastRootFolder ?? string.Empty;
        Themes =
        [
            new(AppTheme.Light, "Light"),
            new(AppTheme.Dark, "Dark"),
        ];
        _selectedTheme = Themes.First(t => t.Value == ThemeManager.Selected);

        ConnectionModes =
        [
            new(ConnectionMode.DoorsCom, "IBM DOORS (local client)"),
            new(ConnectionMode.Demo, "Demo data (no DOORS needed)"),
        ];
        _selectedMode = ConnectionModes[demo ? 1 : 0];

        Filters =
        [
            new(ItemFilter.AllModules, "All modules"),
            new(ItemFilter.Formal, "Formal modules"),
            new(ItemFilter.Link, "Link modules"),
            new(ItemFilter.Descriptive, "Descriptive modules"),
            new(ItemFilter.FoldersAndProjects, "Folders and projects"),
            new(ItemFilter.Everything, "All items"),
        ];
        _selectedFilter = Filters[0];

        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.Filter = FilterItem;
        ItemsView.SortDescriptions.Add(new SortDescription(nameof(DoorsItem.FullName), ListSortDirection.Ascending));

        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsConnected && !IsBusy);
        DisconnectCommand = new RelayCommand(_ => Disconnect(), _ => IsConnected && !IsBusy);
        // Listing starts only when the user asks for it, for the root folder they entered ("/" for everything).
        ListCommand = new AsyncRelayCommand(ListAsync, () => IsConnected && !IsBusy && !string.IsNullOrWhiteSpace(RootPath));
        CancelCommand = new RelayCommand(_ => _operationCts?.Cancel(), _ => IsBusy && _operationCts is not null);
        ExportCommand = new RelayCommand(_ => Export(), _ => !IsBusy && VisibleCount > 0);
        CopyPathCommand = new RelayCommand(_ => CopyPath(), _ => SelectedItem is not null);
        BrowseIntoCommand = new AsyncRelayCommand(BrowseIntoAsync,
            () => IsConnected && !IsBusy && SelectedItem is { IsModule: false });
        GoUpCommand = new AsyncRelayCommand(GoUpAsync, () => IsConnected && !IsBusy && RootPath.Trim() is not ("" or "/"));
        ExportModulesCommand = new AsyncRelayCommand(ExportModulesAsync,
            () => IsConnected && !IsBusy && SelectedFormalModules.Count > 0);
        CheckQualityCommand = new AsyncRelayCommand(CheckQualityAsync,
            () => IsConnected && !IsBusy && SelectedFormalModules.Count > 0);
        TraceabilityCommand = new AsyncRelayCommand(CheckTraceabilityAsync,
            () => IsConnected && !IsBusy && SelectedFormalModules.Count > 0);
        DiagnosticsCommand = new RelayCommand(_ => RunDiagnostics(), _ => !IsBusy);
        CompareBaselinesCommand = new AsyncRelayCommand(CompareBaselinesAsync,
            () => IsConnected && !IsBusy && SelectedFormalModules.Count == 1);
        UpdateFromExcelCommand = new AsyncRelayCommand(UpdateFromExcelAsync, () => IsConnected && !IsBusy);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => Error is not null && !IsBusy);
        CopyErrorCommand = new RelayCommand(_ => CopyError(), _ => Error is not null);
        DismissErrorCommand = new RelayCommand(_ => Error = null, _ => Error is not null);
    }

    public ObservableCollection<DoorsItem> Items { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ICollectionView ItemsView { get; }

    public IReadOnlyList<Option<ConnectionMode>> ConnectionModes { get; }
    public IReadOnlyList<Option<ItemFilter>> Filters { get; }
    public IReadOnlyList<Option<AppTheme>> Themes { get; }

    /// <summary>Applies the chosen theme immediately and remembers it for the next start.</summary>
    /// <summary>
    /// Whether DOORS may interrupt long-running scripts with its "Continue / Double time / Halt"
    /// prompt (remembered for the next start). Applies from the next script, also mid-session.
    /// </summary>
    public bool LimitDxlRunTime
    {
        get => _settings.LimitDxlRunTime;
        set
        {
            if (_settings.LimitDxlRunTime == value) return;
            _settings.LimitDxlRunTime = value;
            _settings.Save();
            if (_client is DxlDoorsClient doors)
            {
                doors.ExecutionCycleLimit = CycleLimit;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Whether the JSON export also saves figures (remembered for the next start).</summary>
    public bool IncludeFigures
    {
        get => _settings.IncludeFigures;
        set
        {
            if (_settings.IncludeFigures == value) return;
            _settings.IncludeFigures = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the module export also reads links (remembered for the next start).</summary>
    public bool IncludeLinks
    {
        get => _settings.IncludeLinks;
        set
        {
            if (_settings.IncludeLinks == value) return;
            _settings.IncludeLinks = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public Option<AppTheme> SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (!SetProperty(ref _selectedTheme, value)) return;
            ThemeManager.Apply(value.Value);
            _settings.Theme = value.Value;
            _settings.Save();
        }
    }

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand ListCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand BrowseIntoCommand { get; }
    public ICommand GoUpCommand { get; }
    public ICommand ExportModulesCommand { get; }
    public ICommand CheckQualityCommand { get; }
    public ICommand TraceabilityCommand { get; }
    public ICommand CompareBaselinesCommand { get; }
    public ICommand DiagnosticsCommand { get; }
    public ICommand UpdateFromExcelCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand CopyErrorCommand { get; }
    public ICommand DismissErrorCommand { get; }

    /// <summary>The last DOORS failure, shown in the error banner until dismissed or the next success.</summary>
    public DoorsErrorReport? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => Error is not null;

    public Option<ConnectionMode> SelectedMode
    {
        get => _selectedMode;
        set => SetProperty(ref _selectedMode, value);
    }

    public Option<ItemFilter> SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value)) RefreshView();
        }
    }

    /// <summary>Window title with the app version, e.g. "DOORS Handler v0.01".</summary>
    public string WindowTitle { get; } = $"{AppInfo.Name} v{AppInfo.Version}";

    public bool IsConnected => _session is not null;
    public bool CanChangeMode => !IsConnected && !IsBusy;

    public string SessionText => _session is null
        ? "Not connected"
        : $"{_session.UserName} @ {_session.DatabaseName} · DOORS {_session.Version}";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(CanChangeMode));
        }
    }

    public string RootPath
    {
        get => _rootPath;
        set => SetProperty(ref _rootPath, value);
    }

    /// <summary>Hint shown in the empty module list: what to do next.</summary>
    public string EmptyListText =>
        !IsConnected ? "Connect to DOORS to get started."
        : _lastListedRoot.Length == 0 ? "Enter a root folder (or / for the whole database)\nand click \"List modules\"."
        : $"Nothing found under '{_lastListedRoot}'.";

    public bool Recursive
    {
        get => _recursive;
        set => SetProperty(ref _recursive, value);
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

    public DoorsItem? SelectedItem
    {
        get => _selectedItem;
        set => SetProperty(ref _selectedItem, value);
    }

    /// <summary>Rows selected in the grid (multi-select). Set by the view.</summary>
    public IReadOnlyList<DoorsItem> SelectedItems
    {
        get => _selectedItems;
        set
        {
            _selectedItems = value;
            SelectedFormalModules = value.Where(i => i.Type == DoorsItemType.Formal).ToList();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedFormalModules));
            OnPropertyChanged(nameof(ExportModulesText));
            OnPropertyChanged(nameof(CheckQualityText));
            OnPropertyChanged(nameof(TraceabilityText));
        }
    }

    /// <summary>Only formal modules have objects to export.</summary>
    public IReadOnlyList<DoorsItem> SelectedFormalModules { get; private set; } = [];

    public string ExportModulesText => SelectedFormalModules.Count switch
    {
        0 or 1 => "Export module…",
        var n => $"Export {n} modules…",
    };

    public string CheckQualityText => SelectedFormalModules.Count switch
    {
        0 or 1 => "Check quality…",
        var n => $"Check quality of {n} modules…",
    };

    public string TraceabilityText => SelectedFormalModules.Count switch
    {
        0 or 1 => "Traceability…",
        var n => $"Traceability of {n} modules…",
    };

    // Cached in RefreshView(): command CanExecute checks read it very often.
    public int VisibleCount { get; private set; }
    public int ModuleCount { get; private set; }
    public bool HasWarnings => Warnings.Count > 0;

    public string CountText => Items.Count == 0
        ? string.Empty
        : $"Showing {VisibleCount} of {Items.Count} items · {ModuleCount} modules in total";

    private async Task ConnectAsync()
    {
        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        StatusText = SelectedMode.Value == ConnectionMode.Demo
            ? "Connecting to demo data…"
            : "Connecting to DOORS… If DOORS is not running, it will start and ask you to log in.";
        try
        {
            _client = CreateClient(SelectedMode.Value);
            SetSession(await _client.ConnectAsync(_operationCts.Token));
            StatusText = $"Connected: {SessionText}. Enter a root folder and click \"List modules\".";
        }
        catch (Exception ex)
        {
            // The client may still be blocked inside DOORS (e.g. waiting for login);
            // disposing it abandons that call without freezing the window.
            _client?.Dispose();
            _client = null;
            SetSession(null);
            if (ex is OperationCanceledException)
            {
                StatusText = "Connection cancelled.";
            }
            else
            {
                ReportError("Could not connect to DOORS", ex);
            }

            return;
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    private IDoorsClient CreateClient(ConnectionMode mode) => mode switch
    {
        ConnectionMode.Demo => new DemoDoorsClient(),
        _ => new DxlDoorsClient(new ComDxlExecutor())
        {
            ExecutionCycleLimit = CycleLimit,
            // Created on the UI thread, so status updates while waiting for the DOORS login land there too.
            ConnectProgress = new Progress<string>(message => StatusText = message),
        },
    };

    private int CycleLimit => _settings.LimitDxlRunTime ? DxlScripts.DefaultCycleLimit : 0;

    private void Disconnect()
    {
        _client?.Dispose();
        _client = null;
        SetSession(null);
        Items.Clear();
        Warnings.Clear();
        _lastListedRoot = string.Empty;
        RefreshView();
        StatusText = "Disconnected.";
    }

    private async Task ListAsync()
    {
        if (_client is null) return;
        if (string.IsNullOrWhiteSpace(RootPath))
        {
            // Never fall back to scanning the whole database: "/" has to be asked for explicitly.
            StatusText = "Enter a root folder (or / for the whole database) and click \"List modules\".";
            return;
        }

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        var root = DxlScripts.NormalizePath(RootPath);
        RootPath = root;
        StatusText = Recursive
            ? $"Scanning all modules under '{root}'… This can take a while for large databases."
            : $"Listing '{root}'…";
        try
        {
            var listing = await _client.ListItemsAsync(root, Recursive, _operationCts.Token);
            Items.Clear();
            foreach (var item in listing.Items) Items.Add(item);
            Warnings.Clear();
            foreach (var warning in listing.Warnings) Warnings.Add(warning);
            _lastListedRoot = root;
            RememberRootFolder(root);
            RefreshView();
            StatusText = $"Listed '{root}' ({DateTime.Now:HH:mm:ss}).";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Listing cancelled.";
        }
        catch (Exception ex)
        {
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost)
            {
                Disconnect();
            }

            ReportError(lost ? "Connection to DOORS lost" : "Could not list modules", ex, root, ListAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Reads the selected formal modules from DOORS and saves their objects as one JSON file, Excel
    /// workbook or HTML report (the user picks the format in the save dialog).
    /// </summary>
    private async Task ExportModulesAsync()
    {
        var modules = SelectedFormalModules.ToList();
        if (modules.Count == 0 || _client is null) return;
        var skipped = SelectedItems.Count - modules.Count;

        var lastFormat = _settings.ExportFormat;
        var dialog = new SaveFileDialog
        {
            Title = "Export module contents",
            // Same order as ModuleExportFormat, so FilterIndex - 1 is the format.
            Filter = "JSON file (*.json)|*.json|Excel workbook (*.xlsx)|*.xlsx|HTML report (*.html)|*.html",
            FilterIndex = (int)lastFormat + 1,
            FileName = $"{SafeFileName(modules.Count == 1 ? modules[0].Name : "doors_modules")}_{DateTime.Now:yyyyMMdd_HHmm}{lastFormat.Extension()}",
        };
        if (dialog.ShowDialog() != true) return;

        // The file name decides; the chosen file type only when the name has no known extension.
        var path = dialog.FileName;
        var format = ModuleExportFormats.FromPath(path) ?? (ModuleExportFormat)Math.Clamp(dialog.FilterIndex - 1, 0, 2);
        if (ModuleExportFormats.FromPath(path) is null) path += format.Extension();
        if (format != lastFormat)
        {
            _settings.ExportFormat = format;
            _settings.Save();
        }

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        var progress = new Progress<ModuleExportProgress>(p => StatusText = p.Figures
            ? $"Saving figures of module {p.Index} of {p.Total}: {p.ModuleFullName}…"
            : p.Links
                ? $"Reading links of module {p.Index} of {p.Total}: {p.ModuleFullName}…"
                : $"Reading module {p.Index} of {p.Total}: {p.ModuleFullName}…");
        FigureExportOptions? figures = null;
        try
        {
            // Figures go to "<file name>_figures" next to the exported file, one sub-folder per module.
            if (IncludeFigures)
            {
                figures = FigureExportOptions.ForJsonFile(path, FigureConverter.ToPng);
            }

            var results = await ModuleJsonExporter.ReadModulesAsync(_client, modules, progress, _operationCts.Token, figures,
                includeLinks: IncludeLinks);
            var failed = results.Where(r => !r.Succeeded).ToList();

            if (failed.Count == results.Count)
            {
                // Nothing useful to save: explain the (first) reason instead of writing an empty file.
                figures?.DeleteFolder();
                ReportError(results.Count == 1 ? "Could not export the module" : "Could not export the modules",
                    failed[0].Error!, retry: ExportModulesAsync);
                return;
            }

            var figureCount = results.Sum(r => r.Figures.Count);
            if (figures is not null && figureCount == 0)
            {
                figures.DeleteFolder();
            }

            var writeWarnings = await ModuleExportFormats.WriteAsync(format, path, results, _session, DateTimeOffset.Now,
                _operationCts.Token, figuresFolder: figureCount > 0 ? figures!.RelativeRoot : null);

            Warnings.Clear();
            foreach (var w in writeWarnings) Warnings.Add(w);
            foreach (var f in failed) Warnings.Add($"'{f.Module.FullName}' could not be exported: {f.Error!.Message}");
            foreach (var r in results.Where(r => r.Succeeded))
            {
                foreach (var w in r.Content!.Warnings.Concat(r.FigureWarnings).Concat(r.LinkWarnings)) Warnings.Add($"'{r.Module.FullName}': {w}");
            }

            RefreshView();

            var objects = results.Sum(r => r.Content?.Objects.Count ?? 0);
            var counts = figures is null ? $"{objects} objects" : $"{objects} objects, {figureCount} figures";
            if (IncludeLinks) counts += $", {results.Sum(r => r.Links?.Count ?? 0)} links";
            var summary = $"Exported {results.Count - failed.Count} module(s) ({counts}) to {path}";
            if (figureCount > 0) summary += $" · figures in the '{figures!.RelativeRoot}' folder";
            if (failed.Count > 0) summary += $" · {failed.Count} module(s) could not be exported (see warnings)";
            if (results.Any(r => r.FigureWarnings.Count > 0)) summary += " · some figures could not be saved (see warnings)";
            if (writeWarnings.Count > 0) summary += " · some values had to be shortened (see warnings)";
            if (skipped > 0) summary += $" · {skipped} item(s) skipped because they are not formal modules";
            StatusText = summary;
        }
        catch (OperationCanceledException)
        {
            figures?.DeleteFolder();
            StatusText = "Export cancelled; no file was written.";
        }
        catch (Exception ex)
        {
            figures?.DeleteFolder();
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost)
            {
                Disconnect();
            }

            ReportError(lost ? "Connection to DOORS lost" : "Could not export the modules", ex, retry: ExportModulesAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Reads the selected formal modules from DOORS and checks their objects against the quality
    /// rules; the results open in their own window, where other rules can be applied without
    /// reading DOORS again.
    /// </summary>
    private async Task CheckQualityAsync()
    {
        var modules = SelectedFormalModules.ToList();
        if (modules.Count == 0 || _client is null) return;

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        var progress = new Progress<ModuleExportProgress>(p =>
            StatusText = $"Reading module {p.Index} of {p.Total} for the quality check: {p.ModuleFullName}…");
        try
        {
            var results = await ModuleJsonExporter.ReadModulesAsync(_client, modules, progress, _operationCts.Token);
            var failed = results.Where(r => !r.Succeeded).ToList();
            if (failed.Count == results.Count)
            {
                ReportError(results.Count == 1 ? "Could not read the module" : "Could not read the modules",
                    failed[0].Error!, retry: CheckQualityAsync);
                return;
            }

            Warnings.Clear();
            foreach (var f in failed) Warnings.Add($"'{f.Module.FullName}' could not be read for the quality check: {f.Error!.Message}");
            RefreshView();

            var (profile, profileProblem) = LoadQualityProfile();
            var window = new QualityWindow(new QualityViewModel(
                results.Where(r => r.Succeeded).Select(r => r.Content!).ToList(), profile, _settings, profileProblem))
            {
                Owner = Application.Current.MainWindow,
            };
            window.Show();
            StatusText = $"Quality check: {window.ViewModel.Report.Summary}"
                + (failed.Count > 0 ? $" · {failed.Count} module(s) could not be read (see warnings)" : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Quality check cancelled.";
        }
        catch (Exception ex)
        {
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost)
            {
                Disconnect();
            }

            ReportError(lost ? "Connection to DOORS lost" : "Could not check the modules", ex, retry: CheckQualityAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Opens the diagnostics window, which checks the Windows side and, when connected, tries each
    /// DOORS operation once. Modal, so no other DOORS operation runs meanwhile.
    /// </summary>
    private void RunDiagnostics()
    {
        var demo = SelectedMode.Value == ConnectionMode.Demo;
        var root = string.IsNullOrWhiteSpace(RootPath) ? "/" : DxlScripts.NormalizePath(RootPath);
        var module = SelectedFormalModules.FirstOrDefault()?.FullName;
        List<KeyValuePair<string, string>> facts =
        [
            new("App version", AppInfo.Version),
            new("Connection", SelectedMode.Label),
            new("Connected", _session is null ? "No" : SessionText),
            new("Root folder", root),
        ];
        var client = IsConnected ? _client : null;
        var viewModel = new DiagnosticsViewModel(client, new Doors.EnvironmentInspector(demo), new DiagnosticsOptions(root, module), facts);
        new DiagnosticsWindow(viewModel) { Owner = Application.Current.MainWindow }.ShowDialog();

        if (IsConnected && _client is { IsConnected: false })
        {
            Disconnect();
            StatusText = "The connection to DOORS was lost during the diagnostics. Connect again.";
        }
    }

    /// <summary>
    /// Whether writing is unlocked for the connected DOORS. If not, offers the write test, which
    /// unlocks it when every step passes. Demo results are not remembered: they say nothing about DOORS.
    /// </summary>
    private bool EnsureWritingUnlocked(IDoorsClient client, IDoorsWriter writer, DoorsSessionInfo session)
    {
        var key = ModuleUpdater.TargetKey(session);
        if (_verifiedWriteTargets.Contains(key)) return true;

        var viewModel = new WriteTestViewModel(client, writer, session, RootPath);
        var unlocked = new WriteTestWindow(viewModel) { Owner = Application.Current.MainWindow }.ShowDialog() == true;
        if (!viewModel.Passed) return false;

        _verifiedWriteTargets.Add(key);
        if (client is not DemoDoorsClient)
        {
            _settings.VerifiedWriteTargets.Add(key);
            _settings.Save();
        }

        return unlocked;
    }

    /// <summary>
    /// Reads an edited Excel export, compares it with DOORS and shows every change; the window writes
    /// the ones the user confirms.
    /// </summary>
    private async Task UpdateFromExcelAsync()
    {
        if (_client is not IDoorsWriter writer || _client is not { } client || _session is not { } session) return;
        if (!EnsureWritingUnlocked(client, writer, session))
        {
            if (client.IsConnected)
            {
                StatusText = _verifiedWriteTargets.Contains(ModuleUpdater.TargetKey(session))
                    ? "The write test has passed. Click \"Update from Excel…\" to choose a workbook."
                    : "Writing to DOORS stays locked until the write test has passed. Nothing was updated.";
            }
            else
            {
                Disconnect();
                StatusText = "The connection to DOORS was lost during the write test. Connect again.";
            }

            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Choose the edited Excel export",
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
        };
        if (dialog.ShowDialog() != true) return;

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        try
        {
            StatusText = $"Reading {dialog.FileName}…";
            var token = _operationCts.Token;
            var workbook = await Task.Run(() => UpdateWorkbook.Read(dialog.FileName, token), token);
            var plan = await ModuleUpdater.PlanAsync(client, writer, workbook, session,
                new Progress<string>(message => StatusText = message), token);

            Warnings.Clear();
            foreach (var note in plan.Notes) Warnings.Add(note);
            RefreshView();
            if (plan.Items.Count == 0)
            {
                StatusText = "The workbook has no edited values, so there is nothing to update"
                    + (plan.Notes.Count > 0 ? " (see warnings)." : ". Save it in Excel first if you have just edited it.");
                return;
            }

            StatusText = $"{plan.Items.Count} edited value(s) found. Choose the changes to write.";
            var viewModel = new UpdateViewModel(client, writer, session, _verifiedWriteTargets, workbook, plan);
            new UpdateWindow(viewModel) { Owner = Application.Current.MainWindow }.ShowDialog();
            if (!client.IsConnected) Disconnect();
            StatusText = viewModel.Summary;
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled; nothing was changed in DOORS.";
        }
        catch (Exception ex) when (ex is UpdateWorkbookException or IOException or UnauthorizedAccessException)
        {
            StatusText = "Nothing was changed in DOORS.";
            MessageBox.Show(ex.Message, "Update from Excel", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost) Disconnect();
            ReportError(lost ? "Connection to DOORS lost" : "Could not compare the workbook with DOORS", ex, retry: UpdateFromExcelAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Lists the baselines of the selected formal module, lets the user pick two versions, reads
    /// both (and, for the change impact, the current links) and shows the differences.
    /// </summary>
    private async Task CompareBaselinesAsync()
    {
        if (SelectedFormalModules is not [var module] || _client is null) return;

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        var phase = "Could not list the baselines";
        try
        {
            StatusText = $"Reading the baselines of {module.FullName}…";
            var list = await _client.ListBaselinesAsync(module.FullName, _operationCts.Token);
            if (list.Baselines.Count == 0)
            {
                StatusText = $"'{module.Name}' has no baselines to compare.";
                return;
            }

            StatusText = $"{list.Baselines.Count} baseline(s) of {module.FullName}. Choose the versions to compare.";
            var picker = new BaselinePickerViewModel(module, list.Baselines, _settings.IncludeChangeImpact);
            var dialog = new BaselinePickerWindow(picker) { Owner = Application.Current.MainWindow };
            if (dialog.ShowDialog() != true || picker.SelectedFrom is not { } from || picker.SelectedTo is not { } target)
            {
                StatusText = "Comparison cancelled.";
                return;
            }

            if (_settings.IncludeChangeImpact != picker.IncludeImpact)
            {
                _settings.IncludeChangeImpact = picker.IncludeImpact;
                _settings.Save();
            }

            var to = target.Value;
            phase = "Could not compare the versions";
            StatusText = $"Reading {ModuleComparer.Label(from)} of {module.FullName}…";
            var before = await _client.ReadBaselineAsync(module.FullName, from, _operationCts.Token);
            StatusText = $"Reading {ModuleComparer.Label(to).ToLowerInvariant()} of {module.FullName}…";
            var after = to is null
                ? await _client.ReadModuleAsync(module.FullName, _operationCts.Token)
                : await _client.ReadBaselineAsync(module.FullName, to, _operationCts.Token);
            var comparison = ModuleComparer.Compare(before, after, ModuleComparer.Label(from), ModuleComparer.Label(to));

            ChangeImpactReport? impact = null;
            Warnings.Clear();
            foreach (var w in before.Warnings) Warnings.Add($"{comparison.FromLabel}: {w}");
            foreach (var w in after.Warnings) Warnings.Add($"{comparison.ToLabel}: {w}");
            if (picker.IncludeImpact)
            {
                StatusText = $"Reading the links of {module.FullName} for the change impact…";
                try
                {
                    var links = await _client.ReadLinksAsync(module.FullName, openLinkedModules: true, _operationCts.Token);
                    impact = ChangeImpactAnalyzer.Analyze(comparison, links, toIsCurrent: to is null);
                }
                catch (DoorsException ex) when (ex.Kind is not DoorsErrorKind.ConnectionLost)
                {
                    Warnings.Add($"The change impact could not be determined, because the links could not be read: {ex.Message}");
                }
            }

            RefreshView();
            var window = new ComparisonWindow(new ComparisonViewModel(comparison, impact))
            {
                Owner = Application.Current.MainWindow,
            };
            window.Show();
            StatusText = impact is null ? comparison.Summary : $"{comparison.Summary} {impact.Summary}";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Comparison cancelled.";
        }
        catch (Exception ex)
        {
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost)
            {
                Disconnect();
            }

            ReportError(lost ? "Connection to DOORS lost" : phase, ex, retry: CompareBaselinesAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Reads the selected formal modules and their links from DOORS (opening linked modules
    /// read-only) and shows which objects are covered by links; the coverage rule can be changed in
    /// the window without reading DOORS again.
    /// </summary>
    private async Task CheckTraceabilityAsync()
    {
        var modules = SelectedFormalModules.ToList();
        if (modules.Count == 0 || _client is null) return;

        IsBusy = true;
        Error = null;
        _operationCts = new CancellationTokenSource();
        var progress = new Progress<ModuleExportProgress>(p => StatusText = p.Links
            ? $"Reading links of module {p.Index} of {p.Total}: {p.ModuleFullName}…"
            : $"Reading module {p.Index} of {p.Total} for the traceability check: {p.ModuleFullName}…");
        try
        {
            var results = await ModuleJsonExporter.ReadModulesAsync(_client, modules, progress, _operationCts.Token,
                includeLinks: true);
            var failed = results.Where(r => !r.Succeeded).ToList();
            var withoutLinks = results.Where(r => r.Succeeded && r.Links is null).ToList();
            if (failed.Count == results.Count)
            {
                ReportError(results.Count == 1 ? "Could not read the module" : "Could not read the modules",
                    failed[0].Error!, retry: CheckTraceabilityAsync);
                return;
            }

            Warnings.Clear();
            foreach (var f in failed) Warnings.Add($"'{f.Module.FullName}' could not be read for the traceability check: {f.Error!.Message}");
            foreach (var r in results.Where(r => r.Succeeded))
            {
                foreach (var w in r.LinkWarnings) Warnings.Add($"'{r.Module.FullName}': {w}");
            }

            RefreshView();

            var usable = results.Where(r => r.Succeeded && r.Links is not null)
                .Select(r => (r.Content!, new DoorsModuleLinks(r.Content!.FullName, r.Links!, r.LinkWarnings)))
                .ToList();
            if (usable.Count == 0)
            {
                StatusText = "Traceability: no links could be read (see warnings).";
                return;
            }

            var window = new TraceabilityWindow(new TraceabilityViewModel(usable, _settings))
            {
                Owner = Application.Current.MainWindow,
            };
            window.Show();
            StatusText = $"Traceability: {window.ViewModel.Report.Summary}"
                + (failed.Count + withoutLinks.Count > 0 ? $" · {failed.Count + withoutLinks.Count} module(s) left out (see warnings)" : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Traceability check cancelled.";
        }
        catch (Exception ex)
        {
            var lost = ex is DoorsException { Kind: DoorsErrorKind.ConnectionLost };
            if (lost)
            {
                Disconnect();
            }

            ReportError(lost ? "Connection to DOORS lost" : "Could not check traceability", ex, retry: CheckTraceabilityAsync);
        }
        finally
        {
            _operationCts.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    /// <summary>The rules file the user loaded last time, or the built-in rules if there is none or it no longer loads.</summary>
    private (QualityProfile Profile, string? Problem) LoadQualityProfile()
    {
        if (string.IsNullOrWhiteSpace(_settings.QualityRulesPath)) return (QualityProfile.BuiltIn, null);
        try
        {
            return (QualityProfile.Load(_settings.QualityRulesPath), null);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            return (QualityProfile.BuiltIn,
                $"The rules file {_settings.QualityRulesPath} could not be loaded ({ex.Message}); the built-in rules were used.");
        }
    }

    private static string SafeFileName(string name) =>
        string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } s
            ? s
            : "doors";

    /// <summary>
    /// Saves the root folder for the next start. Only successful listings are remembered, so a typo
    /// or a folder that no longer exists doesn't replace the last good one.
    /// </summary>
    private void RememberRootFolder(string root)
    {
        if (_settings.LastRootFolder == root) return;
        _settings.LastRootFolder = root;
        _settings.Save();
    }

    /// <summary>Repeats the operation that failed; reconnects first if the connection is gone.</summary>
    private Task RetryAsync()
    {
        if (!IsConnected) return ConnectAsync();
        return (_retry ?? ListAsync)();
    }

    private void ReportError(string title, Exception ex, string? rootPath = null, Func<Task>? retry = null)
    {
        _retry = retry;
        var context = new List<KeyValuePair<string, string>>
        {
            new("Connection type", SelectedMode.Label),
        };
        if (rootPath is not null) context.Add(new("Root folder", rootPath));
        context.AddRange(EnvironmentInfo.Describe());

        Error = DoorsErrorReport.Create(title, ex, context);
        StatusText = $"{title}: {Error.Reason}";
    }

    private void CopyError()
    {
        if (Error is null) return;
        try
        {
            Clipboard.SetText(Error.ToClipboardText());
            StatusText = "Error details copied to the clipboard.";
        }
        catch (Exception ex)
        {
            ShowError("Clipboard error", ex);
        }
    }

    private async Task BrowseIntoAsync()
    {
        if (SelectedItem is not { IsModule: false } folder) return;
        RootPath = folder.FullName;
        await ListAsync();
    }

    private async Task GoUpAsync()
    {
        var root = DxlScripts.NormalizePath(RootPath);
        var index = root.LastIndexOf('/');
        RootPath = index <= 0 ? "/" : root[..index];
        await ListAsync();
    }

    private void Export()
    {
        var safeName = string.Join("_", (_lastListedRoot.Trim('/') is { Length: > 0 } r ? r : "doors")
            .Split(Path.GetInvalidFileNameChars().Append('/').ToArray(), StringSplitOptions.RemoveEmptyEntries));
        var dialog = new SaveFileDialog
        {
            Title = "Export module list",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"{safeName}_modules_{DateTime.Now:yyyyMMdd_HHmm}.csv",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            CsvExporter.Write(dialog.FileName, ItemsView.Cast<DoorsItem>(), ListSeparator());
            StatusText = $"Exported {VisibleCount} items to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            ShowError("Export error", ex);
        }
    }

    /// <summary>Excel splits CSV columns on the Windows list separator ("," for English, ";" for e.g. Turkish).</summary>
    private static char ListSeparator() =>
        CultureInfo.CurrentCulture.TextInfo.ListSeparator is { Length: 1 } separator ? separator[0] : ',';

    private void CopyPath()
    {
        if (SelectedItem is null) return;
        try
        {
            Clipboard.SetText(SelectedItem.FullName);
            StatusText = $"Copied to clipboard: {SelectedItem.FullName}";
        }
        catch (Exception ex)
        {
            ShowError("Clipboard error", ex);
        }
    }

    private bool FilterItem(object obj)
    {
        if (obj is not DoorsItem item) return false;

        var typeMatches = SelectedFilter.Value switch
        {
            ItemFilter.AllModules => item.IsModule,
            ItemFilter.Formal => item.Type == DoorsItemType.Formal,
            ItemFilter.Link => item.Type == DoorsItemType.Link,
            ItemFilter.Descriptive => item.Type == DoorsItemType.Descriptive,
            ItemFilter.FoldersAndProjects => !item.IsModule,
            _ => true,
        };
        if (!typeMatches) return false;

        var text = FilterText.Trim();
        if (text.Length == 0) return true;

        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return new[] { item.Name, item.FullName, item.Description, item.UniqueId }
            .Any(v => compare.IndexOf(v, text, CompareOptions.IgnoreCase) >= 0);
    }

    private void RefreshView()
    {
        ItemsView.Refresh();
        VisibleCount = ItemsView.Cast<object>().Count();
        ModuleCount = Items.Count(i => i.IsModule);
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(ModuleCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void SetSession(DoorsSessionInfo? session)
    {
        _session = session;
        OnPropertyChanged(nameof(EmptyListText));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(CanChangeMode));
        OnPropertyChanged(nameof(SessionText));
    }

    private static void ShowError(string title, Exception ex)
    {
        var message = ex is InvalidOperationException ? ex.Message : $"Unexpected error: {ex.Message}";
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void Dispose()
    {
        _operationCts?.Cancel();
        _client?.Dispose();
        _client = null;
    }
}
