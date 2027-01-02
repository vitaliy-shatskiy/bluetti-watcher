using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>What the disk and the scheduler hold at one moment: all that is left of a run whose process ends there.</summary>
/// <param name="Before">The step the run was about to take.</param>
/// <param name="Data">A copy of the data folder.</param>
/// <param name="Task">The logon task; null when there was none.</param>
internal sealed record InstallImage(string Before, string Data, ScheduledTaskInfo? Task);
