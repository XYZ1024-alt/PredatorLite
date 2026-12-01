using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PredatorLite.App.ViewModels;

namespace PredatorLite.App.Views;

public sealed partial class MonitorPage : Page
{
    private bool _loaded;
    private bool _bindingsPaused;

    public MonitorPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public MainViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_bindingsPaused)
        {
            _bindingsPaused = false;
            Bindings.Update();
        }

        _loaded = true;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        Bindings.StopTracking();
        _bindingsPaused = true;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_loaded)
        {
            Bindings.Update();
        }
    }
}
