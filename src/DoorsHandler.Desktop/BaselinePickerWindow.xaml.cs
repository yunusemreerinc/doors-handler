using System.Windows;
using DoorsHandler.Desktop.Theming;
using DoorsHandler.Desktop.ViewModels;

namespace DoorsHandler.Desktop;

public partial class BaselinePickerWindow : Window
{
    public BaselinePickerWindow(BaselinePickerViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Confirmed += () => DialogResult = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }
}
