namespace BluettiWatcher.Update;

/// <summary>The version whose installation failed last, and the problem code.</summary>
internal sealed record UpdateFailure(Version Version, string Reason);
