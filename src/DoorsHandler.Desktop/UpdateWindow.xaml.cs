using System.ComponentModel;
using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class UpdateWindow : Window
{
    private readonly UpdateViewModel _viewModel;

    public UpdateWindow(UpdateViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    /// <summary>Writing can't be interrupted halfway, so the window stays open until its outcome is known.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsWriting) e.Cancel = true;
        base.OnClosing(e);
    }
}
