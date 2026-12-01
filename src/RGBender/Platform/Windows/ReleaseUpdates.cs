using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RGBender;

internal enum UpdateAvailability { NoRelease, Current, Available }

internal sealed record UpdateInstaller(string Name, Uri Url, long Length, byte[] Sha256);

internal sealed record UpdateOffer(UpdateAvailability Availability, Version? Version = null, Uri? ReleasePage = null,
    UpdateInstaller? Installer = null);

internal sealed class ReleaseUpdates(HttpClient client)
{
    private const string Project = "https://github.com/m-1310/RGBender";
    private const string Latest = "https://api.github.com/repos/m-1310/RGBender/releases/latest";
    private const long InstallerLimit = 512L * 1024 * 1024;
    private static readonly Regex ReleaseTag = new(@"\Av(0|[1-9]\d{0,5})\.(0|[1-9]\d{0,5})\.(0|[1-9]\d{0,5})\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Digest = new(@"\Asha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant);

    internal static ReleaseUpdates GitHub { get; } = new(CreateGitHubClient());

    private static HttpClient CreateGitHubClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 256 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RGBender-Updates/1.0");
        return http;
    }

    internal async Task<UpdateOffer> CheckAsync(Version running, Architecture architecture, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage reply = await client.SendAsync(request, deadline.Token).ConfigureAwait(false);
        if (reply.StatusCode == HttpStatusCode.NotFound)
            return new UpdateOffer(UpdateAvailability.NoRelease);
        if (!reply.IsSuccessStatusCode)
            throw new IOException($"GitHub returned HTTP {(int)reply.StatusCode}. Try again later.");

        await using Stream stream = await reply.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using JsonDocument json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
        return ReadOffer(json.RootElement, running, architecture);
    }

    internal static UpdateOffer ReadOffer(JsonElement release, Version running, Architecture architecture)
    {
        string tag = Text(release, "tag_name") ?? "";
        if (!ReleaseTag.IsMatch(tag) || !Version.TryParse(tag[1..], out Version? version) ||
            !FalseProperty(release, "draft") || !FalseProperty(release, "prerelease"))
            throw new IOException("GitHub did not return a stable RGBender release.");

        if (version <= new Version(running.Major, running.Minor, Math.Max(0, running.Build)))
            return new UpdateOffer(UpdateAvailability.Current);

        var page = new Uri($"{Project}/releases/tag/{tag}");
        if (architecture != Architecture.X64 || !release.TryGetProperty("assets", out JsonElement assets) ||
            assets.ValueKind != JsonValueKind.Array)
            return new UpdateOffer(UpdateAvailability.Available, version, page);

        string name = $"RGBender-{version}-win-x64.msi";
        var url = new Uri($"{Project}/releases/download/{tag}/{name}");
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (Text(asset, "name") != name || Text(asset, "state") != "uploaded" ||
                Text(asset, "browser_download_url") != url.AbsoluteUri ||
                !asset.TryGetProperty("size", out JsonElement size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt64(out long length) || length <= 0 || length > InstallerLimit)
                continue;

            Match digest = Sha256Digest.Match(Text(asset, "digest") ?? "");
            if (digest.Success)
                return new UpdateOffer(UpdateAvailability.Available, version, page,
                    new UpdateInstaller(name, url, length, Convert.FromHexString(digest.Groups[1].Value)));
        }

        return new UpdateOffer(UpdateAvailability.Available, version, page);
    }

    internal async Task<string> DownloadAsync(UpdateInstaller installer, Version version, IProgress<int> progress,
        CancellationToken token)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RGBender", "Updates");
        Directory.CreateDirectory(directory);
        string package = Path.Combine(directory, installer.Name);
        if (File.Exists(package))
        {
            try
            {
                await VerifyAsync(package, installer, version, token).ConfigureAwait(false);
                progress.Report(100);
                return package;
            }
            catch (InvalidDataException) { }
        }

        string partial = Path.Combine(directory, $".{Guid.NewGuid():N}.partial.msi");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        CancellationToken request = deadline.Token;
        try
        {
            using HttpResponseMessage response = await GetInstallerAsync(installer.Url, request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new IOException($"The installer download returned HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength is long size && size != installer.Length)
                throw new InvalidDataException("The installer length did not match GitHub’s release metadata.");

            await using Stream source = await response.Content.ReadAsStreamAsync(request).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            int displayed = 0;
            var buffer = new byte[128 * 1024];
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int count;
                while ((count = await source.ReadAsync(buffer.AsMemory(), request).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > installer.Length)
                        throw new InvalidDataException("The installer download was larger than expected.");

                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), request).ConfigureAwait(false);
                    int percent = (int)(total * 100 / installer.Length);
                    if (percent > displayed && percent < 100)
                        progress.Report(displayed = percent);
                }
            }

            CheckIntegrity(installer, total, hash.GetHashAndReset());
            request.ThrowIfCancellationRequested();
            AppMaintenance.ValidateInstaller(partial, version);
            File.Move(partial, package, overwrite: true);
            progress.Report(100);
            return package;
        }
        finally
        {
            try { File.Delete(partial); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task VerifyAsync(string package, UpdateInstaller installer, Version version, CancellationToken token)
    {
        await using var stream = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != installer.Length)
            throw new InvalidDataException("The installer is incomplete or has changed.");
        byte[] digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        CheckIntegrity(installer, stream.Length, digest);
        token.ThrowIfCancellationRequested();
        AppMaintenance.ValidateInstaller(package, version);
    }

    private async Task<HttpResponseMessage> GetInstallerAsync(Uri url, CancellationToken token)
    {
        for (int redirects = 0; redirects <= 4; redirects++)
        {
            HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;

            Uri? location = response.Headers.Location;
            response.Dispose();
            if (location is null || !Uri.TryCreate(url, location, out Uri? target) ||
                target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || target.UserInfo.Length != 0 ||
                target.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or
                    "github-releases.githubusercontent.com"))
                throw new IOException("GitHub redirected the installer to an unexpected address.");

            url = target;
        }

        throw new IOException("GitHub redirected the installer too many times.");
    }

    private static void CheckIntegrity(UpdateInstaller installer, long length, byte[] digest)
    {
        if (length != installer.Length || !CryptographicOperations.FixedTimeEquals(digest, installer.Sha256))
            throw new InvalidDataException("The installer failed SHA-256 verification. Download it again.");
    }

    private static string? Text(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out JsonElement result) &&
        result.ValueKind == JsonValueKind.String ? result.GetString() : null;

    private static bool FalseProperty(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out JsonElement result) &&
        result.ValueKind == JsonValueKind.False;
}
