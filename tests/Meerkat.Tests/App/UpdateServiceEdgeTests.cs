using System.IO;
using Meerkat.App.Updates;

namespace Meerkat.Tests.App;

/// <summary>The update service where things do not go the straight way: withdrawn releases, repeated checks, old downloads.</summary>
public sealed class UpdateServiceEdgeTests : IDisposable
{
    private readonly UpdateTestContext _context = new();

    public void Dispose() => _context.Dispose();

    [Fact]
    public async Task CheckingAgainWhileAnUpdateIsReady_DoesNotFetchItASecondTime()
    {
        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.1.0");
        await _context.Service.CheckAsync(userInitiated: false);
        Assert.Equal(UpdateState.Ready, _context.Service.State);

        // The check of the next day, and one the user asks for.
        await _context.Service.CheckAsync(userInitiated: false);
        await _context.Service.CheckAsync(userInitiated: true);

        Assert.Equal(UpdateState.Ready, _context.Service.State);
        Assert.Equal(1, _context.Feed.Downloads);
    }

    [Fact]
    public async Task ANewerReleaseThanTheOneThatIsReady_TakesItsPlace()
    {
        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.1.0");
        await _context.Service.CheckAsync(userInitiated: false);

        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.2.0");
        await _context.Service.CheckAsync(userInitiated: false);

        // Installing 1.1.0 now would only lead to the next update right away.
        Assert.Equal(UpdateState.Ready, _context.Service.State);
        Assert.Equal("1.2.0", _context.Service.Release?.Version.ToString());
        Assert.Equal(2, _context.Feed.Downloads);
        _context.Service.RestartAndInstall();
        Assert.Contains("1.2.0", Assert.Single(_context.Installer.Installed));
    }

    [Fact]
    public async Task AReleaseThatWasWithdrawn_IsNoLongerOffered()
    {
        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.1.0");
        await _context.Service.CheckAsync(userInitiated: false);
        var restarts = 0;
        _context.Service.RestartRequested += (_, _) => restarts++;

        // The release was taken back; what GitHub lists now is what is installed.
        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.0.0");
        await _context.Service.CheckAsync(userInitiated: false);

        Assert.Equal(UpdateState.Idle, _context.Service.State);
        Assert.Null(_context.Service.Release);

        // What was downloaded of it must not be installed any more, now or when Meerkat exits.
        _context.Service.RestartAndInstall();
        _context.Service.InstallOnExit = true;
        _context.Service.InstallPendingOnExit();
        Assert.Empty(_context.Installer.Installed);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task WithNoReleasesAtAll_MeerkatIsUpToDate()
    {
        _context.Feed.Latest = null;

        await _context.Service.CheckAsync(userInitiated: true);

        Assert.Equal(UpdateState.Idle, _context.Service.State);
        Assert.Null(_context.Service.ErrorMessage);
    }

    [Fact]
    public async Task WithNothingToDownload_ADownloadDoesNothing()
    {
        await _context.Service.DownloadAsync();
        _context.Service.CancelDownload();

        Assert.Equal(UpdateState.Idle, _context.Service.State);
        Assert.Equal(0, _context.Feed.Downloads);
    }

    [Fact]
    public async Task AFailedCheckByTheUser_ClearsOnTheNextOneThatWorks()
    {
        _context.Feed.CheckFailure = new IOException("The network is offline.");
        await _context.Service.CheckAsync(userInitiated: true);
        Assert.Equal(UpdateState.Failed, _context.Service.State);
        Assert.Equal("The update check failed: The network is offline.", _context.Service.ErrorMessage);

        _context.Feed.CheckFailure = null;
        _context.Feed.Latest = FakeReleaseFeed.CreateRelease("1.0.0");
        await _context.Service.CheckAsync(userInitiated: true);

        Assert.Equal(UpdateState.Idle, _context.Service.State);
        Assert.Null(_context.Service.ErrorMessage);
    }

    [Fact]
    public async Task AtStartup_DownloadsThatAreOfNoUseAnyMoreAreRemoved()
    {
        // Left behind by earlier sessions: updates that were installed since, and something that is no version.
        foreach (var name in new[] { "0.9.0", "1.0.0", "1.2.0", "junk" })
        {
            Directory.CreateDirectory(Path.Combine(_context.StagingDirectory, name, "app"));
        }

        // The first check only comes after a while; the service is stopped before that.
        using var cancellation = new CancellationTokenSource();
        var run = _context.Service.RunAsync(cancellation.Token);
        await cancellation.CancelAsync();
        await run;

        Assert.Equal(["1.2.0"], Directory.GetDirectories(_context.StagingDirectory).Select(Path.GetFileName));
        Assert.Equal(UpdateState.Idle, _context.Service.State);
    }

    [Fact]
    public async Task ABuildThatCannotUpdateItself_DoesNotEvenLookAtOldDownloads()
    {
        using var unsupported = new UpdateTestContext(isSupported: false);
        Directory.CreateDirectory(Path.Combine(unsupported.StagingDirectory, "0.9.0"));

        // Returns at once, without the wait before the first check.
        await unsupported.Service.RunAsync(CancellationToken.None);

        Assert.True(Directory.Exists(Path.Combine(unsupported.StagingDirectory, "0.9.0")));
    }
}
