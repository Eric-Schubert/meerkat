using System.ComponentModel;
using System.Diagnostics;
using Meerkat.Widgets.Docker.Processes;

namespace Meerkat.Tests.Docker;

/// <summary>
/// How Meerkat runs the programs it asks Docker through. Tried with the command interpreter of Windows,
/// which is there on every computer the tests run on.
/// </summary>
public sealed class SystemProcessRunnerTests
{
    private readonly SystemProcessRunner _runner = new();

    [Fact]
    public async Task AProgram_IsRunToItsEndAndItsOutputKeptApart()
    {
        var result = await _runner.RunAsync("cmd.exe", ["/c", "echo out& echo err 1>&2& exit /b 3"], CancellationToken.None);

        // The exit code decides whether Docker answered; what it wrote where tells why not.
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out", result.StandardOutput.Trim());
        Assert.Equal("err", result.StandardError.Trim());
    }

    [Fact]
    public async Task Wsl_IsToldToAnswerInUtf8()
    {
        // wsl.exe prints its own messages as UTF-16 unless told otherwise, which would garble every error text.
        var result = await _runner.RunAsync("cmd.exe", ["/c", "echo %WSL_UTF8%"], CancellationToken.None);

        Assert.Equal("1", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task AnArgumentWithSpaces_ArrivesAsOne()
    {
        var result = await _runner.RunAsync("cmd.exe", ["/c", "echo", "two words"], CancellationToken.None);

        Assert.Contains("two words", result.StandardOutput);
    }

    [Fact]
    public async Task AProgramThatIsNotThere_IsAnErrorOfItsOwn()
    {
        // Told apart from a program that ran and failed: here WSL or SSH is not installed at all.
        await Assert.ThrowsAsync<Win32Exception>(
            () => _runner.RunAsync("meerkat-no-such-program.exe", [], CancellationToken.None));
    }

    [Fact]
    public async Task AProgramThatHangs_IsEndedWhenTheCallIsCancelled()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _runner.RunAsync("cmd.exe", ["/c", "ping -n 60 127.0.0.1 >nul"], cancellation.Token));

        // Not left running for a minute behind the back of a widget that was stopped.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task Output_IsStreamedLineByLineWithWhereItCameFrom()
    {
        var lines = new List<ProcessOutputLine>();

        await foreach (var line in _runner.StreamAsync("cmd.exe", ["/c", "echo one& echo two& echo failed 1>&2"], CancellationToken.None))
        {
            lines.Add(line);
        }

        // The two streams are read side by side, so only the order within each of them is certain.
        Assert.Equal(["one", "two"], lines.Where(line => !line.IsError).Select(line => line.Text.Trim()));
        Assert.Equal(["failed"], lines.Where(line => line.IsError).Select(line => line.Text.Trim()));
    }

    [Fact]
    public async Task AStreamThatNeverEnds_StopsWhenNobodyListensAnyLonger()
    {
        using var cancellation = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        var received = 0;

        // The way logs are followed: until the user closes them.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var line in _runner.StreamAsync("cmd.exe", ["/c", "ping -n 60 127.0.0.1"], cancellation.Token))
            {
                if (++received == 2)
                {
                    await cancellation.CancelAsync();
                }
            }
        });

        Assert.True(received >= 2);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"took {stopwatch.Elapsed}");
    }
}
