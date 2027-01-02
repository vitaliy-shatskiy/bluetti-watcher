using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

/// <summary>
/// The bytes of a VARIANT or PROPVARIANT in a call. The source generator passes a struct of this assembly as it is, but
/// <see cref="ComVariant"/> only when runtime marshalling is off for the whole assembly. The default value is VT_EMPTY. It
/// owns nothing: the <see cref="ComVariant"/> it came from, or <see cref="ToVariant"/> of an answer, is disposed.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct RawVariant
{
    private readonly long _header;
    private readonly nint _value;
    private readonly nint _second;

    public static RawVariant Of(ComVariant variant) => Unsafe.BitCast<ComVariant, RawVariant>(variant);

    public ComVariant ToVariant() => Unsafe.BitCast<RawVariant, ComVariant>(this);
}
