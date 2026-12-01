using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace RGBender;

public partial class SettingsPane
{
    private UpdateOffer? updateOffer;
    private string? verifiedPackage;
    private CancellationTokenSource? updateOperation;

    private async void CheckUpdatesClicked(object sender, RoutedEventArgs e)
    {
        await RunUpdateOperationAsync(async operation =>
        {
            updateOffer = null;
            verifiedPackage = null;
            RefreshUpdateControls();
            UpdateStatus.Text = "Checking GitHub for updates…";

            updateOffer = await ReleaseUpdates.GitHub.CheckAsync(AppMaintenance.Version,
                RuntimeInformation.ProcessArchitecture, operation.Token);
            UpdateStatus.Text = updateOffer.Availability switch
            {
                UpdateAvailability.Available when updateOffer.Installer is null =>
                    $"RGBender {updateOffer.Version} is available. This release has no verified installer for this PC.",
                UpdateAvailability.Available => $"RGBender {updateOffer.Version} is available.",
                UpdateAvailability.Current => "You’re on the latest stable version.",
                _ => "There is no stable release on GitHub yet."
            };
        });
    }

    private async void DownloadUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (updateOffer is not { Version: { } version, Installer: { } installer })
            return;

        await RunUpdateOperationAsync(async operation =>
        {
            UpdateStatus.Text = $"Downloading RGBender {version}…";
            UpdateProgress.Value = 0;
            UpdateProgress.Visibility = Visibility.Visible;
            var progress = new Progress<int>(percent =>
            {
                if (updateOperation == operation && !operation.IsCancellationRequested)
                    UpdateProgress.Value = percent;
            });

            verifiedPackage = await ReleaseUpdates.GitHub.DownloadAsync(installer, version, progress, operation.Token);
            UpdateStatus.Text = "Installer verified. Run it when you’re ready.";
        });
    }

    private async void RunUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (verifiedPackage is not { } package ||
            updateOffer is not { Version: { } version, Installer: { } installer } ||
            Window.GetWindow(this) is not MainWindow window)
            return;

        await RunUpdateOperationAsync(async operation =>
        {
            UpdateStatus.Text = "Verifying the installer…";
            try
            {
                await ReleaseUpdates.VerifyAsync(package, installer, version, operation.Token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
            {
                verifiedPackage = null;
                throw;
            }

            operation.Token.ThrowIfCancellationRequested();
            AppMaintenance.LaunchInstaller(package);
            window.RequestExit();
        });
    }

    private void ViewReleaseClicked(object sender, RoutedEventArgs e)
    {
        if (updateOffer?.ReleasePage is not { } release)
            return;

        try
        {
            using Process? browser = Process.Start(new ProcessStartInfo(release.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            UpdateStatus.Text = ex.Message;
        }
    }

    private void CancelUpdateClicked(object sender, RoutedEventArgs e)
    {
        updateOperation?.Cancel();
        CancelUpdate.IsEnabled = false;
        UpdateStatus.Text = "Canceling…";
    }

    private async Task RunUpdateOperationAsync(Func<CancellationTokenSource, Task> work)
    {
        if (updateOperation is not null || Window.GetWindow(this) is not MainWindow window)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(window.ClosingToken);
        updateOperation = operation;
        RefreshUpdateControls();
        try
        {
            await work(operation);
        }
        catch (OperationCanceledException)
        {
            UpdateStatus.Text = operation.IsCancellationRequested ? "Update canceled." : "The update request timed out. Try again.";
        }
        catch (HttpRequestException)
        {
            UpdateStatus.Text = "Could not reach GitHub. Check your connection and try again.";
        }
        catch (JsonException)
        {
            UpdateStatus.Text = "GitHub returned unreadable release information. Try again.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            UpdateStatus.Text = ex.Message;
        }
        finally
        {
            updateOperation = null;
            UpdateProgress.Visibility = Visibility.Collapsed;
            RefreshUpdateControls();
        }
    }

    private void RefreshUpdateControls()
    {
        bool busy = updateOperation is not null;
        CheckUpdates.IsEnabled = OpenLocalInstaller.IsEnabled = !busy;
        DownloadUpdate.Visibility = updateOffer?.Installer is not null && verifiedPackage is null
            ? Visibility.Visible : Visibility.Collapsed;
        DownloadUpdate.IsEnabled = !busy;
        RunUpdate.Visibility = verifiedPackage is not null ? Visibility.Visible : Visibility.Collapsed;
        RunUpdate.IsEnabled = !busy;
        ViewRelease.Visibility = updateOffer?.ReleasePage is not null ? Visibility.Visible : Visibility.Collapsed;
        CancelUpdate.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelUpdate.IsEnabled = busy;
    }
}
