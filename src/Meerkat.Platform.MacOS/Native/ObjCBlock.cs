using System.Runtime.InteropServices;

namespace Meerkat.Platform.MacOS.Native;

/// <summary>
/// A block of Objective-C that calls a function of .NET, for the frameworks that answer through one. It is laid
/// out as the compiler lays out a block that captures nothing, with one field more that tells the function what
/// the call belongs to. As a global block it is neither copied nor freed by the runtime, so it lives as long as
/// this object.
/// </summary>
internal sealed class ObjCBlock : IDisposable
{
    private const int IsGlobal = 1 << 28;

    // isa, flags and reserved, invoke and descriptor come first, as in every block.
    private static readonly int ContextOffset = Marshal.OffsetOf<Layout>(nameof(Layout.Context)).ToInt32();

    private static readonly nint GlobalBlockClass = NativeLibrary.GetExport(
        NativeLibrary.Load("/usr/lib/libSystem.B.dylib"),
        "_NSConcreteGlobalBlock");

    private static readonly nint Descriptor = CreateDescriptor();

    private GCHandle _target;

    /// <param name="invoke">The function the block calls, with the block itself as its first argument.</param>
    /// <param name="target">What the function finds through <see cref="TargetOf"/>.</param>
    public ObjCBlock(nint invoke, object target)
    {
        _target = GCHandle.Alloc(target);
        Pointer = Marshal.AllocHGlobal(Marshal.SizeOf<Layout>());
        Marshal.StructureToPtr(
            new Layout
            {
                Isa = GlobalBlockClass,
                Flags = IsGlobal,
                Invoke = invoke,
                Descriptor = Descriptor,
                Context = GCHandle.ToIntPtr(_target),
            },
            Pointer,
            fDeleteOld: false);
    }

    /// <summary>The block, to hand to Objective-C.</summary>
    public nint Pointer { get; private set; }

    /// <summary>What the block was made for, inside the function it calls.</summary>
    public static object? TargetOf(nint block) =>
        GCHandle.FromIntPtr(Marshal.ReadIntPtr(block, ContextOffset)).Target;

    /// <summary>The function a block of somebody else calls, for a block Meerkat is handed to call.</summary>
    public static nint InvokeOf(nint block) => Marshal.ReadIntPtr(block, Marshal.OffsetOf<Layout>(nameof(Layout.Invoke)).ToInt32());

    public void Dispose()
    {
        if (Pointer != 0)
        {
            Marshal.FreeHGlobal(Pointer);
            Pointer = 0;
        }

        if (_target.IsAllocated)
        {
            _target.Free();
        }
    }

    // The same for every block: no copy or dispose helpers, and the size of the block.
    private static nint CreateDescriptor()
    {
        var descriptor = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(descriptor, 0, 0);
        Marshal.WriteIntPtr(descriptor, IntPtr.Size, Marshal.SizeOf<Layout>());
        return descriptor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Layout
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public nint Descriptor;
        public nint Context;
    }
}
