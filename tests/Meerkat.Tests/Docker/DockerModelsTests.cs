using System.IO;
using Meerkat.Ssh;
using Meerkat.Widgets.Docker.Containers;
using Meerkat.Widgets.Docker.Security;
using Meerkat.Widgets.Docker.Settings;
using Meerkat.Widgets.Docker.ViewModels;

namespace Meerkat.Tests.Docker;

/// <summary>How the Docker widget words a failure, which vulnerabilities it reports, and how it signs in to a machine.</summary>
public sealed class DockerModelsTests
{
    // ---- Failures ----

    [Fact]
    public void AFailureTheUserCanFixInTheSettings_OffersTheWayThere()
    {
        var wsl = Card(ContainerFailureKind.WslUnavailable, exitCode: -1);
        var signIn = Card(ContainerFailureKind.AuthenticationFailed, exitCode: 255);
        var unknownKey = Card(ContainerFailureKind.HostKeyUnknown, exitCode: 255);

        Assert.Equal(("WSL not reachable", "Choose distribution", true), (wsl.Title, wsl.SettingsAction, wsl.IsWarning));
        Assert.Equal("The distribution \"build\" was not found or does not start.", wsl.Message);
        Assert.Equal(("Sign-in to build failed", "Open settings", true), (signIn.Title, signIn.SettingsAction, signIn.IsWarning));
        Assert.Equal(("build is not trusted yet", "Open settings"), (unknownKey.Title, unknownKey.SettingsAction));

        // What was run and how it ended is kept for whoever wants to look into it.
        Assert.Equal("docker ps -a\n→ exit code 255", signIn.Detail);
    }

    [Fact]
    public void AFailureNothingInTheSettingsWouldFix_OffersNoWayThere()
    {
        var daemon = Card(ContainerFailureKind.DaemonUnavailable, exitCode: 1);
        var permission = Card(ContainerFailureKind.PermissionDenied, exitCode: 1);
        var ssh = Card(ContainerFailureKind.SshUnavailable, exitCode: null);
        var unreachable = Card(ContainerFailureKind.HostUnreachable, exitCode: null);

        Assert.Equal(("Docker daemon is not running", false), (daemon.Title, daemon.IsWarning));
        Assert.Equal("the output of the command", daemon.Detail);
        Assert.Equal("Not allowed to use Docker", permission.Title);
        Assert.Equal("SSH client not found", ssh.Title);
        Assert.Equal(("build not reachable", "the output of the command", "docker ps -a"), (unreachable.Title, unreachable.Message, unreachable.Detail));
        Assert.All([daemon, permission, ssh, unreachable], card => Assert.Null(card.SettingsAction));
    }

    [Fact]
    public void AChangedHostKey_IsAnErrorAndNeverSomethingToClickAway()
    {
        var card = Card(ContainerFailureKind.HostKeyChanged, exitCode: 255);

        // The host may have been reinstalled, or someone listens in; Meerkat must not decide which.
        Assert.Equal(("The host key of build has changed", false), (card.Title, card.IsWarning));
        Assert.Contains("does not connect until this is cleared up", card.Message);
        Assert.Contains("ssh-keygen -R", card.Message);
    }

    [Fact]
    public void WhatFitsNoKnownKind_IsShownWithWhatDockerSaid()
    {
        var other = Card(ContainerFailureKind.Other, exitCode: 125);
        var unexpected = ContainerFailureViewModel.From(new IOException("The pipe has been ended."), "build");

        Assert.Equal(("Docker query failed", "The Docker command exited with an error.", "the output of the command"), (other.Title, other.Message, other.Detail));
        Assert.Equal(("Docker query failed", "The pipe has been ended."), (unexpected.Title, unexpected.Detail));
    }

    // ---- Which vulnerabilities are shown and reported ----

    [Fact]
    public void AVulnerabilityNobodyHasFixedYet_IsNotShownUnlessAskedFor()
    {
        var settings = new DockerSecuritySettings();
        var open = Finding("CVE-2026-0001", VulnerabilitySeverity.Critical, fixedVersion: null);
        var fixable = Finding("CVE-2026-0002", VulnerabilitySeverity.Critical, fixedVersion: "3.0.14");

        // It leaves nothing to do; listing it would bury the ones that can be closed today.
        Assert.False(settings.IsShown(open));
        Assert.True(settings.IsShown(fixable));

        settings.OnlyFixable = false;
        Assert.True(settings.IsShown(open));
        Assert.True(settings.IsReported(open));
    }

