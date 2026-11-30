using System.IO;
using Meerkat.Tests.Docker;
using Meerkat.Widgets.Server;
using Meerkat.Widgets.Server.Monitoring;
using Meerkat.Widgets.Server.Settings;
using Meerkat.Widgets.Server.ViewModels;

namespace Meerkat.Tests.Server;

/// <summary>When the Server widget asks its machines, and what it makes of the ways a connection can fail.</summary>
public sealed class ServerMonitoringTests
{
    private readonly FakeServerProbe _probe = new();
    private readonly InMemoryWidgetSettingsStore _settingsStore = new();
    private readonly FakeOverlayState _overlayState = new();
    private readonly FakeOverlayCommands _overlayCommands = new();

    [Fact]
    public async Task WhileMeerkatIsHidden_NoMachineIsAsked()
    {
        var viewModel = CreateViewModel(Host("build-01"), Host("build-02", isPaused: true));
        viewModel.Start();
        await Task.Delay(100);
        Assert.Empty(_probe.Calls);

        // Shown, every machine that is not paused is asked right away.
        _overlayState.Set(isVisible: true);
        await WaitUntilAsync(() => viewModel.Hosts.Any(host => host.State == HostState.Online));

        Assert.Contains("probe build-01 Strict", _probe.Calls);
        Assert.DoesNotContain(_probe.Calls, call => call.Contains("build-02"));
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task AMachineThatIsResumed_IsAskedAgain()
    {
        var viewModel = CreateViewModel(Host("build-01", isPaused: true));
        viewModel.Start();
        _overlayState.Set(isVisible: true);
        var host = viewModel.Hosts[0];

        viewModel.ResumeHostCommand.Execute(host);
        await WaitUntilAsync(() => host.State == HostState.Online);

        Assert.False(_settingsStore.Load<ServerWidgetSettings>(ServerWidget.WidgetId).Hosts[0].IsPaused);
        Assert.Contains("probe build-01 Strict", _probe.Calls);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task ChangedSettings_ReplaceTheMachinesThatAreWatched()
    {
        var source = new ServerSettingsSource(_settingsStore);
        _settingsStore.Save(ServerWidget.WidgetId, new ServerWidgetSettings { Hosts = [Host("build-01")] });
        var viewModel = new ServerWidgetViewModel(_probe, source, _overlayState, _overlayCommands, TimeProvider.System);
        viewModel.Start();
        Assert.Equal("1 host", viewModel.Summary);

        source.Update(new ServerWidgetSettings { Hosts = [Host("build-02"), Host("build-03")] });
        await WaitUntilAsync(() => viewModel.Hosts.Count == 2);

        Assert.Equal(["build-02", "build-03"], viewModel.Hosts.Select(host => host.Name));
        Assert.Equal("2 hosts", viewModel.Summary);
        Assert.False(viewModel.IsEmpty);

        source.Update(new ServerWidgetSettings());
        await WaitUntilAsync(() => viewModel.IsEmpty);
        Assert.Equal("0 hosts", viewModel.Summary);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task AHostWhoseKeyIsNotKnownYet_IsNotConnectedToUntilTheUserTrustsIt()
    {
        var viewModel = CreateViewModel(Host("raspi-home"));
        viewModel.Start();
        var host = viewModel.Hosts[0];
        _probe.Enqueue("raspi-home", new ProbeException(ProbeFailureKind.HostKeyUnknown, "The host key is not known."));

        await viewModel.CheckAsync(host, CancellationToken.None);

        Assert.Equal(HostState.HostKeyUnknown, host.State);
        Assert.True(host.IsHostKeyProblem);
        Assert.Equal("raspi-home: host key is not trusted yet", host.FailureTitle);
        Assert.StartsWith("Meerkat only connects to hosts whose key is known.", host.FailureText);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task TrustingAKeyOfAHostThatDoesNotAnswer_LeavesTheHostInTrouble()
    {
        var viewModel = CreateViewModel(Host("raspi-home"));
        viewModel.Start();
        var host = viewModel.Hosts[0];
        _probe.Enqueue("raspi-home", new ProbeException(ProbeFailureKind.HostKeyChanged, "The host key has changed.", "SHA256:abc"));
        await viewModel.CheckAsync(host, CancellationToken.None);
        _probe.Enqueue("raspi-home", new ProbeException(ProbeFailureKind.Unreachable, "SSH timeout"));

        await viewModel.TrustHostKeyCommand.ExecuteAsync(host);

        // The key is no longer the problem, the connection is; and the row is free for the next attempt.
        Assert.Equal(HostState.Unreachable, host.State);
        Assert.False(host.IsBusy);
        Assert.Equal("Not reachable", host.FailureTitle);
        Assert.Contains("SSH timeout", host.FailureText);
        Assert.Single(viewModel.Alerts);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task ARefusedSignIn_IsToldApartFromAHostThatIsDown()
    {
        var viewModel = CreateViewModel(Host("build-01"));
        viewModel.Start();
        var host = viewModel.Hosts[0];
        await viewModel.CheckAsync(host, CancellationToken.None);
        _probe.Enqueue("build-01", new ProbeException(ProbeFailureKind.AuthenticationFailed, "Permission denied (publickey)"));

        await viewModel.CheckAsync(host, CancellationToken.None);

        // The host answers, so waiting will not help: the key or the password has to be put right.
        Assert.Equal(HostState.AuthenticationFailed, host.State);
        Assert.Equal("Sign-in failed", host.FailureTitle);
        Assert.Contains("Permission denied (publickey)", host.FailureText);
        Assert.Contains("last contact", host.FailureText);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task AnErrorThatIsNoneOfTheProbe_CountsAsNotReachable()
    {
        var viewModel = CreateViewModel(Host("build-01"));
        viewModel.Start();
        var host = viewModel.Hosts[0];
        _probe.Enqueue("build-01", new IOException("The pipe has been ended."));

        await viewModel.CheckAsync(host, CancellationToken.None);

        Assert.Equal(HostState.Unreachable, host.State);
        Assert.Contains("The pipe has been ended.", host.FailureText);

        // Never having answered, there is no last contact to name.
        Assert.DoesNotContain("last contact", host.FailureText);
        await viewModel.StopAsync();
    }

    [Fact]
    public async Task ATerminalThatCannotBeOpenedFromThePage_IsReportedThereUntilItWorks()
    {
        var viewModel = CreateViewModel(Host("build-01"));
        viewModel.Start();
        _probe.TerminalFailure = new InvalidOperationException("ssh.exe was not found.");

        viewModel.OpenTerminalCommand.Execute(viewModel.Hosts[0]);
        Assert.Equal("The terminal could not be opened: ssh.exe was not found.", viewModel.ActionError);

        _probe.TerminalFailure = null;
        viewModel.OpenTerminalCommand.Execute(viewModel.Hosts[0]);
        Assert.Null(viewModel.ActionError);

        viewModel.ToggleExpandedCommand.Execute(viewModel.Hosts[0]);
        viewModel.ToggleExpandedCommand.Execute(viewModel.Hosts[0]);
        Assert.False(viewModel.Hosts[0].IsExpanded);
        await viewModel.StopAsync();
    }

    private ServerWidgetViewModel CreateViewModel(params ServerHost[] hosts)
    {
        _settingsStore.Save(ServerWidget.WidgetId, new ServerWidgetSettings { Hosts = [.. hosts] });
        return new ServerWidgetViewModel(_probe, new ServerSettingsSource(_settingsStore), _overlayState, _overlayCommands, TimeProvider.System);
    }

    private static ServerHost Host(string name, bool isPaused = false) => new() { Name = name, Address = name, IsPaused = isPaused };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
