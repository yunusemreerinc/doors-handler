using System.ComponentModel;
using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class WriteTestWindow : Window
{
    private readonly WriteTestViewModel _viewModel;

    public WriteTestWindow(WriteTestViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Confirmed += () => DialogResult = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    /// <summary>The window stays open until the running step has finished, so no write is left unattended.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsRunning)
        {
            e.Cancel = true;
            _viewModel.CancelRun();
        }

        base.OnClosing(e);
    }
}
