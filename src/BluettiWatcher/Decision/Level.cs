using System.Text.Json.Serialization;

namespace BluettiWatcher.Decision;

/// <summary>
/// Where the battery stands in the cut. Warning: the hibernate warning was given; the PC hibernates once the battery is at
/// or under hibernateAt. Its saved name stays "Hibernating" so a state saved by an earlier version loads.
/// </summary>
internal enum Level { Ok, Low, Critical, [JsonStringEnumMemberName("Hibernating")] Warning }
