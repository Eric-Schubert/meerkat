using Meerkat.Abstractions;
using Meerkat.Widgets.Docker.Containers;
using Meerkat.Widgets.Docker.Settings;
using Meerkat.Widgets.Docker.ViewModels;

namespace Meerkat.Tests.Docker;

/// <summary>What the Docker widget offers in the action search, and what choosing it does.</summary>
public sealed class DockerActionsTests
{
    private readonly FakeContainerProvider _local = new();
    private readonly FakeContainerProvider _remote = new();
    private readonly InMemoryWidgetSettingsStore _settingsStore = new();
    private readonly FakeOverlayState _overlayState = new();
    private readonly FakeOverlayCommands _overlayCommands = new();

    public DockerActionsTests()
    {
        _local.Containers.Add(new ContainerInfo("aaa", "web", "nginx", "running", "Up 2 hours"));
        _local.Containers.Add(new ContainerInfo("bbb", "db", "postgres", "exited", "Exited (0) 3 days ago"));
    }

    [Fact]
    public async Task WithLocalDockerOnly_TheContainersAreOfferedByWhatCanBeDoneWithThem()
    {
        var page = await StartAsync();

        var actions = page.Actions;

        // No image is scanned here, so there is nothing to scan; and with one Docker there is nothing to tell apart.
        Assert.Equal(["restart-container", "show-logs", "stop-container", "start-container"], actions.Select(action => action.Id));
        Assert.All(actions, action => Assert.Null(action.Hint));
        Assert.All(actions, action => Assert.Null(action.Confirm?.Invoke(Targets(action)[0])));

        // Only what runs can be stopped and only what does not run can be started; the rest takes any container.
        Assert.Equal(["web"], Targets(Find(actions, "stop-container")).Select(target => target.Title));
        Assert.Equal(["db"], Targets(Find(actions, "start-container")).Select(target => target.Title));
        Assert.Equal(2, Targets(Find(actions, "restart-container")).Count);
        Assert.Equal(2, Targets(Find(actions, "show-logs")).Count);

        var group = Assert.Single(Find(actions, "restart-container").Targets!());
        Assert.EndsWith("· local", group.Title);
        var web = group.Targets.Single(target => target.Title == "web");
        var db = group.Targets.Single(target => target.Title == "db");
        Assert.Equal(("Up 2 hours", WidgetSeverity.Ok, null), (web.Hint, web.Severity, web.Unavailable));
        Assert.Equal(("Exited (0) 3 days ago", WidgetSeverity.Error), (db.Hint, db.Severity));
        await page.StopAsync();
    }

    [Fact]
    public async Task ADockerWithoutMatchingContainers_IsLeftOutOfTheChoice()
    {
        _local.Containers.RemoveAll(container => container.State == "exited");
        var page = await StartAsync();

        // An empty group would be a heading with nothing under it.
        Assert.Empty(Find(page.Actions, "start-container").Targets!());
        await page.StopAsync();
    }

    [Fact]
    public async Task StoppingAContainer_AsksDockerAndSaysSo()
    {
        var page = await StartAsync();
        var stop = Find(page.Actions, "stop-container");

        var result = await stop.Run(Targets(stop).Single(), CancellationToken.None);

        Assert.Equal(["stop aaa"], _local.Actions);
        Assert.Equal((true, "web was stopped"), (result.Succeeded, result.Message));
        await page.StopAsync();
    }

    [Fact]
    public async Task AContainerThatEndsRightAfterItsStart_IsReportedAsFailed()
    {
        var page = await StartAsync();
        var start = Find(page.Actions, "start-container");

        // Docker reports the start as done; the list read after it still shows the container as exited.
        var result = await start.Run(Targets(start).Single(), CancellationToken.None);

        Assert.Equal(["start bbb"], _local.Actions);
        Assert.Equal((false, "db did not stay up", "Exited (0) 3 days ago"), (result.Succeeded, result.Message, result.Detail));
        await page.StopAsync();
    }

    [Fact]
    public async Task AContainerThatIsGoneByTheTimeItIsChosen_IsNotActedOn()
    {
        var page = await StartAsync();
        var restart = Find(page.Actions, "restart-container");
        var web = Targets(restart).Single(target => target.Title == "web");
        _local.Containers.RemoveAll(container => container.Name == "web");
        await page.RefreshCommand.ExecuteAsync(null);

        var result = await restart.Run(web, CancellationToken.None);
        var logs = await Find(page.Actions, "show-logs").Run(web, CancellationToken.None);
        var withoutTarget = await restart.Run(null, CancellationToken.None);

        Assert.Empty(_local.Actions);
        Assert.Equal((false, "web is no longer there"), (result.Succeeded, result.Message));
        Assert.Equal((false, "web is no longer there"), (logs.Succeeded, logs.Message));
        Assert.Equal((false, "The container is no longer there"), (withoutTarget.Succeeded, withoutTarget.Message));
        Assert.Null(page.LogPanel);
        Assert.Empty(_overlayCommands.ShownWidgets);
        await page.StopAsync();
    }

