using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Meerkat.Widgets.Docker.Containers;

namespace Meerkat.Widgets.Docker.ViewModels;

public enum ContainerStatusKind
{
    Running,
    Restarting,
    Paused,
    Stopped,
}

/// <summary>A container that ended on its own, and what is known about why.</summary>
/// <param name="Since">When Meerkat noticed; shown as the age of the alert.</param>
public sealed record ContainerCrash(string Title, string Detail, DateTimeOffset Since)
{
    // What a program ends with when it is asked to stop: SIGINT and SIGTERM.
    private static readonly int[] StopRequestCodes = [130, 143];

    /// <summary>
    /// Decides whether a container that stopped running crashed, and describes it; null for an end that
    /// somebody asked for or that is simply the end of the container's work.
    /// </summary>
    /// <param name="exit">What Docker's events say.</param>
    /// <param name="statusExitCode">The exit code from the container list, which outlives the events.</param>
    public static ContainerCrash? From(string name, ContainerExit exit, int? statusExitCode, DateTimeOffset now)
    {
        var code = exit.ExitCode ?? statusExitCode;
        if (exit.OutOfMemory)
        {
            return new ContainerCrash($"{name} ran out of memory", code is null ? "Ended by Docker" : $"Exit code {code}", now);
        }

        if (exit.WasRequested || code is null or 0)
        {
            return null;
        }

        // Without the events nobody knows who ended the container, so the codes of an ordinary stop count as one.
        if (exit.ExitCode is null && StopRequestCodes.Contains(code.Value))
        {
            return null;
        }

        return new ContainerCrash($"{name} crashed", Describe(code.Value), now);
    }

    private static string Describe(int code) => code switch
    {
        137 => "Exit code 137 · killed, often for lack of memory",
        139 => "Exit code 139 · segmentation fault",
        _ => $"Exit code {code}",
    };
}

public sealed partial class ContainerRowViewModel : ObservableObject
{
    private const string NoValue = "–";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _image = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusKind))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    private string _state = string.Empty;

    /// <summary>Docker's own status phrase (e.g. "Up 2 hours"), shown as tooltip.</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private double _cpuPercent;

    [ObservableProperty]
    private string _cpuText = NoValue;

    [ObservableProperty]
    private string _memoryText = NoValue;

    [ObservableProperty]
    private string _memoryPercentText = string.Empty;

    [ObservableProperty]
    private bool _isLogTarget;

    /// <summary>Set while the container lies where it ended without anybody having asked for that.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCrashed))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private ContainerCrash? _crash;

    public ContainerRowViewModel(ContainerInfo info)
    {
        Id = info.Id;
        Apply(info);
    }

    public string Id { get; }

    public ContainerStatusKind StatusKind => State.ToLowerInvariant() switch
    {
        "running" => ContainerStatusKind.Running,
        "restarting" => ContainerStatusKind.Restarting,
        "paused" => ContainerStatusKind.Paused,
        _ => ContainerStatusKind.Stopped,
    };

    public string StatusText => StatusKind switch
    {
        ContainerStatusKind.Running => "running",
        ContainerStatusKind.Restarting => "restarting",
        ContainerStatusKind.Paused => "paused",
        _ => HasCrashed ? "crashed" : "stopped",
    };

    public bool HasCrashed => Crash is not null;

    public bool IsRunning => StatusKind == ContainerStatusKind.Running;

    public bool IsStopped => !IsRunning;

    public void Apply(ContainerInfo info)
    {
        Name = info.Name;
        Image = info.Image;
        State = info.State;
        Status = info.Status;
    }

    public void ApplyStats(ContainerStats? stats)
    {
        var culture = CultureInfo.CurrentCulture;
        CpuPercent = Math.Clamp(stats?.CpuPercent ?? 0, 0, 100);
        CpuText = stats?.CpuPercent is { } cpu ? FormatPercent(cpu, culture) : NoValue;
        MemoryText = stats?.MemoryUsageBytes is { } usage ? ByteSizeFormatter.Format(usage, culture) : NoValue;
        MemoryPercentText = stats is { MemoryUsageBytes: not null, MemoryPercent: { } percent }
            ? FormatPercent(percent, culture)
            : string.Empty;
    }

    public bool Matches(ContainerStats stats) =>
        (stats.Id.Length > 0 && (Id.StartsWith(stats.Id, StringComparison.Ordinal)
                                 || stats.Id.StartsWith(Id, StringComparison.Ordinal)))
        || (stats.Name.Length > 0 && stats.Name == Name);

    private static string FormatPercent(double value, CultureInfo culture) => $"{value.ToString("0.0", culture)} %";
}
