using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PredatorLite.App.ViewModels;

namespace PredatorLite.App.Views;

public sealed partial class MonitorPage : Page
{
    public MonitorPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ActualThemeChanged += OnActualThemeChanged;
    }

    public MainViewModel ViewModel { get; }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => Bindings.Update();
}
