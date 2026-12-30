using IcarusServerManager.Services;
using System.Net;
using System.Text.Json;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class ManagerUpdateServiceTests
{
    [Theory]
    [InlineData("manager-v2.0.2", 2, 0, 2)]
    [InlineData("manager-v2.0.0", 2, 0, 0)]
    [InlineData("manager-v2.0.1", 2, 0, 1)]
    [InlineData("v1.0.8", 1, 0, 8)]
    public void TryParseTagVersion_parses_manager_and_legacy_tags(string tag, int major, int minor, int build)
    {
        Assert.True(ManagerUpdateService.TryParseTagVersion(tag, out var v));
        Assert.Equal(major, v.Major);
        Assert.Equal(minor, v.Minor);
        Assert.Equal(build, v.Build);
    }

    [Fact]
    public void TryParseTagVersion_rejects_editor_tags()
    {
        Assert.False(ManagerUpdateService.TryParseTagVersion("editor-v1.0.1", out _));
    }

    [Theory]
    [InlineData("manager-3.1.0")]
    [InlineData("manager-v3.1")]
    [InlineData("v3.1.0.1")]
    [InlineData("3.1.0")]
    public void Rejects_tags_that_cannot_be_manager_releases(string tag)
    {
        Assert.False(ManagerUpdateService.TryParseTagVersion(tag, out _));
    }

    private static object Release(string tag, bool preview = false, bool draft = false,
        string repo = "andriffx/Icarus-Server-Manager", string? file = null)
    {
        var name = file ?? $"IcarusServerManager-{tag}-win-x64.zip";
        return new
        {
            tag_name = tag, prerelease = preview, draft,
            assets = new[] { new { name, browser_download_url = $"https://github.com/{repo}/releases/download/{tag}/{name}" } }
        };
    }

    private sealed class ReleaseFeed(params object[] releases) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.github.com/repos/andriffx/Icarus-Server-Manager/releases", request.RequestUri!.GetLeftPart(UriPartial.Path));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(releases))
            });
        }
    }

    [Theory]
    [InlineData(false, "manager-v3.2.0")]
    [InlineData(true, "manager-v3.3.0")]
    public async Task Chooses_highest_compatible_manager_version_in_own_repo(bool previews, string expected)
    {
        using var http = new HttpClient(new ReleaseFeed(
            Release("manager-v3.9.0", draft: true),
            Release("editor-v3.8.0"),
            Release("manager-v3.7.0", repo: "other/project"),
            Release("manager-v3.6.0", file: "unrelated.zip"),
            Release("manager-v3.5.0", file: "IcarusServerManager-manager-v3.5.0-win-arm64.zip"),
            Release("manager-v3.4.0", file: "IcarusServerManager-manager-v3.1.0-win-x64.zip"),
            Release("manager-v3.3.0", preview: true),
            Release("v3.0.1"), Release("manager-v3.2.0"), Release("manager-v3.1.0")));
        var release = await new ManagerUpdateService(http).GetLatestReleaseAsync(previews, default);
        Assert.Equal(expected, release?.TagName);
    }

    [Fact]
    public async Task Empty_repository_has_no_update()
    {
        using var http = new HttpClient(new ReleaseFeed());
        Assert.Null(await new ManagerUpdateService(http).GetLatestReleaseAsync(false, default));
    }

    [Fact]
    public void Manager_assembly_includes_minor_and_patch_and_matches_file_version()
    {
        var manager = typeof(Form1).Assembly;
        var version = manager.GetName().Version!;
        var file = System.Diagnostics.FileVersionInfo.GetVersionInfo(manager.Location);
        Assert.Equal(file.FileVersion, version.ToString());
        Assert.True(version >= new Version(3, 1, 0, 0));
    }
}
