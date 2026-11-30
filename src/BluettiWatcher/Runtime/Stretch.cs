using System.Runtime.InteropServices;

namespace BluettiWatcher.Runtime;

/// <summary>A clean discharge between two SOC steps: the points dropped, the hours between the steps, the Wh the load drew.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct Stretch(double Drop, double Hours, double OutWh);
