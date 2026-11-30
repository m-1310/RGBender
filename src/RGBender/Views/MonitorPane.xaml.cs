using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace RGBender;

public partial class MonitorPane : UserControl
{
    private readonly ObservableCollection<SensorRow> rows = [];
    private readonly ICollectionView view;
    private readonly Dictionary<string, SensorRow> byId = new(StringComparer.Ordinal);
    private readonly HardwareMonitor monitor = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool reading;
    private bool closed;

    public MonitorPane()
    {
        InitializeComponent();
        view = CollectionViewSource.GetDefaultView(rows);
        view.GroupDescriptions?.Add(new PropertyGroupDescription(nameof(SensorRow.Family)));
        view.GroupDescriptions?.Add(new PropertyGroupDescription(nameof(SensorRow.Device)));
        view.Filter = item => item is SensorRow row && row.Matches(SensorFilter.Text);
        GroupedSensors.ItemsSource = view.Groups;
        timer.Tick += async (_, _) => await RefreshAsync();
    }

    private void PaneLoaded(object sender, RoutedEventArgs e) => UpdateSampling();

    private void PaneUnloaded(object sender, RoutedEventArgs e) => timer.Stop();

    private void PaneVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateSampling();

    internal void UpdateSampling()
    {
        if (closed || !IsLoaded || !IsVisible || Window.GetWindow(this)?.WindowState == WindowState.Minimized)
        {
            timer.Stop();
            return;
        }

        if (timer.IsEnabled)
            return;

        timer.Start();
        _ = RefreshAsync();
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (view is null)
            return;

        Tag = !string.IsNullOrWhiteSpace(SensorFilter.Text);
        view.Refresh();
    }

    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        foreach (SensorRow row in rows)
            row.Reset();
    }

    private async Task RefreshAsync()
    {
        if (reading || closed || !timer.IsEnabled)
            return;

        reading = true;
        if (byId.Count == 0)
            SampleStatus.Text = "Reading sensors…";

        try
        {
            var samples = await Task.Run(monitor.Sample);
            if (closed)
                return;

            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sample in samples)
            {
                if (!present.Add(sample.Id))
                    continue;

                if (byId.TryGetValue(sample.Id, out SensorRow? row))
                    row.Record(sample.Value);
                else
                {
                    row = new SensorRow(sample);
                    byId.Add(sample.Id, row);
                    rows.Add(row);
                }
            }

            foreach ((string id, SensorRow row) in byId)
            {
                if (!present.Contains(id))
                    row.SetUnavailable();
            }

            SampleStatus.Text = samples.Count == 0 ? "No readings available" : $"{present.Count} live sensors";
            bool fanAvailable = samples.Any(sample => sample.Unit == "RPM");
            bool cpuTempAvailable = samples.Any(sample => sample.Family == "CPU" && sample.Unit == "°C");
            Availability.Text = (fanAvailable, cpuTempAvailable) switch
            {
                (true, true) => "Min and max are tracked while this app is open.",
                (false, true) => "Fan RPM is unavailable. Min and max are tracked while this app is open.",
                (true, false) => "CPU temperature is unavailable. Min and max are tracked while this app is open.",
                _ => "CPU temperature and fan RPM are unavailable. Min and max are tracked while this app is open."
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception)
        {
            if (!closed)
                SampleStatus.Text = "Sensor access is unavailable";
        }
        finally
        {
            reading = false;
        }
    }

    internal void Close()
    {
        closed = true;
        timer.Stop();
        _ = Task.Run(monitor.Dispose);
    }

    private sealed class SensorRow(SensorSample sample) : INotifyPropertyChanged
    {
        private float? current = sample.Value;
        private float min = sample.Value;
        private float max = sample.Value;

        public string Family => sample.Family;
        public string Device => sample.Device;
        public string Name => sample.Name;
        public string Current => current is float val ? Format(val) : "Unavailable";
        public string Minimum => Format(min);
        public string Maximum => Format(max);

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Matches(string query) =>
            string.IsNullOrWhiteSpace(query) || Device.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
            Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) || sample.Family.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
            sample.Unit.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);

        public void Record(float value)
        {
            if (current == value)
                return;

            current = value;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            Notify();
        }

        public void SetUnavailable()
        {
            if (current is not null)
            {
                current = null;
                Notify();
            }
        }

        public void Reset()
        {
            if (current is float value)
            {
                min = max = value;
                Notify();
            }
        }

        private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

        private string Format(float amount)
        {
            if (sample.Unit == "B/s")
            {
                if (Math.Abs(amount) >= 1048576)
                    return $"{amount / 1048576:N1} MiB/s";
                if (Math.Abs(amount) >= 1024)
                    return $"{amount / 1024:N1} KiB/s";
            }

            string number = amount.ToString(sample.Unit is "RPM" or "MHz" ? "N0" : "0.##", CultureInfo.CurrentCulture);
            return sample.Unit.Length == 0 ? number : $"{number} {sample.Unit}";
        }
    }
}
