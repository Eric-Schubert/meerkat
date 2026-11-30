using Meerkat.App.Interop;

namespace Meerkat.App.Overlay;

/// <summary>What <see cref="CaptureExclusion"/> needs of Windows: the windows of this program and what a capture makes of them.</summary>
public interface ICaptureWindows
{
    /// <summary>False on a Windows that cannot leave a window out of what is captured.</summary>
    bool CanExclude { get; }

    /// <summary>The top-level windows of this program that are shown right now.</summary>
    IReadOnlyList<IntPtr> GetVisibleWindows();

    bool IsExcluded(IntPtr window);

    void SetExcluded(IntPtr window, bool excluded);

    /// <summary>Reports every window of this program the moment it is shown, until the result is disposed of.</summary>
    IDisposable WatchShown(Action<IntPtr> onShown);
}

/// <summary>
/// Keeps every window of Meerkat out of what others see of the screen: a shared screen, a recording, a
/// screenshot. The user goes on seeing them. Windows are caught as they are shown, whoever opens them, so
/// that menus, tooltips and the windows of plugins are covered as well.
/// </summary>
/// <remarks>
/// Only windows that are shown are ever touched. A program has windows nobody is meant to see, such as
/// the owners WPF gives windows that stay out of the taskbar. Windows draws such a window on the screen,
/// empty and impossible to close, once what captures make of it was changed and changed back.
/// </remarks>
public sealed class CaptureExclusion(ICaptureWindows windows) : IDisposable
{
    private IDisposable? _watch;

    /// <summary>
    /// Windows leaves a window out of captures from version 2004 of Windows 10 on. Before that it can
    /// only blacken it, which would blacken the whole screen: the status bar's window spans all of it.
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    public bool IsEnabled { get; private set; }

    /// <summary>Must be called on the UI thread: that is where Windows reports the windows that are shown to.</summary>
    public void SetEnabled(bool enabled)
    {
        enabled &= windows.CanExclude;
        if (enabled == IsEnabled)
        {
            return;
        }

        IsEnabled = enabled;

        // Kept once it was needed, also while switched off: a window that is hidden now is still as it
        // was left, and is put right when it is shown again.
        _watch ??= windows.WatchShown(Apply);
        foreach (var window in windows.GetVisibleWindows())
        {
            Apply(window);
        }
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _watch = null;
    }

    private void Apply(IntPtr window)
    {
        if (windows.IsExcluded(window) != IsEnabled)
        {
            windows.SetExcluded(window, IsEnabled);
        }
    }
}

/// <summary>The windows of the running program, as Windows knows them.</summary>
public sealed class ProcessCaptureWindows : ICaptureWindows
{
    private readonly uint _processId = (uint)Environment.ProcessId;

    public bool CanExclude => CaptureExclusion.IsSupported;

    public IReadOnlyList<IntPtr> GetVisibleWindows()
    {
        var found = new List<IntPtr>();
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if (processId == _processId && NativeMethods.IsWindowVisible(window))
                {
                    found.Add(window);
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    public bool IsExcluded(IntPtr window) =>
        NativeMethods.GetWindowDisplayAffinity(window, out var affinity) && affinity == NativeMethods.WdaExcludeFromCapture;

    public void SetExcluded(IntPtr window, bool excluded) =>
        NativeMethods.SetWindowDisplayAffinity(window, excluded ? NativeMethods.WdaExcludeFromCapture : NativeMethods.WdaNone);

    public IDisposable WatchShown(Action<IntPtr> onShown) => new ShownWatch(_processId, onShown);

    private sealed class ShownWatch : IDisposable
    {
        // Kept in a field: Windows calls it for as long as the hook is set, and must find it alive.
        private readonly NativeMethods.WinEventProc _onWindowEvent;
        private readonly Action<IntPtr> _onShown;
        private IntPtr _hook;

        public ShownWatch(uint processId, Action<IntPtr> onShown)
        {
            _onShown = onShown;
            _onWindowEvent = OnWindowEvent;
            _hook = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectShow,
                NativeMethods.EventObjectShow,
                IntPtr.Zero,
                _onWindowEvent,
                processId,
                0,
                NativeMethods.WinEventOutOfContext);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
        }

        private void OnWindowEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time)
        {
            // Only windows themselves, not what lies in them. The event comes after the fact, so the window
            // may be hidden again by now; and one that is not a top-level window is refused by Windows.
            if (window != IntPtr.Zero
                && objectId == NativeMethods.ObjIdWindow
                && childId == 0
                && NativeMethods.IsWindowVisible(window))
            {
                _onShown(window);
            }
        }
    }
}
