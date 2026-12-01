using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PredatorLite.App.ViewModels;

namespace PredatorLite.App.Views;

public sealed partial class LightingPage : Page
{
    private bool _bindingsPaused;

    public LightingPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public MainViewModel ViewModel { get; }

    public static string FormatLevel(int value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value} / 5");

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_bindingsPaused)
        {
            _bindingsPaused = false;
            Bindings.Update();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Bindings.StopTracking();
        _bindingsPaused = true;
    }

    private void ZoneColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            (button.Tag as LightingZoneViewModel ?? button.DataContext as LightingZoneViewModel) is { } zone)
        {
            ViewModel.PickZoneColorCommand.Execute(zone);
        }
    }
}
