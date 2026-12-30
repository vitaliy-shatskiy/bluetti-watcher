namespace BluettiWatcher.Update;

/// <summary>An installer run handed to the update task, whose outcome is not known yet.</summary>
internal sealed record UpdateAttempt(Version From, Version To, DateTimeOffset StartedAt);
