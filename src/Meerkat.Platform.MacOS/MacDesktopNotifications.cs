using System.Runtime.InteropServices;
using Meerkat.Platform.MacOS.Native;

namespace Meerkat.Platform.MacOS;

/// <summary>
/// The notifications of macOS, through the UserNotifications framework. macOS shows them as those of Meerkat,
/// with its name and icon, and lists Meerkat under System Settings → Notifications, where the user decides how
/// they are shown. The first one makes macOS ask whether Meerkat may show any.
/// </summary>
/// <param name="bundlePath">The app Meerkat runs as. Only an app may show notifications; a program outside one
/// makes the framework end the process.</param>
internal sealed class MacDesktopNotifications(string? bundlePath) : IDesktopNotifications, IDisposable
{
    private const string Library = "/System/Library/Frameworks/UserNotifications.framework/UserNotifications";
    private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string DelegateClassName = "MeerkatNotificationCenterDelegate";

    private const long AuthorizationSound = 1 << 1;
    private const long AuthorizationAlert = 1 << 2;
    private const nuint PresentList = 1 << 3;
    private const nuint PresentBanner = 1 << 4;

    // A block may still be released by the framework after it called it, so it is freed some time later.
    private static readonly TimeSpan BlockLifetime = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private nint _center;
    private nint _delegate;

    public bool IsSupported => bundlePath is not null && LoadsFramework();

    public async Task ShowAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        if (!IsSupported)
        {
            throw new NotSupportedException("Meerkat shows notifications on macOS only when it runs as an app.");
        }

        var center = Center();

        // Asked every time, as the user may have changed it in System Settings meanwhile; macOS asks the user the
        // first time only, and answers at once afterwards.
        if (!await RequestAuthorizationAsync(center, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "macOS does not let Meerkat show notifications. They are switched on under System Settings → Notifications → Meerkat.");
        }

        await AddAsync(center, title, message, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_center != 0 && _delegate != 0)
            {
                ObjC.Set(_center, "setDelegate:", (nint)0);
            }

            if (_delegate != 0)
            {
                ObjC.objc_msgSend(_delegate, ObjC.Selector("release"));
                _delegate = 0;
            }
        }
    }

    private static bool LoadsFramework() => NativeLibrary.TryLoad(Library, out _) && ObjC.Class("UNUserNotificationCenter") != 0;

    private static unsafe Task<bool> RequestAuthorizationAsync(nint center, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        delegate* unmanaged<nint, byte, nint, void> invoke = &OnAuthorization;
        var block = new ObjCBlock((nint)invoke, answer);
        objc_msgSend_long_nint(center, ObjC.Selector("requestAuthorizationWithOptions:completionHandler:"), AuthorizationAlert | AuthorizationSound, block.Pointer);
        return Await(answer, block, cancellationToken);
    }

    private static unsafe Task<bool> AddAsync(nint center, string title, string message, CancellationToken cancellationToken)
    {
        var content = ObjC.objc_msgSend(ObjC.Get(ObjC.Class("UNMutableNotificationContent"), "alloc"), ObjC.Selector("init"));
        ObjC.Set(content, "setTitle:", ObjC.ToNSString(title));
        ObjC.Set(content, "setBody:", ObjC.ToNSString(message));

        // Without a trigger it is shown at once; each has its own identifier, so none replaces another.
        var request = ObjC.objc_msgSend_nint_nint_nint(
            ObjC.Class("UNNotificationRequest"),
            ObjC.Selector("requestWithIdentifier:content:trigger:"),
            ObjC.ToNSString(Guid.NewGuid().ToString()),
            content,
            0);
        ObjC.objc_msgSend(content, ObjC.Selector("release"));

        var added = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        delegate* unmanaged<nint, nint, void> invoke = &OnAdded;
        var block = new ObjCBlock((nint)invoke, added);
        objc_msgSend_nint_nint(center, ObjC.Selector("addNotificationRequest:withCompletionHandler:"), request, block.Pointer);
        return Await(added, block, cancellationToken);
    }

    private static async Task<bool> Await(TaskCompletionSource<bool> answer, ObjCBlock block, CancellationToken cancellationToken)
    {
        try
        {
            return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = Task.Delay(BlockLifetime, CancellationToken.None).ContinueWith(_ => block.Dispose(), TaskScheduler.Default);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnAuthorization(nint block, byte granted, nint error)
    {
        if (ObjCBlock.TargetOf(block) is TaskCompletionSource<bool> answer)
        {
            if (error != 0)
            {
                answer.TrySetException(new InvalidOperationException(Describe(error)));
            }
            else
            {
                answer.TrySetResult(granted != 0);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnAdded(nint block, nint error)
    {
        if (ObjCBlock.TargetOf(block) is TaskCompletionSource<bool> added)
        {
            if (error != 0)
            {
                added.TrySetException(new InvalidOperationException(Describe(error)));
            }
            else
            {
                added.TrySetResult(true);
            }
        }
    }

    // macOS keeps the notifications of the app the user works in to itself and only lists them. Meerkat becomes
    // that app whenever its panel or a window of it has the keyboard, so it asks for them to be shown anyway.
    [UnmanagedCallersOnly]
    private static unsafe void OnWillPresent(nint self, nint selector, nint center, nint notification, nint completion)
    {
        var invoke = (delegate* unmanaged<nint, nuint, void>)ObjCBlock.InvokeOf(completion);
        invoke(completion, PresentBanner | PresentList);
    }

    private static string Describe(nint error) =>
        ObjC.ToText(ObjC.Get(error, "localizedDescription")) ?? "macOS gave no reason.";

    private static unsafe nint CreateDelegateClass()
    {
        var existing = ObjC.Class(DelegateClassName);
        if (existing != 0)
        {
            return existing;
        }

        var delegateClass = objc_allocateClassPair(ObjC.Class("NSObject"), DelegateClassName, 0);
        delegate* unmanaged<nint, nint, nint, nint, nint, void> willPresent = &OnWillPresent;
        class_addMethod(delegateClass, ObjC.Selector("userNotificationCenter:willPresentNotification:withCompletionHandler:"), (nint)willPresent, "v@:@@@?");
        objc_registerClassPair(delegateClass);
        return delegateClass;
    }

    private nint Center()
    {
        lock (_gate)
        {
            if (_center == 0)
            {
                _center = ObjC.Get(ObjC.Class("UNUserNotificationCenter"), "currentNotificationCenter");

                // The center holds its delegate weakly, so Meerkat keeps it.
                _delegate = ObjC.objc_msgSend(ObjC.Get(CreateDelegateClass(), "alloc"), ObjC.Selector("init"));
                ObjC.Set(_center, "setDelegate:", _delegate);
            }

            return _center;
        }
    }

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_long_nint(nint receiver, nint selector, long first, nint second);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_nint_nint(nint receiver, nint selector, nint first, nint second);

    [DllImport(ObjCLibrary, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint objc_allocateClassPair(nint superclass, string name, nint extraBytes);

    [DllImport(ObjCLibrary)]
    private static extern void objc_registerClassPair(nint objectClass);

    [DllImport(ObjCLibrary, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool class_addMethod(nint objectClass, nint selector, nint implementation, string types);
}
