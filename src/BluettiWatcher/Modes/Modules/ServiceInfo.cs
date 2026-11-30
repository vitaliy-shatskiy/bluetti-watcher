namespace BluettiWatcher.Modes.Modules;

/// <summary>One installed service: its key name, display name, run state and start type (<c>automatic</c>, <c>delayedAutomatic</c>, <c>manual</c>, <c>disabled</c>, <c>boot</c>, <c>system</c>).</summary>
internal sealed record ServiceInfo(string Name, string DisplayName, ServiceRunState State, string StartType);
