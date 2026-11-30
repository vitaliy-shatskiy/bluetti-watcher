namespace BluettiWatcher.Modes.Modules;

/// <summary>A query's answer: the service, or why it could not be read.</summary>
internal sealed record ServiceQuery(ServiceInfo? Info, string Error);
