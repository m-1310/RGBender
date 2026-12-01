using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RGBender;

internal sealed class MusicCapture : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly MusicColors colors = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Task? recording;
    private Exception? failure;
    private double bass;
    private double dc;

    public async Task StartAsync(CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recording = Task.Run(() => CaptureAsync(ready, stop.Token));
        await ready.Task.WaitAsync(token);
    }

    public LightingSyncFrame ReadFrame()
    {
        if (Volatile.Read(ref failure) is { } error)
            throw new IOException($"Windows audio playback capture stopped. {error.Message}", error);
        return colors.Read(clock.Elapsed.TotalSeconds);
    }

    private async Task CaptureAsync(TaskCompletionSource ready, CancellationToken token)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var client = output.AudioClient;
            WaveFormat native = client.MixFormat;
            WaveFormat format = native.AsStandardWaveFormat();
            int channels = format.Channels;
            int sampleBytes = format.BitsPerSample / 8;
            bool floatingPoint = format.Encoding == WaveFormatEncoding.IeeeFloat;
            if (channels < 1 || format.SampleRate < 1 || format.BlockAlign != channels * sampleBytes ||
                (floatingPoint ? sampleBytes != 4 : format.Encoding != WaveFormatEncoding.Pcm || sampleBytes is < 2 or > 4))
                throw new IOException("The default Windows audio output reported an unsupported format.");

            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback,
                TimeSpan.FromMilliseconds(120).Ticks, 0, native, Guid.Empty);
            AudioCaptureClient packets = client.AudioCaptureClient;
            byte[] buffer = new byte[checked(client.BufferSize * format.BlockAlign)];
            double bassRate = 1 - Math.Exp(-2 * Math.PI * 150 / format.SampleRate);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(30));
            token.ThrowIfCancellationRequested();
            client.Start();
            try
            {
                ready.TrySetResult();
                do
                {
                    while (packets.GetNextPacketSize() != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        nint data = packets.GetBuffer(out int frames, out AudioClientBufferFlags flags);
                        try
                        {
                            if (frames > 0 && (flags & AudioClientBufferFlags.Silent) == 0)
                            {
                                int length = checked(frames * format.BlockAlign);
                                Marshal.Copy(data, buffer, 0, length);
                                Analyze(buffer.AsSpan(0, length), channels, sampleBytes, floatingPoint, bassRate);
                            }
                        }
                        finally { packets.ReleaseBuffer(frames); }
                    }
                }
                while (await timer.WaitForNextTickAsync(token));
            }
            finally
            {
                try { client.Stop(); }
                catch (COMException ex) { Trace.TraceInformation($"Audio output closed: {ex.Message}"); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { ready.TrySetCanceled(token); }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or ArgumentException)
        {
            Volatile.Write(ref failure, ex);
            ready.TrySetException(new IOException($"Could not capture the default Windows audio output. {ex.Message}", ex));
        }
    }

    private void Analyze(ReadOnlySpan<byte> samples, int channels, int sampleBytes, bool floatingPoint, double bassRate)
    {
        int stride = channels * sampleBytes;
        int frames = samples.Length / stride;
        double energy = 0;
        double bassEnergy = 0;
        for (int i = 0; i < frames * stride; i += stride)
        {
            // Use the strongest channel so phase differences between stereo channels do not cancel beats.
            float peak = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                float sample = ReadSample(samples.Slice(i + channel * sampleBytes, sampleBytes), floatingPoint);
                if (float.IsFinite(sample) && Math.Abs(sample) > Math.Abs(peak))
                    peak = sample;
            }

            dc += (peak - dc) * bassRate * 0.1;
            bass += (peak - dc - bass) * bassRate;
            energy += peak * peak;
            bassEnergy += bass * bass;
        }
        colors.Push(Math.Sqrt(energy / frames), Math.Sqrt(bassEnergy / frames), clock.Elapsed.TotalSeconds);
    }

    private static float ReadSample(ReadOnlySpan<byte> value, bool floatingPoint) =>
        floatingPoint ? BinaryPrimitives.ReadSingleLittleEndian(value) : value.Length switch
        {
            2 => BinaryPrimitives.ReadInt16LittleEndian(value) / 32768f,
            3 => ((value[0] << 8) | (value[1] << 16) | (value[2] << 24)) / 2147483648f,
            _ => BinaryPrimitives.ReadInt32LittleEndian(value) / 2147483648f
        };

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try
        {
            if (recording is not null)
                await recording;
        }
        finally { stop.Dispose(); }
    }
}

internal sealed class MusicColors
{
    private const double NoiseFloor = 0.002;
    private const double MinimumPeak = 0.06;
    private readonly object gate = new();
    private double baseline = 0.012;
    private double recentPeak = MinimumPeak;
    private double previousLevel;
    private double envelope;
    private double hue = 0.63;
    private double beatStrength;
    private double lastBeat = double.NegativeInfinity;
    private double lastSignal = double.NegativeInfinity;

    public void Push(double rms, double bassRms, double seconds)
    {
        if (rms < NoiseFloor)
            return;

        lock (gate)
        {
            double gap = seconds - lastSignal;
            double step = Math.Clamp(gap, 0.008, 0.12);
            double level = 0.65 * bassRms + 0.35 * rms;
            recentPeak = Math.Max(MinimumPeak, Math.Max(level, recentPeak * Math.Exp(-gap / 3)));
            double intensity = Math.Sqrt(Math.Clamp((level - NoiseFloor) / (recentPeak - NoiseFloor), 0, 1));

            // Hold the beat crest long enough for both the Wi-Fi bulbs and the wired controller to receive it.
            if (seconds - lastBeat >= 0.24 && level > Math.Max(0.009, baseline * 1.25) &&
                (gap > 0.18 || level > previousLevel * 1.08))
            {
                hue = (hue + 0.15) % 1;
                beatStrength = 0;
                lastBeat = seconds;
            }
            if (seconds - lastBeat <= 0.09)
                beatStrength = Math.Max(beatStrength, Math.Min(1, intensity * 1.15));

            baseline += (level - baseline) * (1 - Math.Exp(-step / 0.4));
            double target = 0.82 * intensity;
            double response = target > envelope ? 0.028 : 0.14;
            envelope += (target - envelope) * (1 - Math.Exp(-step / response));
            previousLevel = level;
            lastSignal = seconds;
        }
    }

    public LightingSyncFrame Read(double seconds)
    {
        lock (gate)
        {
            double quietFor = seconds - lastSignal;
            double sinceBeat = seconds - lastBeat;
            double beat = beatStrength * Math.Exp(-Math.Max(0, sinceBeat - 0.12) / 0.13);
            double level = Math.Max(envelope * Math.Exp(-Math.Max(0, quietFor - 0.03) / 0.13), beat);
            int brightness = quietFor >= 0.65 ? 0 : (int)Math.Round(level * 100);
            double phase = (hue + 0.06 * Math.Exp(-sinceBeat * 4)) % 1;
            RgbColor color = EffectColors.Spectrum(phase, 1, 60);
            return LightingSyncFrame.Solid(color, brightness);
        }
    }
}
