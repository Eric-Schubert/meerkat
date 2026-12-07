using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meerkat.Platform.MacOS.Native;

namespace Meerkat.Platform.MacOS.Tests;

public sealed class DesktopNotificationsTests
{
    // The framework ends a process that is not an app, so a program outside one does not ask it.
    [Fact]
    public async Task OutsideAnApp_NoNotificationIsShown_AndNothingIsAsked()
    {
        using var notifications = new MacDesktopNotifications(bundlePath: null);

        Assert.False(notifications.IsSupported);
        await Assert.ThrowsAsync<NotSupportedException>(() => notifications.ShowAsync("Title", "Message"));
    }

    [OnMacOSFact]
    public void InsideAnApp_TheFrameworkIsThere()
    {
        using var notifications = new MacDesktopNotifications("/Applications/Meerkat.app");

        Assert.True(notifications.IsSupported);
    }

    // What the framework hands back comes through the block to what the call belongs to. A block needs the
    // runtime of macOS, whose class it names.
    [OnMacOSFact]
    public unsafe void ABlock_CallsItsFunction_WithWhatItWasMadeFor()
    {
        var answer = new StrongBox<bool>();
        delegate* unmanaged<nint, byte, void> invoke = &Answer;
        using var block = new ObjCBlock((nint)invoke, answer);

        var function = (delegate* unmanaged<nint, byte, void>)ObjCBlock.InvokeOf(block.Pointer);
        function(block.Pointer, 1);

        Assert.True(answer.Value);
    }

    [UnmanagedCallersOnly]
    private static void Answer(nint block, byte value) =>
        ((StrongBox<bool>)ObjCBlock.TargetOf(block)!).Value = value != 0;
}
