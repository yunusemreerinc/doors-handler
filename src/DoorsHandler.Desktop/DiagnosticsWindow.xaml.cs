using System.ComponentModel;
using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class DiagnosticsWindow : Window
{
    private readonly DiagnosticsViewModel _viewModel;

    public DiagnosticsWindow(DiagnosticsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.RunAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    /// <summary>Closing while the checks run cancels them; the window closes once DOORS has answered.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsRunning)
        {
            e.Cancel = true;
            _viewModel.CancelRun();
            _viewModel.PropertyChanged += CloseWhenDone;
        }

        base.OnClosing(e);
    }

    private void CloseWhenDone(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DiagnosticsViewModel.IsRunning) || _viewModel.IsRunning) return;
        _viewModel.PropertyChanged -= CloseWhenDone;
        Dispatcher.BeginInvoke(Close);
    }
}
