using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class ComparisonWindow : Window
{
    public ComparisonWindow(ComparisonViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    public ComparisonViewModel ViewModel { get; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }
}
