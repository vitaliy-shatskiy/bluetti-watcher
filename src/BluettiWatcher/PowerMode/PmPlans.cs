namespace BluettiWatcher.PowerMode;

internal sealed record PmPlans(IReadOnlyList<string> All, string Active, IReadOnlyDictionary<string, string> Names);
