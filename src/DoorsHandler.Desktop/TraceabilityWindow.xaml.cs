using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class TraceabilityWindow : Window
{
    public TraceabilityWindow(TraceabilityViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    public TraceabilityViewModel ViewModel { get; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }
}
