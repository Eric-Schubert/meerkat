using System.Globalization;
using System.IO;
using Meerkat.Abstractions;
using Meerkat.Widgets.Git.Providers;
using Meerkat.Widgets.Git.Settings;
using Meerkat.Widgets.Git.ViewModels;

namespace Meerkat.Tests.Git;

/// <summary>How the Git widget puts a failure into words, and how loudly it reports it.</summary>
public sealed class GitFailureTests
{
    private static readonly GitTerminology GitHub = GitTerminology.For(GitProviderKind.GitHub);
    private static readonly DateTimeOffset LastRefreshed = new(2026, 11, 27, 15, 42, 0, TimeSpan.Zero);

    [Fact]
    public void AProviderThatCannotBeReached_IsAnErrorThatTheSettingsMayFix()
    {
        var failure = GitFailureViewModel.From(
            new GitProviderException(GitFailureKind.Unreachable, "No connection could be made."), GitHub, lastRefreshed: null);

        Assert.Equal(
            new GitFailureViewModel("GitHub is not reachable", "No connection could be made.", GitFailureIcon.Error, CanRenewToken: false, CanOpenSettings: true, WidgetSeverity.Error),
            failure);
    }

    [Fact]
    public void WhatWasLoadedBefore_IsSaidToBeStillShown()
    {
        var failure = GitFailureViewModel.From(
            new GitProviderException(GitFailureKind.Unreachable, "No connection could be made."), GitHub, LastRefreshed);

        // The rows stay on the page greyed out; the user should know how old they are.
        var time = LastRefreshed.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal($"No connection could be made. The last data from {time} is still shown greyed out.", failure.Message);
    }

    [Fact]
    public void ARateLimitWithoutAnEnd_OnlySaysThatTheWidgetWaits()
    {
        var failure = GitFailureViewModel.From(new GitProviderException(GitFailureKind.RateLimited, "API rate limit exceeded"), GitHub, LastRefreshed);

        // It resolves itself: worth a hint, not an alarm, and nothing in the settings would help.
        Assert.Equal("The widget pauses and tries again later.", failure.Message);
        Assert.Equal((GitFailureIcon.Clock, false, false, (WidgetSeverity?)WidgetSeverity.Warning), (failure.Icon, failure.CanRenewToken, failure.CanOpenSettings, failure.AlertSeverity));
    }

    [Fact]
    public void AnExpiredToken_CanBeRenewedRightFromTheMessage()
    {
        var failure = GitFailureViewModel.From(new GitProviderException(GitFailureKind.Unauthorized, "401 Unauthorized"), GitHub, lastRefreshed: null);

        Assert.Equal(("Access token expired or invalid", GitFailureIcon.Key, true), (failure.Title, failure.Icon, failure.CanRenewToken));
    }

    [Fact]
    public void AnythingElse_IsReportedAsAFailedRequestWithItsReason()
    {
        var refused = GitFailureViewModel.From(new GitProviderException(GitFailureKind.Other, "500 Internal Server Error"), GitHub, lastRefreshed: null);
        var unexpected = GitFailureViewModel.From(new InvalidDataException("The answer was no JSON."), GitTerminology.For(GitProviderKind.GitLab), lastRefreshed: null);

        Assert.Equal(("GitHub request failed", "500 Internal Server Error", (WidgetSeverity?)WidgetSeverity.Error), (refused.Title, refused.Message, refused.AlertSeverity));
        Assert.Equal(("GitLab request failed", "The answer was no JSON.", true), (unexpected.Title, unexpected.Message, unexpected.CanOpenSettings));
    }

    [Fact]
    public void NotBeingSetUpYet_IsNoProblemToReport()
    {
        var failure = GitFailureViewModel.NotConfigured(GitHub);

        Assert.Equal("Connect GitHub", failure.Title);
        Assert.Null(failure.AlertSeverity);
        Assert.True(failure.CanOpenSettings);
    }
}
