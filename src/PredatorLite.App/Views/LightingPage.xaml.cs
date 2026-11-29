using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PredatorLite.App.ViewModels;

namespace PredatorLite.App.Views;

public sealed partial class LightingPage : Page
{
    public LightingPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public MainViewModel ViewModel { get; }

    public static string FormatLevel(int value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value} / 5");

    private void ZoneColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            (button.Tag as LightingZoneViewModel ?? button.DataContext as LightingZoneViewModel) is { } zone)
        {
            ViewModel.PickZoneColorCommand.Execute(zone);
        }
    }
}
