using System.Net;
using System.Net.Http;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Updates;

namespace SystemControlPanel.Tests;

public sealed class UpdateServiceTests
{
    private static HttpResponseMessage ReleasePageResponse(string tag)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri($"https://github.com/LogicStackDev/AI-Assistant/releases/tag/{tag}")),
            Content = new StringContent(string.Empty),
        };
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsNewerReleaseAndHttpsAssets()
    {
        var handler = new StubHttpMessageHandler((_, _) => ReleasePageResponse("v1.1.0"));
        var service = new GitHubUpdateService(
            new HttpClient(handler),
            new Version(1, 0, 7),
            Path.Combine(Path.GetTempPath(), "scp-update-tests-" + Guid.NewGuid().ToString("N")));

        var release = await service.CheckForUpdateAsync();

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 1, 0), release!.Version);
        Assert.Equal("v1.1.0", release.TagName);
        Assert.Equal("SystemControlPanel v1.1.0", release.Title);
        Assert.EndsWith("/SystemControlPanel.exe", release.ExeDownloadUri.AbsoluteUri);
        Assert.EndsWith("/SHA256SUMS.txt", release.ChecksumDownloadUri.AbsoluteUri);
        Assert.Equal("https://github.com/LogicStackDev/AI-Assistant/releases/latest", handler.Uris.Single()!.ToString());
    }

    [Fact]
    public async Task CheckForUpdateAsync_SameVersionReturnsNull()
    {
        var handler = new StubHttpMessageHandler((_, _) => ReleasePageResponse("v1.0.7"));
        var service = new GitHubUpdateService(new HttpClient(handler), new Version(1, 0, 7));

        Assert.Null(await service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task CheckForUpdateAsync_UnexpectedRedirectIsRejected()
    {
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri("https://github.com/LogicStackDev/AI-Assistant/releases")),
            Content = new StringContent(string.Empty),
        });
        var service = new GitHubUpdateService(new HttpClient(handler), new Version(1, 0, 7));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckForUpdateAsync());

        Assert.Contains("тег", error.Message);
    }

    [Fact]
    public async Task DownloadUpdateAsync_VerifiesSha256AndReturnsExe()
    {
        var executableBytes = new byte[] { 0x4D, 0x5A, 1, 2, 3, 4, 5, 6, 7, 8 };
        var hash = Convert.ToHexString(SHA256.HashData(executableBytes));
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{hash}  SystemControlPanel.exe\n", Encoding.UTF8, "text/plain"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(executableBytes),
            };
        });
        var tempRoot = Path.Combine(Path.GetTempPath(), "scp-update-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new GitHubUpdateService(new HttpClient(handler), new Version(1, 0, 7), tempRoot);
            var release = new AppReleaseInfo(
                new Version(1, 1, 0),
                "v1.1.0",
                "Тестовый релиз",
                "https://github.com/example/releases/tag/v1.1.0",
                new Uri("https://github.com/example/SystemControlPanel.exe"),
                new Uri("https://github.com/example/SHA256SUMS.txt"));
            var progress = new RecordingProgress();

            var path = await service.DownloadUpdateAsync(release, progress);

            Assert.True(File.Exists(path));
            Assert.Equal(executableBytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(100, progress.Values.Last());
            Assert.Equal(2, handler.CallCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DownloadUpdateAsync_ChecksumMismatchRejectsDownloadedFile()
    {
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('0', 64) + "  SystemControlPanel.exe\n", Encoding.UTF8, "text/plain"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
        });
        var tempRoot = Path.Combine(Path.GetTempPath(), "scp-update-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new GitHubUpdateService(new HttpClient(handler), new Version(1, 0, 7), tempRoot);
            var release = new AppReleaseInfo(
                new Version(1, 1, 0),
                "v1.1.0",
                "Тестовый релиз",
                "https://github.com/example/releases/tag/v1.1.0",
                new Uri("https://github.com/example/SystemControlPanel.exe"),
                new Uri("https://github.com/example/SHA256SUMS.txt"));

            var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadUpdateAsync(release));

            Assert.Contains("SHA-256", error.Message);
            Assert.False(Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories).Any());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("v1.2.3", true)]
    [InlineData("1.2.3", true)]
    [InlineData("v1.2.3-beta", false)]
    [InlineData("release", false)]
    [InlineData("", false)]
    public void TryParseTagVersion_ParsesStableVersionTags(string tag, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.TryParseTagVersion(tag, out _));
    }

    private sealed class RecordingProgress : IProgress<double>
    {
        public List<double> Values { get; } = new();
        public void Report(double value) => Values.Add(value);
    }
}
