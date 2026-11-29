using LibreHardwareMonitor.Hardware;
using System.IO;
using System.Management;

namespace RGBender;

internal sealed record SensorSample(string Id, string Device, string Family, string Name, string Unit, float Value);

internal sealed class HardwareMonitor : IDisposable
{
    private readonly object gate = new();
    private Computer? computer;

    public IReadOnlyList<SensorSample> Sample()
    {
        lock (gate)
        {
            if (computer is null)
            {
                var next = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsStorageEnabled = true,
                    IsMotherboardEnabled = true,
                    IsNetworkEnabled = true,
                    IsPsuEnabled = true,
                    IsBatteryEnabled = true
                };
                next.Open();
                computer = next;
            }

            var samples = new List<SensorSample>();
            foreach (IHardware hardware in computer.Hardware)
                Collect(hardware, FamilyOf(hardware.HardwareType), hardware.Name, samples);

            CollectWindowsVolumes(samples);
            return samples;
        }
    }

    private static void Collect(IHardware hardware, string family, string device, List<SensorSample> samples)
    {
        try
        {
            hardware.Update();
            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.Value is { } value && float.IsFinite(value) && IsUsableReading(family, sensor.SensorType, value))
                    samples.Add(new SensorSample(sensor.Identifier.ToString(), device, family, sensor.Name,
                        UnitOf(sensor.SensorType), value));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // An unavailable device should not suppress data from the rest of the machine.
        }

        foreach (IHardware part in hardware.SubHardware)
            Collect(part, family, $"{device} / {part.Name}", samples);
    }

    private static bool IsUsableReading(string family, SensorType type, float value)
    {
        // On unsupported processors the provider can return zero for uninitialized MSR readings.
        return family != "CPU" || value > 0 || type is not (SensorType.Clock or SensorType.Power or SensorType.Temperature);
    }

    private static void CollectWindowsVolumes(List<SensorSample> samples)
    {
        const float gibibyte = 1024f * 1024 * 1024;
        foreach (DriveInfo volume in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
        {
            try
            {
                long total = volume.TotalSize;
                long free = volume.TotalFreeSpace;
                if (total <= 0)
                    continue;

                string device = $"Volume {volume.Name.TrimEnd('\\')}";
                string key = $"windows/volume/{volume.Name}";
                samples.Add(new SensorSample($"{key}/capacity", device, "Storage", "Capacity", "GiB", total / gibibyte));
                samples.Add(new SensorSample($"{key}/free", device, "Storage", "Free space", "GiB", free / gibibyte));
                samples.Add(new SensorSample($"{key}/usage", device, "Storage", "Used space", "%", 100 * (total - free) / (float)total));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A drive can be removed or become inaccessible between enumeration and the sample.
            }
        }

        try
        {
            using var search = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT Name, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_LogicalDisk");
            search.Options.Timeout = TimeSpan.FromSeconds(1);
            using ManagementObjectCollection results = search.Get();
            foreach (ManagementObject data in results)
            {
                using (data)
                {
                    if (data["Name"] is not string name || name == "_Total")
                        continue;

                    if (data["DiskReadBytesPersec"] is ulong read)
                        samples.Add(new SensorSample($"windows/disk/{name}/read", $"Volume {name}", "Storage", "Read rate", "B/s", read));
                    if (data["DiskWriteBytesPersec"] is ulong write)
                        samples.Add(new SensorSample($"windows/disk/{name}/write", $"Volume {name}", "Storage", "Write rate", "B/s", write));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Volume capacity remains available when performance counters are not exposed.
        }
    }

    private static string FamilyOf(HardwareType type) => type.ToString() switch
    {
        "Cpu" => "CPU",
        "GpuNvidia" or "GpuAmd" or "GpuIntel" => "GPU",
        "Memory" => "Memory",
        "Storage" => "Storage",
        "Network" => "Network",
        "Motherboard" or "SuperIO" or "EmbeddedController" => "Motherboard",
        "Psu" => "Power",
        "Battery" => "Battery",
        _ => type.ToString()
    };

    private static string UnitOf(SensorType type) => type.ToString() switch
    {
        "Voltage" => "V",
        "Current" => "A",
        "Clock" => "MHz",
        "Temperature" => "°C",
        "Load" or "Level" or "Control" or "Humidity" => "%",
        "Fan" => "RPM",
        "Flow" => "L/h",
        "Power" => "W",
        "Data" => "GB",
        "SmallData" => "MB",
        "Throughput" => "B/s",
        "Frequency" => "Hz",
        "TimeSpan" => "s",
        "Energy" => "mWh",
        "Conductivity" => "µS/cm",
        "Noise" => "dBA",
        _ => ""
    };

    public void Dispose()
    {
        lock (gate)
        {
            computer?.Close();
            computer = null;
        }
    }
}
