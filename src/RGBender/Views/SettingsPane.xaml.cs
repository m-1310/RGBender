using Microsoft.Win32;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RGBender;

public partial class SettingsPane : UserControl
{
    private bool loading;
    private bool changingProfile;
    private readonly SettingsStore settings = new();
    public SettingsPane()
    {
        InitializeComponent();
        VersionText.Text = $"RGBender {AppMaintenance.Version.ToString(3)}";
    }

    private void PaneLoaded(object sender, RoutedEventArgs e)
    {
        var preferences = ((App)Application.Current).Preferences;
        loading = true;
        Theme.SelectedIndex = preferences.Theme == AppTheme.Light ? 1 : 0;
        KeepInTray.IsChecked = preferences.KeepInTray;
        FanBlackout.IsChecked = preferences.FanBlackout;
        loading = false;
        try { StartAtSignIn.IsChecked = AppMaintenance.LaunchAtSignIn; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Status.Text = ex.Message; }
        try { RefreshProfiles((SavedProfiles.SelectedItem as LightingPreset)?.Name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ProfileStatus.Text = ex.Message; }
    }

    private void AppearanceChanged(object sender, RoutedEventArgs e)
    {
        if (loading || !IsLoaded || FanBlackout is null || KeepInTray is null)
            return;

        var app = (App)Application.Current;
        try
        {
            app.SavePreferences(app.Preferences with
            {
                Theme = Theme.SelectedIndex == 1 ? AppTheme.Light : AppTheme.Dark,
                KeepInTray = KeepInTray.IsChecked == true,
                FanBlackout = FanBlackout.IsChecked == true
            });
            (Window.GetWindow(this) as MainWindow)?.UpdateTray();
            Status.Text = "Preferences saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Status.Text = ex.Message; }
    }

    private void StartupClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            AppMaintenance.LaunchAtSignIn = StartAtSignIn.IsChecked == true;
            Status.Text = StartAtSignIn.IsChecked == true ? "Windows startup enabled." : "Windows startup disabled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartAtSignIn.IsChecked = StartAtSignIn.IsChecked != true;
            Status.Text = ex.Message;
        }
    }

    private void RefreshProfiles(string? selected)
    {
        var profiles = settings.LoadPresets();
        SavedProfiles.ItemsSource = profiles;
        SavedProfiles.SelectedItem = profiles.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Name, selected)) ?? profiles.FirstOrDefault();
        UpdateProfileControls();
    }

    private void ProfileSelected(object sender, SelectionChangedEventArgs e) => UpdateProfileControls();

    private void UpdateProfileControls()
    {
        bool canSelect = !changingProfile && SavedProfiles.SelectedItem is LightingPreset;
        RestoreProfile.IsEnabled = RemoveProfile.IsEnabled = canSelect;
        SaveProfile.IsEnabled = ProfileName.IsEnabled = SavedProfiles.IsEnabled = !changingProfile;
    }

    private void SaveProfileClicked(object sender, RoutedEventArgs e)
    {
        string name = ProfileName.Text.Trim();
        if (name.Length == 0)
        {
            ProfileStatus.Text = "Enter a profile name.";
            return;
        }
        if (Window.GetWindow(this) is not MainWindow { CanChangeProfiles: true } window)
        {
            ProfileStatus.Text = "Wait for the current lighting change to finish.";
            return;
        }

        try
        {
            if (settings.LoadPresets().Any(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Name, name)) &&
                MessageBox.Show(window, $"Replace the saved lighting in {name}?", "Save lighting profile",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            settings.SavePreset(window.CaptureLightingProfile(name));
            RefreshProfiles(name);
            ProfileName.Clear();
            ProfileStatus.Text = $"Saved {name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ProfileStatus.Text = ex.Message; }
    }

    private async void RestoreProfileClicked(object sender, RoutedEventArgs e)
    {
        if (SavedProfiles.SelectedItem is not LightingPreset preset || Window.GetWindow(this) is not MainWindow window)
            return;

        changingProfile = true;
        UpdateProfileControls();
        ProfileStatus.Text = $"Restoring {preset.Name}…";
        try { ProfileStatus.Text = await window.RestoreLightingProfileAsync(preset); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ProfileStatus.Text = ex.Message; }
        finally
        {
            changingProfile = false;
            UpdateProfileControls();
        }
    }

    private void RemoveProfileClicked(object sender, RoutedEventArgs e)
    {
        if (SavedProfiles.SelectedItem is not LightingPreset preset ||
            MessageBox.Show(Window.GetWindow(this), $"Remove the saved profile {preset.Name}?",
                "Remove lighting profile", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            settings.RemovePreset(preset.Name);
            RefreshProfiles(null);
            ProfileStatus.Text = $"Removed {preset.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ProfileStatus.Text = ex.Message; }
    }

    private void InstallClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "RGBender installers (*.msi)|*.msi", CheckFileExists = true };
        Window window = Window.GetWindow(this);
        if (picker.ShowDialog(window) != true)
            return;
        try
        {
            AppMaintenance.LaunchInstaller(picker.FileName);
            (window as MainWindow)?.RequestExit();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            UpdateStatus.Text = ex.Message;
        }
    }
}
