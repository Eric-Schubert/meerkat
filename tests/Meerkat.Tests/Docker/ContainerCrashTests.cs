using Meerkat.Abstractions;
using Meerkat.Ssh;
using Meerkat.Tests.Server;
using Meerkat.Widgets.Docker.Containers;
using Meerkat.Widgets.Docker.Settings;
using Meerkat.Widgets.Docker.ViewModels;

namespace Meerkat.Tests.Docker;

public class ContainerCrashTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 14, 0, 0, TimeSpan.Zero);

    private readonly FakeContainerProvider _provider = new();
    private readonly FakeOverlayState _overlayState = new();
    private readonly FakeOverlayCommands _overlayCommands = new();
    private readonly InMemoryWidgetSettingsStore _settingsStore = new();

    [Fact]
    public void ParseExit_TellsACrashFromARequestedStopAndFromLackOfMemory()
    {
        const string Crash = """
            {"status":"die","Type":"container","Action":"die","Actor":{"ID":"3f2a","Attributes":{"exitCode":"1","name":"db"}},"time":1795960100}
            """;
        const string Stop = """
            {"Type":"container","Action":"kill","Actor":{"ID":"3f2a","Attributes":{"signal":"15","name":"db"}},"time":1795960100}
            {"Type":"container","Action":"die","Actor":{"ID":"3f2a","Attributes":{"exitCode":"143","name":"db"}},"time":1795960101}
            """;
        const string OutOfMemory = """
            {"Type":"container","Action":"oom","Actor":{"ID":"3f2a","Attributes":{"name":"db"}},"time":1795960100}
            {"Type":"container","Action":"die","Actor":{"ID":"3f2a","Attributes":{"exitCode":"137","name":"db"}},"time":1795960100}
            """;

        Assert.Equal(new ContainerExit(1, WasRequested: false, OutOfMemory: false), DockerOutputParser.ParseExit(Crash));
        Assert.Equal(new ContainerExit(143, WasRequested: true, OutOfMemory: false), DockerOutputParser.ParseExit(Stop));
        Assert.Equal(new ContainerExit(137, WasRequested: false, OutOfMemory: true), DockerOutputParser.ParseExit(OutOfMemory));
        Assert.Equal(ContainerExit.Unknown, DockerOutputParser.ParseExit(string.Empty));
    }

    [Fact]
    public void ParseExit_OnlyLooksAtTheLatestRunOfTheContainer()
    {
        // Restarted on request, and then the new run crashed: the request does not explain the crash.
        const string Output = """
            {"Type":"container","Action":"kill","Actor":{"ID":"3f2a","Attributes":{"signal":"15"}}}
            {"Type":"container","Action":"die","Actor":{"ID":"3f2a","Attributes":{"exitCode":"0"}}}
            {"Type":"container","Action":"start","Actor":{"ID":"3f2a","Attributes":{}}}
            {"status":"die","Actor":{"ID":"3f2a","Attributes":{"exitCode":"2"}}}
            """;

        Assert.Equal(new ContainerExit(2, WasRequested: false, OutOfMemory: false), DockerOutputParser.ParseExit(Output));
    }

    [Theory]
    [InlineData("Exited (137) 2 minutes ago", 137)]
    [InlineData("Exited (0) 3 days ago", 0)]
    [InlineData("Up 2 hours", null)]
    [InlineData("Created", null)]
    [InlineData(null, null)]
    public void ParseExitCode_ReadsTheStatusPhrase(string? status, int? expected)
    {
        Assert.Equal(expected, DockerOutputParser.ParseExitCode(status));
    }

    [Fact]
    public void Crash_IsWhatNobodyAskedFor()
    {
        var crash = ContainerCrash.From("db", new ContainerExit(1, false, false), statusExitCode: 1, Now);
        Assert.Equal(new ContainerCrash("db crashed", "Exit code 1", Now), crash);

        Assert.Equal("Exit code 137 · killed, often for lack of memory", ContainerCrash.From("db", new ContainerExit(137, false, false), 137, Now)?.Detail);
        Assert.Equal("db ran out of memory", ContainerCrash.From("db", new ContainerExit(137, false, true), 137, Now)?.Title);

        // Asked for, or simply done.
        Assert.Null(ContainerCrash.From("db", new ContainerExit(137, WasRequested: true, false), 137, Now));
        Assert.Null(ContainerCrash.From("db", new ContainerExit(0, false, false), 0, Now));
    }

    [Fact]
    public void Crash_FallsBackToTheExitCodeOfTheListWhenDockerForgotTheEvents()
    {
        Assert.Equal("Exit code 1", ContainerCrash.From("db", ContainerExit.Unknown, statusExitCode: 1, Now)?.Detail);

        // Nobody knows who ended the container, and these are the codes of an ordinary stop.
        Assert.Null(ContainerCrash.From("db", ContainerExit.Unknown, statusExitCode: 143, Now));
        Assert.Null(ContainerCrash.From("db", ContainerExit.Unknown, statusExitCode: 130, Now));
        Assert.Null(ContainerCrash.From("db", ContainerExit.Unknown, statusExitCode: 0, Now));
        Assert.Null(ContainerCrash.From("db", ContainerExit.Unknown, statusExitCode: null, Now));

        // With the events at hand the same code is a crash: Docker saw the end and no request for it.
        Assert.NotNull(ContainerCrash.From("db", new ContainerExit(143, false, false), 143, Now));
    }

    [Fact]
    public async Task Providers_AskDockerForTheLatestEventsOfTheContainer()
    {
        var runner = new FakeProcessRunner
        {
            Result = new(0, """{"Action":"die","Actor":{"Attributes":{"exitCode":"3"}}}""", string.Empty),
        };
        var local = new WslCliContainerProvider(runner, () => "Ubuntu-24.04");

        var exit = await local.GetExitAsync("3f2a9c1d7b6e", TimeSpan.FromSeconds(34.2), CancellationToken.None);

        Assert.Equal(3, exit.ExitCode);
        Assert.Equal(
            [
                "-d", "Ubuntu-24.04", "--exec", "docker", "events", "--since", "35s", "--until", "0s",
                "--filter", "container=3f2a9c1d7b6e", "--filter", "type=container",
                "--filter", "event=start", "--filter", "event=kill", "--filter", "event=oom", "--filter", "event=die",
                "--format", "{{json .}}",
            ],
            Assert.Single(runner.Calls).Arguments);

        var ssh = new FakeSshClient();
        var remote = new SshContainerProvider(ssh, () => new SshTarget("build-01.example.com", "deploy", 22, SshAuthentication.Agent, null));

        await remote.GetExitAsync("3f2a9c1d7b6e", TimeSpan.FromSeconds(50), CancellationToken.None);

        Assert.Equal(
            "docker events --since 50s --until 0s --filter container=3f2a9c1d7b6e --filter type=container "
            + "--filter event=start --filter event=kill --filter event=oom --filter event=die --format '{{json .}}'",
            Assert.Single(ssh.Commands));
        await Assert.ThrowsAsync<ArgumentException>(() => remote.GetExitAsync("db; rm -rf /", TimeSpan.FromSeconds(50), CancellationToken.None));
    }

    [Fact]
    public async Task AContainerThatEndsOnItsOwn_IsReportedAsAnErrorUntilItRunsAgain()
    {
        var viewModel = CreateViewModel();
        _provider.Containers.Add(new ContainerInfo("aaa", "db", "postgres", "running", "Up 2 hours"));
        _provider.Containers.Add(new ContainerInfo("bbb", "web", "nginx", "running", "Up 2 hours"));
        await viewModel.RefreshCommand.ExecuteAsync(null);

        _provider.Containers[0] = new ContainerInfo("aaa", "db", "postgres", "exited", "Exited (1) 2 seconds ago");
        _provider.Exits["aaa"] = new ContainerExit(1, WasRequested: false, OutOfMemory: false);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(new WidgetStatus("Docker", "1/2", WidgetSeverity.Error), viewModel.Status);
        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal((WidgetSeverity.Error, "db crashed", "Exit code 1"), (alert.Severity, alert.Title, alert.Detail));
        Assert.Equal(new WidgetAlertAction("Start", "start-container", "local/aaa"), alert.Action);
        Assert.Equal("db", Assert.Single(viewModel.CrashedContainers).Name);
        Assert.Equal(["crashed", "running"], viewModel.Containers.Select(row => row.StatusText));
        Assert.Equal("aaa", Assert.Single(_provider.ExitQueries).ContainerId);

        // It stays reported, with the age it had, for as long as the container lies where it ended.
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(alert, Assert.Single(viewModel.Alerts));
        Assert.Single(_provider.ExitQueries);

        _provider.Containers[0] = new ContainerInfo("aaa", "db", "postgres", "running", "Up 1 second");
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(new WidgetStatus("Docker", "2/2", WidgetSeverity.Ok), viewModel.Status);
        Assert.Empty(viewModel.Alerts);
        Assert.Empty(viewModel.CrashedContainers);
    }

    [Fact]
    public async Task AContainerThatWasStopped_IsNotReported()
    {
        var viewModel = CreateViewModel();
        _provider.Containers.Add(new ContainerInfo("aaa", "db", "postgres", "running", "Up 2 hours"));
        await viewModel.RefreshCommand.ExecuteAsync(null);

        // docker stop: many programs end with a code other than zero then.
        _provider.Containers[0] = new ContainerInfo("aaa", "db", "postgres", "exited", "Exited (137) 1 second ago");
        _provider.Exits["aaa"] = new ContainerExit(137, WasRequested: true, OutOfMemory: false);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(new WidgetStatus("Docker", "0/1", WidgetSeverity.Ok), viewModel.Status);
        Assert.Empty(viewModel.Alerts);
        Assert.Equal("stopped", viewModel.Containers[0].StatusText);
    }

    [Fact]
    public async Task WhatEndedWhileNobodyWatched_IsNotReported()
    {
        var viewModel = CreateViewModel();

        // Lies there since before Meerkat started.
        _provider.Containers.Add(new ContainerInfo("aaa", "job", "alpine", "exited", "Exited (1) 3 days ago"));
        _provider.Containers.Add(new ContainerInfo("bbb", "db", "postgres", "running", "Up 2 hours"));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.Alerts);

        // Docker went away and came back, which ends containers without anything having gone wrong in them.
        _provider.ListFailure = new ContainerProviderException(ContainerFailureKind.DaemonUnavailable, "wsl docker ps -a", 1, "Cannot connect to the Docker daemon");
        await viewModel.RefreshCommand.ExecuteAsync(null);
        _provider.ListFailure = null;
        _provider.Containers[1] = new ContainerInfo("bbb", "db", "postgres", "exited", "Exited (137) 20 seconds ago");
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(WidgetSeverity.Ok, viewModel.Status?.Severity);
        Assert.Empty(viewModel.Alerts);
        Assert.Empty(_provider.ExitQueries);
    }

    [Fact]
    public async Task WhenTheEventsCannotBeRead_TheExitCodeOfTheListDecides()
    {
        var viewModel = CreateViewModel();
        _provider.Containers.Add(new ContainerInfo("aaa", "db", "postgres", "running", "Up 2 hours"));
        _provider.Containers.Add(new ContainerInfo("bbb", "web", "nginx", "running", "Up 2 hours"));
        await viewModel.RefreshCommand.ExecuteAsync(null);

        _provider.ExitFailure = new ContainerProviderException(ContainerFailureKind.Other, "wsl docker events", 1, "unknown flag");
        _provider.Containers[0] = new ContainerInfo("aaa", "db", "postgres", "exited", "Exited (2) 1 second ago");
        _provider.Containers[1] = new ContainerInfo("bbb", "web", "nginx", "exited", "Exited (143) 1 second ago");
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("db crashed", Assert.Single(viewModel.Alerts).Title);
        Assert.Null(viewModel.ErrorMessage);
    }

    private ContainerSourceViewModel CreateViewModel() =>
        new(_provider, _overlayState, _overlayCommands, ContainerSourceOptions.ForLocal(new DockerSettingsSource(_settingsStore)), TimeProvider.System);
}
