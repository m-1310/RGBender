using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace RGBender;

public partial class App : Application
{
    private readonly SettingsStore store = new();
    private Mutex? instanceLock;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? activationWait;
    internal LightingEngine Engine { get; } = new();
    internal AppPreferences Preferences { get; private set; } = new();
    internal string? PreferencesWarning { get; private set; }
    internal bool StartInTray { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RGBender.Activate");
        instanceLock = new Mutex(true, @"Local\RGBender", out bool firstInstance);
        if (!firstInstance)
        {
            if (!e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase))
                activation.Set();
            Shutdown();
            return;
        }

        try { Preferences = store.LoadPreferences(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { PreferencesWarning = $"Could not load settings. {ex.Message}"; }

        try { AppMaintenance.UpgradeStartupCommand(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { PreferencesWarning ??= $"Could not update Windows startup. {ex.Message}"; }

        Appearance.Apply(Resources, Preferences.Theme);
        StartInTray = e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase) && Preferences.KeepInTray;
        activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) =>
            Dispatcher.InvokeAsync(() => (MainWindow as MainWindow)?.ShowFromTray()), null, Timeout.Infinite, false);
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        if (!StartInTray)
            window.Show();
        _ = window.InitializeAsync();
    }

    internal void SavePreferences(AppPreferences next)
    {
        if (next == Preferences)
            return;
        store.SavePreferences(next);
        if (next.Theme != Preferences.Theme)
        {
            Appearance.Apply(Resources, next.Theme);
            if (MainWindow is { } window)
                WindowFrame.Apply(window, next.Theme);
        }
        Preferences = next;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        (MainWindow as MainWindow)?.HandleSessionEnding();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationWait?.Unregister(null);
        activation?.Dispose();
        Engine.Dispose();
        instanceLock?.Dispose();
        base.OnExit(e);
    }
}