    [Fact]
    public void WhatIsReported_FollowsTheThresholdTheUserChose()
    {
        var settings = new DockerSecuritySettings();
        var critical = Finding("CVE-2026-0001", VulnerabilitySeverity.Critical);
        var high = Finding("CVE-2026-0002", VulnerabilitySeverity.High);
        var medium = Finding("CVE-2026-0003", VulnerabilitySeverity.Medium);

        Assert.Equal([true, false, false], new[] { critical, high, medium }.Select(settings.IsReported));

        settings.ReportFrom = ReportThreshold.High;
        Assert.Equal([true, true, false], new[] { critical, high, medium }.Select(settings.IsReported));

        // Listed on the page all the same, only never brought to the status bar.
        settings.ReportFrom = ReportThreshold.Never;
        Assert.Equal([false, false, false], new[] { critical, high, medium }.Select(settings.IsReported));
        Assert.True(settings.IsShown(critical));
    }

    [Fact]
    public void AnIgnoredVulnerability_IsNeitherShownNorReportedWhateverItsSpelling()
    {
        var settings = new DockerSecuritySettings { Ignored = [new IgnoredVulnerability { Id = "cve-2026-0001", Package = "openssl" }] };
        var finding = Finding("CVE-2026-0001", VulnerabilitySeverity.Critical);

        Assert.True(settings.IsIgnored("CVE-2026-0001"));
        Assert.False(settings.IsShown(finding));
        Assert.False(settings.IsReported(finding));

        // A copy is the page's to edit; what the widget works with must not change under it.
        var copy = settings.Clone();
        copy.Ignored.Clear();
        Assert.Single(settings.Ignored);
        Assert.True(copy.IsReported(finding));
    }

    [Fact]
    public void ATimeOfDay_MayBeEnteredWithOrWithoutALeadingZero()
    {
        Assert.True(DockerSecuritySettings.TryParseTime(" 7:05 ", out var short7));
        Assert.True(DockerSecuritySettings.TryParseTime("07:05", out var long7));
        Assert.Equal(new TimeOnly(7, 5), short7);
        Assert.Equal(short7, long7);
        Assert.False(DockerSecuritySettings.TryParseTime("25:00", out _));
        Assert.False(DockerSecuritySettings.TryParseTime(null, out _));

        // A time in the settings file that is none falls back to the default instead of stopping the scan.
        Assert.Equal(new TimeOnly(12, 30), new DockerSecuritySettings { DailyScanTime = "noon" }.EffectiveDailyScanTime);
    }

    // ---- Signing in to a machine ----

    [Fact]
    public void ThePassword_IsOnlyHandedOverWhereTheMachineIsSignedInToWithOne()
    {
        var machine = new SshMachine { Name = "  ", Address = " build.example.org ", User = "  ", Port = 2222, Authentication = SshAuthentication.KeyFile, KeyFile = @" C:\keys\build " };
        var host = DockerHost.From(machine, new DockerMachineUse { MachineId = machine.Id, AllowActions = true, ScanImages = true }, defaultIntervalSeconds: 20);

        var withKey = host.ToTarget("secret");

        // A stored password must not travel with a connection that signs in with a key.
        Assert.Equal(new SshTarget("build.example.org", null, 2222, SshAuthentication.KeyFile, @"C:\keys\build", null), withKey);
        Assert.Equal(("build.example.org", $"machine/{machine.Id}", 20d, true, true), (host.DisplayName, host.SecretKey, host.IntervalSeconds, host.AllowActions, host.ScanImages));

        host.Authentication = SshAuthentication.Password;
        Assert.Equal("secret", host.ToTarget("secret").Password);
    }

    [Fact]
    public void AMachineWithItsOwnInterval_KeepsItAndACopyIsIndependent()
    {
        var machine = new SshMachine { Name = "build", Address = "build.example.org" };
        var host = DockerHost.From(machine, new DockerMachineUse { MachineId = machine.Id, IntervalSeconds = 45 }, defaultIntervalSeconds: 20);

        var copy = host.Clone();
        copy.Name = "renamed";

        Assert.Equal(45, host.IntervalSeconds);
        Assert.Equal(("build", "renamed", host.Id), (host.DisplayName, copy.DisplayName, copy.Id));
    }

    private static ContainerFailureViewModel Card(ContainerFailureKind kind, int? exitCode) =>
        ContainerFailureViewModel.From(new ContainerProviderException(kind, "docker ps -a", exitCode, "the output of the command"), "build");

    private static Vulnerability Finding(string id, VulnerabilitySeverity severity, string? fixedVersion = "1.2.3") =>
        new(id, severity, "openssl", "1.0.0", fixedVersion, Title: null, Url: null, LayerId: null);
}
