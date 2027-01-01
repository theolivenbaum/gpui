using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Apple;

/// <summary>
/// Objective-C blocks without a compiler: global blocks (no captures, never copied or freed) whose invoke function is an
/// <see cref="UnmanagedCallersOnlyAttribute"/> method, and calls into blocks AppKit hands us. The layouts are the
/// Block ABI's <c>Block_literal_1</c> and <c>Block_descriptor_1</c>.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal static unsafe class ObjCBlocks
{
    private const int BlockIsGlobal = 1 << 28;

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public nuint Reserved;
        public nuint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Literal
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public void* Invoke;
        public Descriptor* Descriptor;
    }

    private static readonly nint s_globalBlockClass =
        NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");

    private static readonly Descriptor* s_descriptor = CreateDescriptor();

    private static Descriptor* CreateDescriptor()
    {
        // SAFETY: lives for the process; the runtime only reads it.
        var descriptor = (Descriptor*)NativeMemory.Alloc((nuint)sizeof(Descriptor));
        descriptor->Reserved = 0;
        descriptor->Size = (nuint)sizeof(Literal);
        return descriptor;
    }

    /// <summary>
    /// A global block calling <paramref name="invoke"/> with the block itself first, then the block's arguments. It is
    /// never freed, so make one per callback kind and reuse it.
    /// </summary>
    public static nint Global(void* invoke)
    {
        // SAFETY: a global block is never copied to the heap or released (Block_copy returns it as is), so this memory
        // only has to outlive every caller, which it does: it is never freed.
        var literal = (Literal*)NativeMemory.Alloc((nuint)sizeof(Literal));
        literal->Isa = s_globalBlockClass;
        literal->Flags = BlockIsGlobal;
        literal->Reserved = 0;
        literal->Invoke = invoke;
        literal->Descriptor = s_descriptor;
        return (nint)literal;
    }

    private static void* InvokeOf(nint block) => ((Literal*)block)->Invoke;

    /// <summary>Calls a <c>void (^)(void)</c> block.</summary>
    public static void Call(nint block)
    {
        if (block != 0)
        {
            // SAFETY: AppKit passed a live block of this signature.
            ((delegate* unmanaged<nint, void>)InvokeOf(block))(block);
        }
    }

    /// <summary>Calls a <c>void (^)(NSUInteger)</c> block, such as a presentation-options completion handler.</summary>
    public static void Call(nint block, nuint value)
    {
        if (block != 0)
        {
            // SAFETY: AppKit passed a live block of this signature.
            ((delegate* unmanaged<nint, nuint, void>)InvokeOf(block))(block, value);
        }
    }
}
