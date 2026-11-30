using System.Runtime.InteropServices;

namespace BluettiWatcher.DtekWatcher;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct DtekWindow(DateTimeOffset Start, DateTimeOffset End);
