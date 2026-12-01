using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PredatorLite.App.ViewModels;

namespace PredatorLite.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loaded;
    private bool _bindingsPaused;
    private bool _handlingRunAtStartup;
    private bool _savingPreferences;
    private bool _preferencesDirty;

    public SettingsPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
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
        _ = ViewModel.EnsureServicesLoadedAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        Bindings.StopTracking();
        _bindingsPaused = true;
    }

    private async void RunAtStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded ||
            _handlingRunAtStartup ||
            sender is not ToggleSwitch toggle ||
            toggle.IsOn == ViewModel.RunAtStartup)
        {
            return;
        }

        _handlingRunAtStartup = true;
        toggle.IsEnabled = false;
        try
        {
            await ViewModel.SetRunAtStartupCommand.ExecuteAsync(toggle.IsOn);
        }
        finally
        {
            toggle.IsEnabled = true;
            _handlingRunAtStartup = false;
        }
    }

    private async void Preference_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
        {
            return;
        }

        if (_savingPreferences)
        {
            _preferencesDirty = true;
            return;
        }

        _savingPreferences = true;
        try
        {
            do
            {
                _preferencesDirty = false;
                await ViewModel.SavePreferencesCommand.ExecuteAsync(null);
            }
            while (_preferencesDirty);
        }
        finally
        {
            _savingPreferences = false;
        }
    }
}
