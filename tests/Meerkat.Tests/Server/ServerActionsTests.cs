using System.IO;
using Meerkat.Abstractions;
using Meerkat.Tests.Docker;
using Meerkat.Widgets.Server;
using Meerkat.Widgets.Server.Settings;
using Meerkat.Widgets.Server.ViewModels;

namespace Meerkat.Tests.Server;

/// <summary>What the Server widget offers in the action search, and what choosing it does.</summary>
public sealed class ServerActionsTests
{
    private readonly FakeServerProbe _probe = new();
    private readonly InMemoryWidgetSettingsStore _settingsStore = new();
    private readonly FakeOverlayState _overlayState = new();
    private readonly FakeOverlayCommands _overlayCommands = new();

    [Fact]
    public async Task WithoutServers_NothingIsOffered()
    {
        var viewModel = Start();

        Assert.Empty(viewModel.Actions);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task TheServers_AreOfferedWithTheStateTheyAreIn()
    {
        var viewModel = Start(Host("build-01"), Host("build-02"), Host("build-03", isPaused: true), Host("build-04"));
        _probe.Enqueue("build-02", new IOException("Connection refused"));
        await viewModel.CheckAsync(viewModel.Hosts[0], CancellationToken.None);
        await viewModel.CheckAsync(viewModel.Hosts[1], CancellationToken.None);

        var group = Assert.Single(Find(viewModel, ServerWidgetViewModel.TerminalActionId).Targets!());

        // In the order of the page, the one in trouble first. A server that was not asked yet, or is not
        // asked at all, is neither fine nor in trouble.
        Assert.Equal("Servers", group.Title);
        Assert.Equal(
            [("build-02", (WidgetSeverity?)WidgetSeverity.Error), ("build-01", WidgetSeverity.Ok), ("build-04", null), ("build-03", null)],
            group.Targets.Select(target => (target.Title, target.Severity)));
        Assert.All(group.Targets, target => Assert.Equal(target.Title, target.Hint));
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task OpeningATerminal_AsksForOneOnTheChosenServer()
    {
        var viewModel = Start(Host("build-01"), Host("build-02"));
        var action = Find(viewModel, ServerWidgetViewModel.TerminalActionId);
        var target = action.Targets!()[0].Targets[1];

        var result = await action.Run(target, CancellationToken.None);

        Assert.Same(WidgetActionResult.Done, result);
        Assert.Equal(["terminal build-02"], _probe.Calls);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task ATerminalThatCannotBeOpened_IsReportedWithTheReason()
    {
        var viewModel = Start(Host("build-01"));
        var action = Find(viewModel, ServerWidgetViewModel.TerminalActionId);
        _probe.TerminalFailure = new InvalidOperationException("ssh.exe was not found.");

        var result = await action.Run(action.Targets!()[0].Targets[0], CancellationToken.None);

        Assert.Equal((false, "The terminal could not be opened", "ssh.exe was not found."), (result.Succeeded, result.Message, result.Detail));
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task AServerThatIsNoLongerWatched_GetsNoTerminal()
    {
        var viewModel = Start(Host("build-01"));
        var action = Find(viewModel, ServerWidgetViewModel.TerminalActionId);

        var gone = await action.Run(new WidgetActionTarget("removed", "build-09"), CancellationToken.None);
        var withoutTarget = await action.Run(null, CancellationToken.None);

        Assert.Equal((false, "build-09 is no longer watched"), (gone.Succeeded, gone.Message));
        Assert.Equal((false, "The server is no longer watched"), (withoutTarget.Succeeded, withoutTarget.Message));
        Assert.Empty(_probe.Calls);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task CheckingAllServers_SaysThatTheyAreFine()
    {
        var one = Start(Host("build-01"));
        var single = await Find(one, ServerWidgetViewModel.CheckActionId).Run(null, CancellationToken.None);
        await one.StopAsync();
        Assert.Equal((true, "The server is fine"), (single.Succeeded, single.Message));

        var two = Start(Host("build-01"), Host("build-02"));
        var both = await Find(two, ServerWidgetViewModel.CheckActionId).Run(null, CancellationToken.None);
        await two.StopAsync();
        Assert.Equal((true, "All 2 servers are fine"), (both.Succeeded, both.Message));
    }

    [Fact]
    public async Task CheckingAllServers_LeavesOutThePausedOnes()
    {
        var viewModel = Start(Host("build-01"), Host("build-02", isPaused: true));

        var result = await Find(viewModel, ServerWidgetViewModel.CheckActionId).Run(null, CancellationToken.None);

        // Paused means not asked, also when the user asks for all of them; and it is not counted either way.
        Assert.DoesNotContain(_probe.Calls, call => call.Contains("build-02"));
        Assert.Equal((true, "The server is fine"), (result.Succeeded, result.Message));
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task CheckingAllServers_NamesTheOnesInTrouble()
    {
        var viewModel = Start(Host("build-01"), Host("build-02"), Host("build-03"));
        _probe.Enqueue("build-02", new IOException("Connection refused"));

        var one = await Find(viewModel, ServerWidgetViewModel.CheckActionId).Run(null, CancellationToken.None);

        Assert.Equal((false, "1 server has a problem", "build-02"), (one.Succeeded, one.Message, one.Detail));

        _probe.Enqueue("build-02", new IOException("Connection refused"));
        _probe.Enqueue("build-03", new IOException("Connection timed out"));
        var two = await Find(viewModel, ServerWidgetViewModel.CheckActionId).Run(null, CancellationToken.None);

        Assert.Equal((false, "2 servers have a problem", "build-02, build-03"), (two.Succeeded, two.Message, two.Detail));
        await viewModel.StopAsync();
    }

    private ServerWidgetViewModel Start(params ServerHost[] hosts)
    {
        _settingsStore.Save(ServerWidget.WidgetId, new ServerWidgetSettings { Hosts = [.. hosts] });

        // The overlay stays hidden, so nothing is checked on its own and the test decides when a server is asked.
        var viewModel = new ServerWidgetViewModel(_probe, new ServerSettingsSource(_settingsStore), _overlayState, _overlayCommands, TimeProvider.System);
        viewModel.Start();
        return viewModel;
    }

    private static WidgetAction Find(ServerWidgetViewModel viewModel, string id) => viewModel.Actions.Single(action => action.Id == id);

    private static ServerHost Host(string name, bool isPaused = false) => new() { Name = name, Address = name, IsPaused = isPaused };
}
