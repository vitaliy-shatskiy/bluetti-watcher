using System.Runtime.InteropServices;

namespace BluettiWatcher.Runtime;

/// <summary>A run of readings off mains with a SOC: indexes into the rows, both ends included.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct Cut(int Start, int End);
