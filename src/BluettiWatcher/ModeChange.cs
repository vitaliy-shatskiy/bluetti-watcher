using BluettiWatcher.Decision;

namespace BluettiWatcher;

internal sealed record ModeChange(bool Ok, int Status, string Message, ManualMode Manual, ManualMode? Pending);