    [Fact]
    public async Task ShowingLogs_OpensThemOnThePageOfTheWidget()
    {
        var page = await StartAsync();
        page.ShowSecurityCommand.Execute(null);
        var logs = Find(page.Actions, "show-logs");

        var result = await logs.Run(Targets(logs).Single(target => target.Title == "web"), CancellationToken.None);

        // The logs are on the tab of the containers, so that tab is shown, and the panel is opened on the widget.
        Assert.Same(WidgetActionResult.Done, result);
        Assert.True(page.IsContainersTab);
        Assert.NotNull(page.LogPanel);
        Assert.Equal(["docker"], _overlayCommands.ShownWidgets);
        await page.StopAsync();
    }

    [Fact]
    public async Task AnotherMachineThatMayNotBeControlled_ShowsItsContainersButDoesNotOfferThem()
    {
        var page = await StartAsync(new DockerHost { Name = "build", Address = "build.example.org", AllowActions = false });
        var restart = Find(page.Actions, "restart-container");

        Assert.Equal("local and other machines", restart.Hint);
        var groups = restart.Targets!();
        Assert.Equal(2, groups.Count);
        Assert.Equal("build · read only", groups[1].Title);
        Assert.Equal("not allowed", Assert.Single(groups[1].Targets).Unavailable);

        // Reading logs changes nothing, so it is offered there all the same.
        var logGroups = Find(page.Actions, "show-logs").Targets!();
        Assert.Equal("build", logGroups[1].Title);
        Assert.Null(Assert.Single(logGroups[1].Targets).Unavailable);
        await page.StopAsync();
    }

    [Fact]
    public async Task AContainerOnAMachineThatMayOnlyBeRead_IsLeftAloneEvenWhenItIsChosen()
    {
        var page = await StartAsync(new DockerHost { Name = "build", Address = "build.example.org", AllowActions = false });

        // The search does not let such a container be chosen. Whatever reaches the action all the same, such
        // as a choice made before the permission was taken back, must not get through to the machine.
        foreach (var id in new[] { "restart-container", "stop-container" })
        {
            var action = Find(page.Actions, id);
            var target = action.Targets!()[1].Targets.Single();

            var result = await action.Run(target, CancellationToken.None);

            Assert.False(result.Succeeded);
            Assert.StartsWith("api could not be ", result.Message);
            Assert.Equal("Meerkat may not start or stop containers on build.", result.Detail);
        }

        Assert.Empty(_remote.Actions);
        Assert.Empty(_local.Actions);
        await page.StopAsync();
    }

    [Fact]
    public async Task OnAnotherMachine_TheUserIsAskedFirst()
    {
        var page = await StartAsync(new DockerHost { Name = "build", Address = "build.example.org", AllowActions = true });
        var restart = Find(page.Actions, "restart-container");
        var groups = restart.Targets!();
        Assert.Equal("build · may be controlled", groups[1].Title);
        var remote = Assert.Single(groups[1].Targets);
        Assert.Null(remote.Unavailable);

        // Others may be working there; on this computer the user only disturbs themselves.
        var confirmation = restart.Confirm!(remote);
        Assert.Equal(("Restart api on build?", "Restart"), (confirmation?.Question, confirmation?.ConfirmText));
        Assert.Null(restart.Confirm(groups[0].Targets[0]));
        Assert.Equal("Stop", Find(page.Actions, "stop-container").Confirm!(remote)?.ConfirmText);

        var result = await restart.Run(remote, CancellationToken.None);

        Assert.Equal(["restart ccc"], _remote.Actions);
        Assert.Empty(_local.Actions);
        Assert.Equal((true, "api was restarted"), (result.Succeeded, result.Message));
        await page.StopAsync();
    }

    private async Task<DockerWidgetViewModel> StartAsync(DockerHost? host = null)
    {
        if (host is not null)
        {
            _remote.Containers.Add(new ContainerInfo("ccc", "api", "app", "running", "Up 5 minutes"));
            _settingsStore.Save("docker", new DockerWidgetSettings { RemoteHosts = [host] });
        }

        // The overlay stays hidden, so nothing polls on its own and the test decides when Docker is asked.
        var page = new DockerWidgetViewModel(_local, _overlayState, _overlayCommands, new DockerSettingsSource(_settingsStore), TimeProvider.System, _ => _remote);
        page.Start();
        await page.RefreshCommand.ExecuteAsync(null);
        return page;
    }

    private static WidgetAction Find(IReadOnlyList<WidgetAction> actions, string id) => actions.Single(action => action.Id == id);

    private static IReadOnlyList<WidgetActionTarget> Targets(WidgetAction action) => [.. action.Targets!().SelectMany(group => group.Targets)];
}
