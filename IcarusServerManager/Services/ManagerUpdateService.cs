using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;

namespace IcarusServerManager.Services;

internal sealed class ManagerUpdateService
{
    public const string Repository = "andriffx/Icarus-Server-Manager";
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly HttpClient _http;

    public ManagerUpdateService(HttpClient? http = null)
    {
        _http = http ?? SharedHttp;
    }

    private static HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"IcarusServerManager/{typeof(ManagerUpdateService).Assembly.GetName().Version}");
        return request;
    }

    public async Task<ManagerReleaseInfo?> GetLatestReleaseAsync(bool includePrerelease, CancellationToken ct)
    {
        // Manager and editor tags may be interleaved and release dates need not follow version order.
        using var req = CreateRequest($"https://api.github.com/repos/{Repository}/releases?per_page=100");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var releases = JArray.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        ManagerReleaseInfo? latest = null;
        foreach (var release in releases.Children<JObject>())
        {
            if (release.Value<bool>("draft") || (!includePrerelease && release.Value<bool>("prerelease")))
            {
                continue;
            }

            var tag = release.Value<string>("tag_name");
            if (tag == null || !TryParseTagVersion(tag, out var version) ||
                (latest != null && version <= latest.Version))
            {
                continue;
            }

            var candidate = new ManagerReleaseInfo(tag, version);
            if (release["assets"] is JArray assets && assets.Children<JObject>().Any(asset =>
                asset.Value<string>("name") == candidate.AssetName &&
                asset.Value<string>("browser_download_url") == candidate.DownloadUrl))
            {
                latest = candidate;
            }
        }

        return latest;
    }

    public async Task DownloadAssetAsync(ManagerReleaseInfo release, string destinationPath, CancellationToken ct)
    {
        using var req = CreateRequest(release.DownloadUrl);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(destinationPath);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    public static bool TryParseTagVersion(string tag, out Version version)
    {
        var match = Regex.Match(tag, @"\A(?:manager-)?v([0-9]+\.[0-9]+\.[0-9]+)\z");
        return Version.TryParse(match.Groups[1].Value, out version!);
    }
}

internal sealed record ManagerReleaseInfo(string TagName, Version Version)
{
    public string AssetName => $"IcarusServerManager-{TagName}-win-x64.zip";
    public string DownloadUrl => $"https://github.com/{ManagerUpdateService.Repository}/releases/download/{TagName}/{AssetName}";
}
