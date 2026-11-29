using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace RGBender;

internal sealed class LightingEngine : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private Process? process;
    private OpenRgbClient? client;
    private bool disposed;

    public async Task<OpenRgbClient> ConnectAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process is { HasExited: false } && client is not null)
                return client;

            process?.Dispose();
            process = null;
            client = null;
            string engine = Path.Combine(AppContext.BaseDirectory, "engine");
            string executable = Path.Combine(engine, "OpenRGB.exe");
            if (!File.Exists(executable))
                throw new IOException("The lighting engine is missing. Install the complete RGBender package.");

            string config = Path.Combine(SettingsStore.DirectoryPath, "lighting-engine-fans");
            Directory.CreateDirectory(config);
            string configFile = Path.Combine(config, "OpenRGB.json");
            if (!File.Exists(configFile))
                File.Copy(Path.Combine(engine, "detectors.json"), configFile);

            int port;
            var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            try { port = ((IPEndPoint)reservation.LocalEndpoint).Port; }
            finally { reservation.Stop(); }

            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = engine,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            foreach (string arg in new[] { "--server", "--server-host", "127.0.0.1", "--server-port",
                         port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--noautoconnect", "--config", config })
                start.ArgumentList.Add(arg);

            process = Process.Start(start) ?? throw new IOException("The lighting engine did not start.");
            try
            {
                var endpoint = new OpenRgbClient(port);
                await Task.Delay(1500, token);
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    if (process.HasExited)
                        break;
                    try
                    {
                        _ = await endpoint.DiscoverAsync(token);
                        client = endpoint;
                        return endpoint;
                    }
                    catch (SocketException)
                    {
                        await Task.Delay(300, token);
                    }
                }

                throw new IOException("The lighting engine could not start. Close other RGB controllers and try again.");
            }
            catch
            {
                StopProcess();
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void StopProcess()
    {
        client = null;
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    public void Dispose()
    {
        disposed = true;
        StopProcess();
    }
}
