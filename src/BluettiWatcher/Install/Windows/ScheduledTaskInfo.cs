namespace BluettiWatcher.Install.Windows;

/// <summary>A registered task as the scheduler gives it back; <paramref name="Sddl"/> holds its access list only (the DACL).</summary>
internal sealed record ScheduledTaskInfo(string Xml, string Sddl, ScheduledTaskState State, bool Enabled);
