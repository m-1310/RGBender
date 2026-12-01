using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RGBender;

internal static class AppMaintenance
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "RGBender";
    private static readonly Guid UpgradeCode = new("2B7A809B-C40F-4B2C-9267-A58952068E44");

    public static Version Version => typeof(App).Assembly.GetName().Version ?? new Version(0, 0);

    public static bool LaunchAtSignIn
    {
        get
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunKey);
            return run?.GetValue(RunName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        set
        {
            using RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (!value)
            {
                run.DeleteValue(RunName, throwOnMissingValue: false);
                return;
            }

            string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "RGBender", "RGBender.exe");
            if (!File.Exists(executable))
                executable = Environment.ProcessPath ?? throw new IOException("The RGBender executable could not be located.");
            if (!Path.GetFileName(executable).Equals("RGBender.exe", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Use an installed or published build to enable Windows startup.");
            run.SetValue(RunName, $"\"{executable}\" --startup", RegistryValueKind.String);
        }
    }

    internal static void UpgradeStartupCommand()
    {
        using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (run?.GetValue(RunName) is not string command || Environment.ProcessPath is not { } path)
            return;

        string oldCommand = $"\"{path}\"";
        if (command.Equals(oldCommand, StringComparison.OrdinalIgnoreCase))
            run.SetValue(RunName, $"{oldCommand} --startup", RegistryValueKind.String);
    }

    public static void ValidateInstaller(string package, Version? expected = null)
    {
        if (!string.Equals(Path.GetExtension(package), ".msi", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Select an RGBender MSI installer.");

        ThrowOnError(MsiOpenDatabase(package, 0, out uint database));
        try
        {
            if (!Guid.TryParse(ReadProperty(database, "UpgradeCode"), out Guid code) || code != UpgradeCode ||
                !System.Version.TryParse(ReadProperty(database, "ProductVersion"), out Version? candidate) ||
                !string.Equals(ReadProperty(database, "ProductName"), "RGBender", StringComparison.Ordinal))
                throw new IOException("That file is not an RGBender installer.");

            if (expected is not null && candidate != expected)
                throw new InvalidDataException("The installer version does not match the GitHub release.");

            if (candidate < new Version(Version.Major, Version.Minor, Math.Max(0, Version.Build)))
                throw new IOException("Choose the current or a newer RGBender installer.");
        }
        finally
        {
            MsiCloseHandle(database);
        }

    }

    public static void LaunchInstaller(string package)
    {
        ValidateInstaller(package);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = true };
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(package);
        using Process process = Process.Start(start) ?? throw new IOException("Windows Installer could not be started.");
    }

    private static string ReadProperty(uint database, string property)
    {
        ThrowOnError(MsiDatabaseOpenView(database, $"SELECT `Value` FROM `Property` WHERE `Property` = '{property}'", out uint view));
        try
        {
            ThrowOnError(MsiViewExecute(view, 0));
            if (MsiViewFetch(view, out uint record) != 0)
                return "";
            try
            {
                uint length = 255;
                var buffer = new StringBuilder((int)length);
                ThrowOnError(MsiRecordGetString(record, 1, buffer, ref length));
                return buffer.ToString();
            }
            finally { MsiCloseHandle(record); }
        }
        finally { MsiCloseHandle(view); }
    }

    private static void ThrowOnError(uint error)
    {
        if (error != 0)
            throw new Win32Exception((int)error);
    }

    [DllImport("msi.dll", EntryPoint = "MsiOpenDatabaseW", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, nint persist, out uint database);

    [DllImport("msi.dll", EntryPoint = "MsiDatabaseOpenViewW", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);

    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);

    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);

    [DllImport("msi.dll", EntryPoint = "MsiRecordGetStringW", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder text, ref uint length);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
