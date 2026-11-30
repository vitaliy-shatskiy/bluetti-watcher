namespace BluettiWatcher.Decision;

internal sealed record StationDecisionResult(StationState State, IReadOnlyList<StationAction> Actions, int DelaySec, BatteryReport? Battery, string Rejected);
