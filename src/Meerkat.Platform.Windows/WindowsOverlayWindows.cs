using System.Runtime.InteropServices;

namespace Meerkat.Platform.Windows;

/// <summary>
/// The overlay windows on Windows. A window that is drawn by composition gets every click within its
/// bounds, also where it is transparent, so what is clickable is cut out as the region of the window.
/// </summary>
internal sealed class WindowsOverlayWindows : IOverlayWindows
{
    private const int ExtendedStyle = -20;
    private const long ToolWindow = 0x00000080;
    private const long NoActivate = 0x08000000;
    private const long Topmost = 0x00000008;
    private const int CombineOr = 2;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivation = 0x0010;
    private static readonly IntPtr AboveOthers = new(-1);
    private static readonly IntPtr AmongOthers = new(-2);

    public void Configure(nint window, OverlayWindowKind kind, bool above = true)
    {
        // A tool window is left out of Alt+Tab and the taskbar. No-activate keeps the keyboard in the
        // application below even when the window is clicked.
        var style = GetWindowLongPtr(window, ExtendedStyle).ToInt64() | ToolWindow;
        style = kind == OverlayWindowKind.StatusBar ? style | NoActivate : style & ~NoActivate;
        SetWindowLongPtr(window, ExtendedStyle, new IntPtr(style));
        SetLevel(window, above);
    }

    // Above the windows of other programs, or among them. The toolkit asks for the same, but Windows does
    // not let a program in the background lift a window over the one the user works in, and does not
    // say so: a bar that got behind that window while it could be covered would stay there when its
    // pin is put back in. A thread that shares the input of that window is let, so for that one request
    // this one does.
    private static void SetLevel(nint window, bool above)
    {
        _ = SetWindowPos(window, above ? AboveOthers : AmongOthers, 0, 0, 0, 0, NoMove | NoSize | NoActivation);
        if (!above || IsAbove(window))
        {
            return;
        }

        var own = GetCurrentThreadId();
        var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        if (front == 0 || front == own || !AttachThreadInput(own, front, attach: true))
        {
            return;
        }

        _ = SetWindowPos(window, AboveOthers, 0, 0, 0, 0, NoMove | NoSize | NoActivation);
        _ = AttachThreadInput(own, front, attach: false);
    }

    private static bool IsAbove(nint window) => (GetWindowLongPtr(window, ExtendedStyle).ToInt64() & Topmost) != 0;

    public void SetClickableArea(nint window, IReadOnlyList<PixelRectangle>? rectangles)
    {
        if (rectangles is null)
        {
            _ = SetWindowRgn(window, IntPtr.Zero, redraw: true);
            return;
        }

        // An empty region, which the rectangles are added to; with none of them the window takes nothing.
        var region = CreateRectRgn(0, 0, 0, 0);
        foreach (var rectangle in rectangles)
        {
            var part = CreateRectRgn(rectangle.X, rectangle.Y, rectangle.X + rectangle.Width, rectangle.Y + rectangle.Height);
            _ = CombineRgn(region, region, part, CombineOr);
            DeleteObject(part);
        }

        // The window owns the region from here on; only one that was refused is ours to delete.
        if (SetWindowRgn(window, region, redraw: true) == 0)
        {
            DeleteObject(region);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint from, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
