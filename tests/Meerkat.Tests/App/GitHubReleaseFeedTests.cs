using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Meerkat.App.Updates;

namespace Meerkat.Tests.App;

/// <summary>How Meerkat asks GitHub for releases and downloads them, without the network.</summary>
public sealed class GitHubReleaseFeedTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Meerkat.Tests", Guid.NewGuid().ToString("N"));
    private readonly FakeHandler _handler = new();
    private readonly GitHubReleaseFeed _feed;

    public GitHubReleaseFeedTests()
    {
        Directory.CreateDirectory(_directory);
        _feed = new GitHubReleaseFeed(_handler);
    }

    public void Dispose()
    {
        _feed.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task TheReleases_AreAskedOfTheProjectsOwnRepository()
    {
        _handler.Respond(HttpStatusCode.OK, "[]"u8.ToArray());

        var latest = await _feed.GetLatestAsync(includePrerelease: false, selfContained: false, CancellationToken.None);

        Assert.Null(latest);
        var request = Assert.Single(_handler.Requests);
        Assert.Equal("https://api.github.com/repos/dominique-boerner/meerkat/releases?per_page=30", request.Url);

        // GitHub turns away requests that do not say who is asking.
        Assert.StartsWith("Meerkat-Updater/", request.UserAgent);
        Assert.Equal("application/vnd.github+json", request.Accept);
    }

    [Fact]
    public async Task ARefusalByGitHub_IsAnErrorAndNotAnEmptyAnswer()
    {
        // What GitHub answers once too many requests came from one address.
        _handler.Respond(HttpStatusCode.Forbidden, "{\"message\":\"API rate limit exceeded\"}"u8.ToArray());

        await Assert.ThrowsAsync<HttpRequestException>(
            () => _feed.GetLatestAsync(includePrerelease: false, selfContained: false, CancellationToken.None));
    }

    [Fact]
    public async Task AnAnswerThatIsNotAListOfReleases_IsAnError()
    {
        _handler.Respond(HttpStatusCode.OK, "<html>Sign in to the hotel network</html>"u8.ToArray());

        await Assert.ThrowsAnyAsync<JsonException>(
            () => _feed.GetLatestAsync(includePrerelease: false, selfContained: false, CancellationToken.None));
    }

    [Fact]
    public async Task ADownload_IsWrittenToTheFileAndReportedAsItGrows()
    {
        // More than fits into one read, so that the progress has to add up.
        var content = new byte[200_000];
        Random.Shared.NextBytes(content);
        _handler.Respond(HttpStatusCode.OK, content);
        var destination = Path.Combine(_directory, "update.zip");
        var progress = new RecordingProgress();

        await _feed.DownloadAsync("https://example.invalid/archive", destination, progress, CancellationToken.None);

        Assert.Equal(content, await File.ReadAllBytesAsync(destination));
        Assert.Equal(content.Length, progress.Reported[^1]);
        Assert.Equal(progress.Reported.Order(), progress.Reported);
        Assert.Equal("https://example.invalid/archive", Assert.Single(_handler.Requests).Url);
    }

    [Fact]
    public async Task ADownloadThatIsNotThere_LeavesNoFileBehind()
    {
        _handler.Respond(HttpStatusCode.NotFound, []);
        var destination = Path.Combine(_directory, "update.zip");
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<HttpRequestException>(
            () => _feed.DownloadAsync("https://example.invalid/archive", destination, progress, CancellationToken.None));

        // An empty file could be taken for an update that only needs to be verified.
        Assert.False(File.Exists(destination));
        Assert.Empty(progress.Reported);
    }

    [Fact]
    public async Task ADownloadThatIsCancelled_Stops()
    {
        _handler.Respond(HttpStatusCode.OK, new byte[1000]);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _feed.DownloadAsync("https://example.invalid/archive", Path.Combine(_directory, "update.zip"), new RecordingProgress(), cancellation.Token));
    }

    private sealed record Request(string Url, string UserAgent, string Accept);

    /// <summary>Called on the thread that reports, unlike <see cref="Progress{T}"/>, so the order is the order of the download.</summary>
    private sealed class RecordingProgress : IProgress<long>
    {
        public List<long> Reported { get; } = [];

        public void Report(long value) => Reported.Add(value);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private HttpStatusCode _status;
        private byte[] _content = [];

        public List<Request> Requests { get; } = [];

        public void Respond(HttpStatusCode status, byte[] content)
        {
            _status = status;
            _content = content;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(new Request(request.RequestUri!.AbsoluteUri, request.Headers.UserAgent.ToString(), request.Headers.Accept.ToString()));
            return Task.FromResult(new HttpResponseMessage(_status) { Content = new ByteArrayContent(_content) });
        }
    }
}
