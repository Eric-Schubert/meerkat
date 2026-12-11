using Meerkat.Platform;

namespace Meerkat.Views.Tests;

/// <summary>Stands in for the system, and remembers what the windows asked of it.</summary>
internal sealed class NoOverlayWindows : IOverlayWindows
{
    public List<OverlayWindowKind> Configured { get; } = [];

    /// <summary>The area that was asked for last; null before any was.</summary>
    public IReadOnlyList<PixelRectangle>? Clickable { get; private set; }

    /// <summary>Whether the window configured last was to stay above the others.</summary>
    public bool Above { get; private set; } = true;

    public void Configure(nint window, OverlayWindowKind kind, bool above = true)
    {
        Configured.Add(kind);
        Above = above;
    }

    public void SetClickableArea(nint window, IReadOnlyList<PixelRectangle>? rectangles) => Clickable = rectangles;
}

/// <summary>Stands in for the setting of the system that turns animations off.</summary>
internal sealed class FakeSystemAnimations : ISystemAnimations
{
    public bool AreEnabled { get; set; } = true;
}
