using Meerkat.App.Interop;

namespace Meerkat.App.Overlay;

/// <summary>
/// Keeps every window of Meerkat out of what others see of the screen: a shared screen, a recording, a
/// screenshot. The user goes on seeing them. Windows are caught as they appear, whoever opens them, so
/// that menus, tooltips and the windows of plugins are covered as well.
/// </summary>
public sealed class CaptureExclusion : IDisposable
{
    // Kept in a field: Windows calls it for as long as the hook is set, and must find it alive.
    private readonly NativeMethods.WinEventProc _onWindowEvent;
    private readonly uint _processId = (uint)Environment.ProcessId;
    private IntPtr _hook;

    public CaptureExclusion()
    {
        _onWindowEvent = OnWindowEvent;
    }

    /// <summary>
    /// Windows leaves a window out of captures from version 2004 of Windows 10 on. Before that it can
    /// only blacken it, which would blacken the whole screen: the status bar's window spans all of it.
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    public bool IsEnabled { get; private set; }

    /// <summary>Must be called on the UI thread: that is where Windows reports new windows to.</summary>
    public void SetEnabled(bool enabled)
    {
        enabled &= IsSupported;
        if (enabled == IsEnabled)
        {
            return;
        }

        IsEnabled = enabled;
        if (enabled)
        {
            _hook = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectCreate,
                NativeMethods.EventObjectShow,
                IntPtr.Zero,
                _onWindowEvent,
                _processId,
                0,
                NativeMethods.WinEventOutOfContext);
        }
        else
        {
            Unhook();
        }

        // The windows that are there already, shown or not.
        var affinity = enabled ? NativeMethods.WdaExcludeFromCapture : NativeMethods.WdaNone;
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if (processId == _processId)
                {
                    NativeMethods.SetWindowDisplayAffinity(window, affinity);
                }

                return true;
            },
            IntPtr.Zero);
    }

    public void Dispose() => Unhook();

    private void Unhook()
    {
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void OnWindowEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time)
    {
        // Only windows themselves, not what lies in them, and not the event of a window going away, which
        // lies between the two that are asked for. A window that is not a top-level one is refused by Windows.
        if (IsEnabled
            && window != IntPtr.Zero
            && objectId == NativeMethods.ObjIdWindow
            && childId == 0
            && eventType is NativeMethods.EventObjectCreate or NativeMethods.EventObjectShow)
        {
            NativeMethods.SetWindowDisplayAffinity(window, NativeMethods.WdaExcludeFromCapture);
        }
    }
}
